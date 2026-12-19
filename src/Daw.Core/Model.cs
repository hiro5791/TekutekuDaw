using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tekuteku.Daw;

/// <summary>利用者に見せるエラー（文面は Loc で引いたもの）。</summary>
public class DawException(string message) : Exception(message);

public class Note
{
    public string Id { get; set; } = "";
    public int Pitch { get; set; }
    /// <summary>クリップの先頭からの位置（拍。4分音符＝1）</summary>
    public double Start { get; set; }
    public double Length { get; set; } = 1;
    public int Velocity { get; set; } = 100;
    /// <summary>置いた人。"user" か "claude"</summary>
    public string By { get; set; } = "user";
    /// <summary>奏法："staccato"（短く切る）・"accent"（強く）・"tenuto"（長さいっぱいに）。null はなし</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Art { get; set; }
    /// <summary>次の音までスラーでつなぐ</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Slur { get; set; }
    [JsonIgnore] public double End => Start + Length;

    public static readonly string[] Arts = ["staccato", "accent", "tenuto"];
}

/// <summary>ペダル（ピアノの右のペダル）を踏んでいる区間（曲の頭からの拍）。</summary>
/// <summary>ループ再生の範囲（拍）とオン・オフ。曲と一緒に保存するが、元に戻す・やり直すの対象にはしない。</summary>
public class LoopRange
{
    public double Start { get; set; }
    public double End { get; set; }
    public bool On { get; set; }
}

public class PedalRange
{
    public double Start { get; set; }
    public double End { get; set; }
}

/// <summary>トラックの上の区間。音はクリップの中に入る。</summary>
public class Clip
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>曲の先頭からの位置（拍）</summary>
    public double Start { get; set; }
    public double Length { get; set; } = 4;
    /// <summary>0 ならループしない。0 より大きければ、先頭からこの長さの中身を Length いっぱいまで繰り返す</summary>
    public double Loop { get; set; }
    public List<Note> Notes { get; set; } = [];
    /// <summary>録音・読み込んだ音声のファイル（曲のフォルダからの相対パス）。あれば音の代わりにこれを鳴らす</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Audio { get; set; }
    /// <summary>音声のどこから鳴らすか（秒）。クリップの先頭でこの位置が鳴る</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Offset { get; set; }
    /// <summary>音声の音量（dB）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Gain { get; set; }
    /// <summary>フェードイン・フェードアウト（秒）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double FadeIn { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double FadeOut { get; set; }
    [JsonIgnore] public bool IsAudio => Audio != null;
    [JsonIgnore] public double End => Start + Length;
    [JsonIgnore] public double SourceLength => Loop > 0 ? Loop : Length;

    /// <summary>実際に鳴る音を並べる。Rel はクリップの先頭からの位置、Ghost はループで繰り返された2回目以降。</summary>
    public IEnumerable<(Note Note, double Rel, double Length, bool Ghost)> Expand()
    {
        double src = SourceLength;
        int reps = Loop > 0 ? (int)Math.Ceiling(Length / Loop - 1e-9) : 1;
        for (int k = 0; k < reps; k++)
            foreach (var n in Notes)
            {
                if (n.Start >= src - 1e-9) continue;
                double rel = k * src + n.Start;
                if (rel >= Length - 1e-9) continue;
                yield return (n, rel, Math.Min(n.Length, Length - rel), k > 0);
            }
    }
}

/// <summary>曲の中での位置が決まった音。</summary>
public readonly record struct PlacedNote(Track Track, Clip Clip, Note Note, double Start, double Length, bool Ghost)
{
    public double End => Start + Length;
    public int Pitch => Note.Pitch;
    public int Velocity => Note.Velocity;
}

public class Track
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Instrument { get; set; } = "lead";
    public double Volume { get; set; } = 0.8;
    public double Pan { get; set; }
    public bool Mute { get; set; }
    public bool Solo { get; set; }
    public List<Clip> Clips { get; set; } = [];
    /// <summary>内蔵シンセの音色の調整（プリセットとの差だけ）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SoundParams? Sound { get; set; }
    /// <summary>サンプラー・SoundFont の設定（Instrument が sample か sf2 のとき）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SoundSource? Source { get; set; }
    /// <summary>差しているエフェクト（上から順に通す）</summary>
    public List<Effect> Effects { get; set; } = [];
    /// <summary>バスへ送る量（バスの id → 0〜1）。フェーダーのあとから送る</summary>
    public Dictionary<string, double> Sends { get; set; } = [];

    /// <summary>ペダルを踏んでいる区間（踏んでいる間に離した音は、ペダルを離すまで伸びる）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PedalRange>? Pedal { get; set; }

    /// <summary>
    /// 実際に鳴らす音（高さ・始まり・長さ・強さ）。奏法・スラー・ペダルを反映する：
    /// スタッカートは半分の長さ、アクセントは強く、スラーは次の音までつなぎ、ペダルを踏んでいる間に終わる音はペダルを離すまで伸ばす。
    /// </summary>
    public IEnumerable<(int Pitch, double Start, double Length, int Velocity)> Sounding(bool pedal = true)
    {
        var list = Placed().OrderBy(n => n.Start).ToList();
        var onsets = list.Select(n => n.Start).Distinct().ToArray();
        foreach (var n in list)
        {
            double end = n.End;
            int vel = n.Velocity;
            if (n.Note.Slur)
            {
                int i = Array.FindIndex(onsets, x => x > n.Start + 1e-9);
                if (i >= 0 && onsets[i] > end) end = onsets[i];
            }
            if (n.Note.Art == "staccato") end = n.Start + n.Length * 0.5;
            else if (n.Note.Art == "accent") vel = Math.Min(127, vel + 25);
            if (pedal && Pedal != null)
                foreach (var r in Pedal)
                    if (end >= r.Start - 1e-9 && end < r.End - 1e-9) end = Math.Max(end, r.End);
            yield return (n.Pitch, n.Start, Math.Max(1e-3, end - n.Start), vel);
        }
    }

    /// <summary>形式1（クリップの無いころ）の音。読み込むときにクリップへ移す。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Note>? Notes { get; set; }

    public IEnumerable<PlacedNote> Placed()
    {
        foreach (var c in Clips)
            foreach (var (n, rel, len, ghost) in c.Expand())
                yield return new PlacedNote(this, c, n, c.Start + rel, len, ghost);
    }

    /// <summary>音ごとに1回ずつ（ループの繰り返しを除く）。</summary>
    public IEnumerable<PlacedNote> Sources() => Placed().Where(n => !n.Ghost);

    /// <summary>オーディオトラック（録音した音声を置くトラック）</summary>
    [JsonIgnore] public bool IsAudio => Instrument == "audio";
    [JsonIgnore] public bool IsDrums => Instrument == "drums" || (Instrument is "sample" or "sf2" && Source?.Drums == true);
}

public class Marker
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double Start { get; set; }
}

/// <summary>コードトラックの1つのコード。</summary>
public class ChordEvent
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double Start { get; set; }
    public double Length { get; set; } = 4;
    [JsonIgnore] public double End => Start + Length;
}

public class TempoChange
{
    public double Beat { get; set; }
    public double Bpm { get; set; } = 120;
}

public class TimeSigChange
{
    /// <summary>この小節（1始まり）から変わる</summary>
    public int Bar { get; set; }
    public int Num { get; set; } = 4;
    public int Den { get; set; } = 4;
}

/// <summary>曲の途中の転調。</summary>
public class KeyChange
{
    /// <summary>この小節（1始まり）から変わる</summary>
    public int Bar { get; set; }
    public string Key { get; set; } = "C";
}

public readonly record struct BarInfo(int Bar, double Start, double Length, int Num, int Den)
{
    public double End => Start + Length;
}

public class Project
{
    public const int CurrentFormat = 2;
    const double Eps = 1e-9;

    public int Format { get; set; } = CurrentFormat;
    public string Title { get; set; } = "";
    /// <summary>曲の始まりのテンポ。途中の変化は Tempos</summary>
    public double Bpm { get; set; } = 120;
    /// <summary>曲の始まりの拍子。途中の変化は TimeSigs</summary>
    public int[] TimeSig { get; set; } = [4, 4];
    public string Key { get; set; } = "C";
    /// <summary>曲の途中の転調</summary>
    public List<KeyChange> KeyChanges { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LoopRange? Loop { get; set; }
    /// <summary>曲のファイルのあるフォルダ（サンプルや SoundFont の相対パスの基準）。保存しない</summary>
    [JsonIgnore] public string? BaseDir { get; set; }
    /// <summary>録音・読み込んだ音声を入れるフォルダ（プロジェクトのフォルダからの相対）。null は古い形（曲名.files）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AudioDir { get; set; }
    /// <summary>書き出したファイルを入れるフォルダ（プロジェクトのフォルダからの相対）</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExportDir { get; set; }
    public int NextId { get; set; } = 1;
    public List<Track> Tracks { get; set; } = [];
    public List<Marker> Markers { get; set; } = [];
    public List<ChordEvent> Chords { get; set; } = [];
    public List<TempoChange> Tempos { get; set; } = [];
    public List<TimeSigChange> TimeSigs { get; set; } = [];
    public List<Bus> Buses { get; set; } = [];
    public MasterBus Master { get; set; } = new();
    public List<Automation> Automations { get; set; } = [];

    public string NewId(string prefix) => prefix + NextId++;

    /// <summary>クリップとコードの終わりのうち、いちばん後ろ（拍）。</summary>
    [JsonIgnore]
    public double LengthBeats => Tracks.SelectMany(t => t.Clips).Select(c => c.End)
        .Concat(Chords.Select(c => c.End)).Concat(Markers.Select(m => m.Start)).DefaultIfEmpty(0).Max();

    /// <summary>鳴る音のうち、いちばん後ろの終わり（拍）。</summary>
    [JsonIgnore]
    public double NotesEnd => Tracks.SelectMany(t => t.Placed()).Select(n => n.End)
        .Concat(Tracks.SelectMany(t => t.Clips).Where(c => c.IsAudio).Select(c => c.End)).DefaultIfEmpty(0).Max();

    // ---- 小節 ----

    public static double BarBeats(int num, int den) => num * 4.0 / den;

    /// <summary>小節を先頭から並べる。untilBeat を含む小節まで。</summary>
    public IEnumerable<BarInfo> Bars(double untilBeat)
    {
        var changes = TimeSigs.OrderBy(t => t.Bar).ToList();
        int num = TimeSig[0], den = TimeSig[1], ci = 0;
        double start = 0;
        for (int bar = 1; ; bar++)
        {
            while (ci < changes.Count && changes[ci].Bar <= bar) { num = changes[ci].Num; den = changes[ci].Den; ci++; }
            if (bar > 1 && start > untilBeat + Eps) yield break;
            double len = BarBeats(num, den);
            yield return new BarInfo(bar, start, len, num, den);
            start += len;
        }
    }

    public BarInfo BarAt(double beat) => Bars(Math.Max(0, beat)).Last(b => b.Start <= Math.Max(0, beat) + Eps);

    /// <summary>beat から bars 小節ぶん先の位置（拍子が途中で変わっても小節で数える）。</summary>
    public double AddBars(double beat, double bars)
    {
        int whole = (int)Math.Floor(bars);
        for (int k = 0; k < whole; k++) beat += BarAt(beat).Length;
        return beat + (bars - whole) * BarAt(beat).Length;
    }

    public double BarStart(int bar)
    {
        if (bar < 1) throw new DawException(Loc.T("err.barRange"));
        return Bars(double.MaxValue).First(b => b.Bar == bar).Start;
    }

    /// <summary>その位置を含む小節の頭。</summary>
    public double FloorBar(double beat) => BarAt(beat).Start;

    /// <summary>その位置が小節の頭ならそのまま、そうでなければ次の小節の頭。</summary>
    public double CeilBar(double beat)
    {
        var b = BarAt(beat);
        return Math.Abs(beat - b.Start) < 1e-6 ? b.Start : b.End;
    }

    /// <summary>拍を「小節:拍」（どちらも1始まり）で書く。例：5:1、5:2.5</summary>
    public string FormatPos(double beat)
    {
        var b = BarAt(beat);
        return $"{b.Bar}:{Loc.N(Math.Round(beat - b.Start + 1, 3))}";
    }

    /// <summary>「小節:拍」か、拍の数を読む。</summary>
    public double ParsePos(string s)
    {
        s = s.Trim();
        if (s.Contains(':'))
        {
            string[] a = s.Split(':');
            if (a.Length != 2 || !int.TryParse(a[0], out int bar)
                || !double.TryParse(a[1].Length == 0 ? "1" : a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double beat) || beat < 1)
                throw new DawException(Loc.T("err.position", s));
            return BarStart(bar) + beat - 1;
        }
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
            throw new DawException(Loc.T("err.position", s));
        return d;
    }

    // ---- 探す ----

    /// <summary>ID・名前・番号（1始まり）のどれかでトラックを探す。</summary>
    public Bus FindBus(string? key)
    {
        if (string.IsNullOrEmpty(key)) throw new DawException(Loc.T("err.needBus"));
        return Buses.FirstOrDefault(b => b.Id == key) ?? Buses.FirstOrDefault(b => b.Name == key)
            ?? throw new DawException(Loc.T("err.noBus", key, string.Join(", ", Buses.Select(b => b.Name))));
    }

    /// <summary>エフェクトを id で探す。持ち主のリストと、表示用の持ち主の名前も返す。</summary>
    public (List<Effect> Chain, Effect Fx, string Owner) FindEffect(string? id)
    {
        foreach (var t in Tracks) if (t.Effects.FirstOrDefault(e => e.Id == id) is { } f) return (t.Effects, f, t.Name);
        foreach (var b in Buses) if (b.Effects.FirstOrDefault(e => e.Id == id) is { } f) return (b.Effects, f, b.Name);
        if (Master.Effects.FirstOrDefault(e => e.Id == id) is { } m) return (Master.Effects, m, Loc.T("mix.master"));
        throw new DawException(Loc.T("err.noEffect", id ?? ""));
    }

    public record AutoParam(string Param, string Label, double Min, double Max, double Current);

    /// <summary>オートメーションできる項目の一覧（トラック・バスの id か "master"）。</summary>
    public List<AutoParam> AutoParams(string owner)
    {
        var list = new List<AutoParam>();
        List<Effect> chain;
        if (owner == "master")
        {
            list.Add(new("volume", Loc.T("mix.volume"), 0, 1.5, Master.Volume));
            chain = Master.Effects;
        }
        else if (Tracks.FirstOrDefault(t => t.Id == owner) is { } t)
        {
            list.Add(new("volume", Loc.T("mix.volume"), 0, 1.5, t.Volume));
            list.Add(new("pan", Loc.T("mix.pan"), -1, 1, t.Pan));
            foreach (var b in Buses) list.Add(new("send:" + b.Id, "→ " + b.Name, 0, 1.5, t.Sends.GetValueOrDefault(b.Id)));
            chain = t.Effects;
        }
        else
        {
            var b = Buses.FirstOrDefault(x => x.Id == owner) ?? throw new DawException(Loc.T("err.noBus", owner, string.Join(", ", Buses.Select(x => x.Name))));
            list.Add(new("volume", Loc.T("mix.volume"), 0, 1.5, b.Volume));
            list.Add(new("pan", Loc.T("mix.pan"), -1, 1, b.Pan));
            chain = b.Effects;
        }
        foreach (var e in chain)
            if (FxTypes.Find(e.Type) is { } ft)
                foreach (var prm in ft.Params.Where(x => x.Choices == null))
                    list.Add(new(e.Id + "." + prm.Name, $"{Loc.T("fx." + e.Type)} ({e.Id}): {Loc.T("fxp." + prm.Name)}", prm.Min, prm.Max, e.Get(prm.Name)));
        return list;
    }

    /// <summary>「send:リバーブ」のようにバスの名前で書いたものを id に直す。</summary>
    public string NormalizeParam(string param) =>
        param.StartsWith("send:") && Buses.FirstOrDefault(b => b.Name == param[5..]) is { } bus ? "send:" + bus.Id : param;

    public string OwnerName(string owner) => owner == "master" ? Loc.T("mix.master")
        : Tracks.FirstOrDefault(t => t.Id == owner)?.Name ?? Buses.FirstOrDefault(b => b.Id == owner)?.Name ?? owner;

    public Track FindTrack(string? key)
    {
        if (string.IsNullOrEmpty(key)) throw new DawException(Loc.T("err.trackRequired"));
        var t = Tracks.FirstOrDefault(x => x.Id == key) ?? Tracks.FirstOrDefault(x => x.Name == key);
        if (t == null && int.TryParse(key, out int i) && i >= 1 && i <= Tracks.Count) t = Tracks[i - 1];
        return t ?? throw new DawException(Loc.T("err.trackNotFound", key));
    }

    public (Track Track, Clip Clip) FindClip(string? id)
    {
        if (string.IsNullOrEmpty(id)) throw new DawException(Loc.T("err.missing", "clip"));
        foreach (var t in Tracks)
            foreach (var c in t.Clips)
                if (c.Id == id) return (t, c);
        // 名前でも探す（同じ名前が2つ以上あれば、どれか決められないので見つからない扱い）
        var named = Tracks.SelectMany(t => t.Clips.Select(c => (t, c))).Where(x => x.c.Name == id).ToList();
        if (named.Count == 1) return named[0];
        throw new DawException(Loc.T("err.clipNotFound", id));
    }

    public (Track Track, Clip Clip, Note Note) FindNote(string? id)
    {
        if (string.IsNullOrEmpty(id)) throw new DawException(Loc.T("err.missing", "id"));
        foreach (var t in Tracks)
            foreach (var c in t.Clips)
                foreach (var n in c.Notes)
                    if (n.Id == id) return (t, c, n);
        throw new DawException(Loc.T("err.noteNotFound", id));
    }

    public Marker FindMarker(string? key)
    {
        if (string.IsNullOrEmpty(key)) throw new DawException(Loc.T("err.missing", "marker"));
        return Markers.FirstOrDefault(m => m.Id == key) ?? Markers.FirstOrDefault(m => m.Name == key)
            ?? throw new DawException(Loc.T("err.markerNotFound", key));
    }

    /// <summary>この位置の調（転調を反映）。</summary>
    public string KeyAt(double beat)
    {
        int bar = BarAt(beat).Bar;
        return KeyChanges.Where(k => k.Bar <= bar).OrderBy(k => k.Bar).LastOrDefault()?.Key ?? Key;
    }

    /// <summary>調の区間（始まり・終わりの拍、調）。</summary>
    public List<(double Start, double End, string Key)> KeySegments(double until)
    {
        var r = new List<(double, double, string)>();
        double s = 0; string k = Key;
        foreach (var c in KeyChanges.OrderBy(c => c.Bar))
        {
            double b = BarStart(c.Bar);
            if (b > s + Eps) r.Add((s, Math.Min(b, until), k));
            s = b; k = c.Key;
            if (s >= until) break;
        }
        if (s < until) r.Add((s, until, k));
        return r;
    }

    public ChordEvent? ChordAt(double beat) => Chords.FirstOrDefault(c => beat >= c.Start - Eps && beat < c.End - Eps);

    /// <summary>古い形式を今の形式に直す。</summary>
    public void Upgrade()
    {
        foreach (var t in Tracks)
        {
            t.Clips ??= [];
            if (t.Notes is { Count: > 0 } notes)
            {
                double end = notes.Max(n => n.End);
                t.Clips.Add(new Clip { Id = NewId("c"), Start = 0, Length = Math.Max(CeilBar(end), BarBeats(TimeSig[0], TimeSig[1])), Notes = notes });
            }
            t.Notes = null;
        }
        Markers ??= []; Chords ??= []; Tempos ??= []; TimeSigs ??= []; KeyChanges ??= [];
        Buses ??= []; Master ??= new(); Master.Effects ??= []; Automations ??= [];
        foreach (var t in Tracks) { t.Effects ??= []; t.Sends ??= []; }
        foreach (var b in Buses) b.Effects ??= [];
        Format = CurrentFormat;
    }
}

/// <summary>拍と秒の換算（テンポの途中変化を含む）。</summary>
public sealed class TempoMap
{
    readonly double[] _beat, _bpm, _sec;

    public TempoMap(Project p)
    {
        var list = new List<(double beat, double bpm)> { (0, p.Bpm) };
        foreach (var t in p.Tempos.Where(t => t.Beat > 1e-9).OrderBy(t => t.Beat)) list.Add((t.Beat, t.Bpm));
        _beat = [.. list.Select(x => x.beat)];
        _bpm = [.. list.Select(x => x.bpm)];
        _sec = new double[list.Count];
        for (int i = 1; i < list.Count; i++) _sec[i] = _sec[i - 1] + (_beat[i] - _beat[i - 1]) * 60 / _bpm[i - 1];
    }

    static int Last(double[] a, double v)
    {
        int i = 0;
        while (i + 1 < a.Length && a[i + 1] <= v) i++;
        return i;
    }

    public double Seconds(double beat) { int i = Last(_beat, beat); return _sec[i] + (beat - _beat[i]) * 60 / _bpm[i]; }
    public double Beat(double seconds) { int i = Last(_sec, seconds); return _beat[i] + (seconds - _sec[i]) * _bpm[i] / 60; }
    public double BpmAt(double beat) => _bpm[Last(_beat, beat)];
}

public static class ProjectIO
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    public static string ToJson(Project p, bool pretty = true)
    {
        if (!pretty) return JsonSerializer.Serialize(p, Compact);
        string s = JsonSerializer.Serialize(p, Options);
        // 入れ子のないオブジェクト・配列（音1つなど）は1行にまとめて、人が読みやすくする
        s = Regex.Replace(s, @"\{[^{}\[\]]*\}|\[[^{}\[\]]*\]", m => Regex.Replace(m.Value, @"\s*\n\s*", " "));
        return s;
    }

    public static Project FromJson(string json)
    {
        var p = JsonSerializer.Deserialize<Project>(json, Options) ?? throw new DawException(Loc.T("err.projectUnreadable"));
        p.Upgrade();
        return p;
    }

    public static Project Load(string path)
    {
        if (!File.Exists(path)) throw new DawException(Loc.T("err.projectMissing", path));
        var p = FromJson(File.ReadAllText(path));
        p.BaseDir = Path.GetDirectoryName(Path.GetFullPath(path));
        return p;
    }

    public static void Save(Project p, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson(p));
        File.Move(tmp, path, true);
    }
}

public static class Pitch
{
    static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>中央のドは C4（MIDI 60）。</summary>
    public static string Name(int midi) => Names[midi % 12] + (midi / 12 - 1);
    public static bool IsBlack(int midi) => (midi % 12) is 1 or 3 or 6 or 8 or 10;

    public static int PitchClass(string letter, string accidental)
    {
        int pc = "C D EF G A B".IndexOf(char.ToUpperInvariant(letter[0]));
        if (pc < 0) throw new DawException(Loc.T("err.noteName", letter));
        if (accidental is "#" or "♯") pc++;
        if (accidental is "b" or "♭") pc--;
        return pc;
    }

    public static int Parse(string s)
    {
        s = s.Trim();
        if (int.TryParse(s, out int n)) return Check(n);
        var m = Regex.Match(s, @"^([A-Ga-g])([#b♯♭]?)(-?\d)$");
        if (!m.Success) throw new DawException(Loc.T("err.noteName", s));
        return Check(PitchClass(m.Groups[1].Value, m.Groups[2].Value) + (int.Parse(m.Groups[3].Value) + 1) * 12);
    }

    static int Check(int n) => n is >= 0 and <= 127 ? n : throw new DawException(Loc.T("err.pitchRange"));

    public static int FromNode(JsonNode? node)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out int i)) return Check(i);
            if (v.TryGetValue(out double d)) return Check((int)Math.Round(d));
            if (v.TryGetValue(out string? s) && s != null) return Parse(s);
        }
        throw new DawException(Loc.T("err.missing", "pitch"));
    }
}

public static class Chords
{
    static readonly Dictionary<string, int[]> Qualities = new()
    {
        [""] = [0, 4, 7], ["M"] = [0, 4, 7], ["m"] = [0, 3, 7],
        ["7"] = [0, 4, 7, 10], ["M7"] = [0, 4, 7, 11], ["maj7"] = [0, 4, 7, 11], ["m7"] = [0, 3, 7, 10],
        ["dim"] = [0, 3, 6], ["dim7"] = [0, 3, 6, 9], ["m7b5"] = [0, 3, 6, 10], ["aug"] = [0, 4, 8],
        ["sus4"] = [0, 5, 7], ["sus2"] = [0, 2, 7], ["6"] = [0, 4, 7, 9], ["m6"] = [0, 3, 7, 9],
        ["add9"] = [0, 4, 7, 14], ["9"] = [0, 4, 7, 10, 14], ["m9"] = [0, 3, 7, 10, 14], ["M9"] = [0, 4, 7, 11, 14],
        ["7sus4"] = [0, 5, 7, 10], ["mM7"] = [0, 3, 7, 11],
    };

    /// <summary>コード名（C、Am7、F/A など）を音の高さの並びにする。分数コードはベースが先頭。</summary>
    public static List<int> Pitches(string chord, int octave = 3)
    {
        var m = Regex.Match(chord.Trim(), @"^([A-G])([#b♯♭]?)([^/]*)(?:/([A-G])([#b♯♭]?))?$");
        if (!m.Success || !Qualities.TryGetValue(m.Groups[3].Value, out var iv))
            throw new DawException(Loc.T("err.chordName", chord));
        int root = (octave + 1) * 12 + Pitch.PitchClass(m.Groups[1].Value, m.Groups[2].Value);
        var list = iv.Select(i => root + i).ToList();
        if (m.Groups[4].Success)
        {
            int bass = (octave + 1) * 12 + Pitch.PitchClass(m.Groups[4].Value, m.Groups[5].Value);
            while (bass >= root) bass -= 12;
            list.Insert(0, bass);
        }
        return list;
    }

    public static readonly string[] Styles = ["block", "beat", "arp", "bass", "bass8"];
}

public static class Scales
{
    static readonly int[] Major = [0, 2, 4, 5, 7, 9, 11], Minor = [0, 2, 3, 5, 7, 8, 10];

    /// <summary>キー（C、F#、Bb、Am、C#m など）を読む。</summary>
    public static (int Root, bool Minor) Parse(string key)
    {
        var m = Regex.Match(key.Trim(), @"^([A-Ga-g])([#b♯♭]?)(m|min|minor)?$");
        if (!m.Success) throw new DawException(Loc.T("err.key", key));
        return ((Pitch.PitchClass(m.Groups[1].Value, m.Groups[2].Value) + 12) % 12, m.Groups[3].Success);
    }

    public static string Normalize(string key)
    {
        var m = Regex.Match(key.Trim(), @"^([A-Ga-g])([#b♯♭]?)(m|min|minor)?$");
        if (!m.Success) throw new DawException(Loc.T("err.key", key));
        string acc = m.Groups[2].Value switch { "♯" => "#", "♭" => "b", var a => a };
        return char.ToUpperInvariant(m.Groups[1].Value[0]) + acc + (m.Groups[3].Success ? "m" : "");
    }

    /// <summary>12個の音名それぞれがスケールに入るか。</summary>
    public static bool[] Members(string key)
    {
        var (root, minor) = Parse(key);
        var r = new bool[12];
        foreach (int i in minor ? Minor : Major) r[(root + i) % 12] = true;
        return r;
    }
}

/// <summary>ドラムの音の割り当て（一般的な MIDI の番号）。</summary>
public static class Drums
{
    /// <summary>ドラムの入力画面で上から並べる順。</summary>
    public static readonly (int Pitch, string Key)[] Kit =
    [
        (49, "crash"), (51, "ride"), (46, "hhOpen"), (42, "hhClosed"), (50, "tomHigh"), (47, "tomMid"), (43, "tomLow"),
        (39, "clap"), (37, "rim"), (38, "snare"), (36, "kick"),
    ];

    static readonly Dictionary<string, int> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kick"] = 36, ["bd"] = 36, ["snare"] = 38, ["sd"] = 38, ["clap"] = 39, ["rim"] = 37,
        ["hh"] = 42, ["hihat"] = 42, ["chh"] = 42, ["ohh"] = 46, ["openhat"] = 46,
        ["tom1"] = 50, ["tom2"] = 47, ["tom3"] = 43, ["crash"] = 49, ["ride"] = 51,
    };

    public static string AliasList => string.Join(" ", Aliases.Keys);

    public static string Name(int pitch)
    {
        foreach (var (p, k) in Kit) if (p == pitch) return Loc.T("drum." + k);
        return Pitch.Name(pitch);
    }

    public static bool IsAlias(string s) => Aliases.ContainsKey(s);

    /// <summary>ドラムの名前（kick など）か、音の高さ（36、C2 など）を読む。</summary>
    public static int Parse(string s)
    {
        if (Aliases.TryGetValue(s.Trim(), out int p)) return p;
        try { return Pitch.Parse(s); }
        catch (DawException) { throw new DawException(Loc.T("err.drumName", s, AliasList)); }
    }
}

static class J
{
    public static string? Str(JsonObject o, string k)
    {
        if (o[k] is not JsonValue v) return null;
        if (v.TryGetValue(out string? s)) return s;
        return v.ToJsonString();
    }

    public static double? Num(JsonObject o, string k) => o[k] is JsonValue v ? ToNum(v, k) : null;

    public static double ToNum(JsonNode? node, string k)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out double d)) return d;
            if (v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        }
        throw new DawException(Loc.T("err.number", k));
    }

    public static bool? Bool(JsonObject o, string k)
    {
        if (o[k] is not JsonValue v) return null;
        if (v.TryGetValue(out bool b)) return b;
        if (v.TryGetValue(out string? s)) return s is "true" or "1" or "on";
        return null;
    }
}
