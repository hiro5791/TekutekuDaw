using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml;

namespace Tekuteku.Daw;

// 楽譜（五線譜）。曲のデータから小節・音符・休符を組み立て、MusicXML で書き出し、画面と印刷に描く。
// 2026-12-19 ゆか「楽譜で書き出す機能を足してください」「楽譜を表示する機能も足して下さい」。
// 単位は4分音符＝12。音の位置と長さは、拍ごとに16分音符か3連符の刻みに合わせる。ドラムはドラム譜で書く。

public enum ClefKind { Treble, Bass, Percussion }

public sealed class ScoreNote
{
    public int Midi, Step, Alter, Octave;   // Step：C=0 D=1 … B=6（ドラムは五線の上の位置）
    public bool TieStart, TieStop;
    /// <summary>付ける臨時記号（null は付けない。-1 フラット、0 ナチュラル、1 シャープ）</summary>
    public int? Accidental;
    /// <summary>× の形の符頭（ハイハット・シンバルなど）</summary>
    public bool XHead;
    public int Diatonic => Octave * 7 + Step;
}

public sealed class ScoreEvent
{
    public int Start, Dur;       // 小節の頭からの位置と長さ（4分音符＝12）
    public int Type;             // 点の無い長さ：16 全・8 2分・4 4分・2 8分・1 16分
    public bool Dot;
    public bool FullBar;         // 小節まるごとの休符
    /// <summary>3連符のまとまり（0 は3連符でない。同じ番号が1つのまとまり）</summary>
    public int Tuplet;
    public bool TupletStart, TupletStop;
    public List<ScoreNote> Notes = [];
    public bool IsRest => Notes.Count == 0;
}

public sealed class ScoreMeasure
{
    public int Bar;              // 1 から
    public double StartBeat;
    public int Num, Den, Len;    // Len：小節の長さ（4分音符＝12）
    public bool NewTime;
    public List<ScoreEvent> Events = [];
}

public sealed class ScorePart
{
    public string Name = "";
    public ClefKind Clef;
    public bool Drums => Clef == ClefKind.Percussion;
    public List<ScoreMeasure> Measures = [];
}

public sealed class Score
{
    /// <summary>4分音符の長さ。16分音符（3）と3連符（8分の3連＝4、16分の3連＝2）の両方を整数で表せる。</summary>
    public const int Div = 12;

    public string Title = "";
    public int Fifths;
    public bool Minor;
    public double Bpm;
    public List<ScorePart> Parts = [];
    /// <summary>小節ごとのコード（小節の頭からの位置、名前）</summary>
    public List<List<(int Pos, string Name)>> Chords = [];
    /// <summary>小節の頭のマーカー</summary>
    public List<string?> Markers = [];
    /// <summary>小節ごとのテンポの変化（位置、BPM）</summary>
    public List<List<(int Pos, double Bpm)>> Tempos = [];
    public int MeasureCount => Parts.Count > 0 ? Parts[0].Measures.Count : 0;

    static int Exact(double beat) => (int)Math.Round(beat * Div);

    /// <summary>楽譜にするトラック：オーディオ以外の、音のあるトラック（ドラムはドラム譜で書く）。</summary>
    public static List<Track> ScoreTracks(Project p)
    {
        var list = p.Tracks.Where(t => !t.IsAudio && t.Placed().Any()).ToList();
        if (list.Count == 0 && p.Tracks.FirstOrDefault(t => !t.IsAudio && !t.IsDrums) is { } first) list.Add(first);
        return list;
    }

    public static Score Build(Project p)
    {
        var s = new Score { Title = p.Title, Bpm = p.Bpm };
        (s.Fifths, s.Minor) = KeyFifths(p.Key);
        var tracks = ScoreTracks(p);
        double end = Math.Max(p.NotesEnd, p.Chords.Count > 0 ? p.Chords.Max(c => c.Start + c.Length) : 0);
        var bars = p.Bars(Math.Max(end - 1e-6, 0)).ToList();
        if (bars.Count == 0) bars = p.Bars(0).ToList();

        foreach (var b in bars)
        {
            int bs = Exact(b.Start), len = Len(b);
            s.Chords.Add(p.Chords.Where(c => Exact(c.Start) >= bs && Exact(c.Start) < bs + len).OrderBy(c => c.Start)
                .Select(c => (Exact(c.Start) - bs, c.Name)).ToList());
            s.Markers.Add(p.Markers.Where(m => Exact(m.Start) == bs).Select(m => m.Name).FirstOrDefault());
            s.Tempos.Add(p.Tempos.Where(t => Exact(t.Beat) >= bs && Exact(t.Beat) < bs + len && t.Beat > 1e-9).OrderBy(t => t.Beat)
                .Select(t => (Exact(t.Beat) - bs, t.Bpm)).ToList());
        }
        foreach (var t in tracks) s.Parts.Add(BuildPart(t, bars, s.Fifths));
        if (s.Parts.Count == 0) s.Parts.Add(BuildPart(new Track { Name = "" }, bars, s.Fifths));
        return s;
    }

    static int Len(BarInfo b) => Math.Max(1, (int)Math.Round(b.Length * Div));

    /// <summary>拍ごとの刻み：3＝16分音符、4＝8分の3連符、2＝16分の3連符。その拍の音の位置にいちばん合う刻みを選ぶ。</summary>
    static Dictionary<int, int> Grids(IEnumerable<double> points, List<BarInfo> bars)
    {
        var byBeat = points.Where(x => x >= 0).GroupBy(x => (int)Math.Floor(x + 1e-9));
        var r = new Dictionary<int, int>();
        foreach (var g in byBeat)
        {
            // 3連符にするのは、16分音符の刻みでは合わない音があり、3連符の刻みならどの音もほぼぴったり合うときだけ
            //（鍵盤で録った少しずれた音を3連符にしないため）
            double MaxErr(int grid) => g.Max(x => { double u = (x - g.Key) * Div; return Math.Abs(u - Math.Round(u / grid) * grid); });
            int best = 3;
            if (MaxErr(3) > 0.6)
                foreach (int grid in new[] { 4, 2 })
                    if (MaxErr(grid) <= 0.4) { best = grid; break; }
            r[g.Key] = best;
        }
        // 4分の3連符（2拍に3つ）：偶数の拍から2拍が、2拍を3つに分けた刻みにぴったり合うなら、2拍で1つのまとまりにする（8＝前の拍、9＝後ろの拍）
        foreach (var b0 in r.Keys.ToList())
        {
            // 小節の中で、小節の頭から偶数拍めに始まり、同じ小節に収まる2拍だけ
            var bar = bars.LastOrDefault(x => x.Start <= b0 + 1e-9);
            if (bar.Length == 0 || Math.Abs(bar.Start - Math.Round(bar.Start)) > 1e-9 || ((int)Math.Round(b0 - bar.Start)) % 2 != 0 || b0 + 2 > bar.Start + bar.Length + 1e-9 || bar.Den != 4) continue;
            if (r.TryGetValue(b0, out var g0) && g0 is 8 or 9) continue;
            var pts = byBeat.Where(g => g.Key == b0 || g.Key == b0 + 1).SelectMany(g => g)
                .Select(x => (x - b0) * Div).Where(u => u > 0.5 && u < 2 * Div - 0.5).ToList();
            if (pts.Count == 0 || pts.All(u => Math.Abs(u - Math.Round(u / 3) * 3) < 0.5)) continue;
            if (pts.All(u => Math.Abs(u - Math.Round(u / 8) * 8) < 0.5)) { r[b0] = 8; r[b0 + 1] = 9; }
        }
        return r;
    }

    static ScorePart BuildPart(Track t, List<BarInfo> bars, int fifths)
    {
        bool drums = t.IsDrums;
        var raw = t.Placed().Select(n => (S: n.Start, E: n.End, P: n.Pitch)).ToList();
        if (drums)
        {
            // ドラムは打った瞬間が大事なので、次に打つまで（長くても次の拍の頭まで）の長さで書く
            var onsets = raw.Select(n => n.S).Distinct().OrderBy(x => x).ToList();
            raw = raw.Select(n =>
            {
                double next = onsets.FirstOrDefault(o => o > n.S + 1e-6, double.MaxValue);
                return (n.S, Math.Min(next, Math.Floor(n.S + 1e-6) + 1), n.P);
            }).ToList();
        }
        var grid = Grids(raw.SelectMany(n => new[] { n.S, n.E }).ToList(), bars);
        int G(int beat) => grid.TryGetValue(beat, out var g) ? g : 3;
        int Q(double x)
        {
            int b = (int)Math.Floor(x + 1e-9);
            int g = G(b);
            if (g is 8 or 9)
            {
                int b0 = g == 8 ? b : b - 1;
                return b0 * Div + (int)Math.Round((x - b0) * Div / 8) * 8;
            }
            return b * Div + (int)Math.Round((x - b) * Div / g) * g;
        }

        // 音を刻みに合わせ、同じ高さで重なる音はつなげる
        var iv = new List<(int S, int E, int P)>();
        foreach (var grp in raw.GroupBy(n => n.P))
        {
            var list = grp.Select(n => (S: Q(n.S), E: Math.Max(Q(n.S) + 1, Q(n.E)))).OrderBy(x => x.S).ToList();
            int cs = -1, ce = -1;
            foreach (var (a, b) in list)
            {
                if (cs >= 0 && a < ce) { ce = Math.Max(ce, b); continue; }
                if (cs >= 0) iv.Add((cs, ce, grp.Key));
                cs = a; ce = b;
            }
            if (cs >= 0) iv.Add((cs, ce, grp.Key));
        }
        var part = new ScorePart { Name = t.Name };
        part.Clef = drums ? ClefKind.Percussion : iv.Count > 0 && iv.Average(x => x.P) < 57 ? ClefKind.Bass : ClefKind.Treble;

        int prevNum = 0, prevDen = 0, tupletId = 0;
        foreach (var b in bars)
        {
            int bs = Exact(b.Start), len = Len(b), be = bs + len;
            var m = new ScoreMeasure { Bar = b.Bar, StartBeat = b.Start, Num = b.Num, Den = b.Den, Len = len, NewTime = b.Num != prevNum || b.Den != prevDen };
            prevNum = b.Num; prevDen = b.Den;
            // 区切り：小節の頭と終わり、この小節にかかる音の始まりと終わり
            var cuts = new SortedSet<int> { bs, be };
            foreach (var (a, e, _) in iv)
            {
                if (a > bs && a < be) cuts.Add(a);
                if (e > bs && e < be) cuts.Add(e);
            }
            var pts = cuts.ToList();
            var segs = new List<(int A, int B, List<(int P, bool TStop, bool TStart)> N)>();
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                int a = pts[i], z = pts[i + 1];
                var n = iv.Where(x => x.S <= a && x.E >= z).OrderBy(x => x.P).Select(x => (P: x.P, TStop: x.S < a, TStart: x.E > z)).ToList();
                if (n.Count == 0 && segs.Count > 0 && segs[^1].N.Count == 0) segs[^1] = (segs[^1].A, z, segs[^1].N);
                else segs.Add((a, z, n));
            }
            if (segs.Count == 1 && segs[0].N.Count == 0)
                m.Events.Add(new ScoreEvent { Start = 0, Dur = len, Type = 16, FullBar = true });
            else
                foreach (var (a, z, n) in segs)
                {
                    var pieces = Split(a, z - a, bs, G, BeatUnit(b.Num, b.Den));
                    for (int k = 0; k < pieces.Count; k++)
                    {
                        var pc = pieces[k];
                        var ev = new ScoreEvent { Start = pc.Pos - bs, Dur = pc.Dur, Type = pc.Type, Dot = pc.Dot, Tuplet = pc.Tup };
                        foreach (var (pitch, tstop, tstart) in n)
                        {
                            var note = new ScoreNote
                            {
                                Midi = pitch,
                                TieStop = !drums && (k > 0 || tstop), TieStart = !drums && (k < pieces.Count - 1 || tstart),
                            };
                            if (drums) (note.Step, note.Octave, note.XHead) = DrumPlace(pitch);
                            else (note.Step, note.Alter, note.Octave) = Spell(pitch, fifths);
                            // ドラムで次の拍にかかった残りは書かない（休符にする）
                            if (drums && k > 0) continue;
                            if (!ev.Notes.Any(x => x.Diatonic == note.Diatonic && x.XHead == note.XHead)) ev.Notes.Add(note);
                        }
                        m.Events.Add(ev);
                    }
                }
            // 3連符のまとまりに通し番号を振り、始まりと終わりの印を付ける
            foreach (var grp in m.Events.Where(e => e.Tuplet != 0).GroupBy(e => e.Tuplet).ToList())
            {
                tupletId++;
                foreach (var e in grp) e.Tuplet = tupletId;
                grp.First().TupletStart = true;
                grp.Last().TupletStop = true;
            }
            if (!drums) MarkAccidentals(m, fifths);
            part.Measures.Add(m);
        }
        return part;
    }

    /// <summary>ドラムの音を、ドラム譜の五線の位置と符頭の形にする（ト音記号の五線の位置で表す）。</summary>
    public static (int Step, int Octave, bool X) DrumPlace(int midi) => midi switch
    {
        35 or 36 => (3, 4, false),                  // バスドラム：F4
        38 or 40 => (0, 5, false),                  // スネア：C5
        37 or 39 => (0, 5, true),                   // リム・クラップ：C5 の ×
        42 or 46 => (4, 5, true),                   // ハイハット：G5 の ×
        44 => (1, 4, true),                         // ペダルのハイハット：D4 の ×
        49 or 52 or 55 or 57 => (5, 5, true),       // クラッシュなど：A5 の ×
        51 or 53 or 59 => (3, 5, true),             // ライド：F5 の ×
        48 or 50 => (2, 5, false),                  // ハイタム：E5
        45 or 47 => (1, 5, false),                  // ミッドタム：D5
        41 or 43 => (5, 4, false),                  // フロアタム：A4
        _ => (2, 4, false),
    };

    /// <summary>連桁でまとめる長さ（4分音符＝12）。8分の6拍子などは付点4分で1拍。</summary>
    public static int BeatUnit(int num, int den) => den == 8 && num % 3 == 0 && num > 3 ? 18 : Math.Max(1, 48 / den);

    static readonly (int V, int Type, bool Dot)[] Values = [(48, 16, false), (36, 8, true), (24, 8, false), (18, 4, true), (12, 4, false), (9, 2, true), (6, 2, false), (3, 1, false)];

    /// <summary>長さを書ける音符に分ける。pos は曲の頭からの位置。3連符の拍では、拍（16分の3連は半拍）ごとに区切る。</summary>
    static List<(int Pos, int Dur, int Type, bool Dot, int Tup)> Split(int pos, int len, int bs, Func<int, int> grid, int beat)
    {
        var r = new List<(int, int, int, bool, int)>();
        while (len > 0)
        {
            int bi = pos / Div, g = grid(bi);
            if (g == 3)
            {
                // 普通の拍：次の3連符の拍の手前までを、書ける音符に分ける
                int lim = len;
                for (int k = bi + 1; k * Div < pos + len; k++)
                    if (grid(k) != 3) { lim = k * Div - pos; break; }
                int rel = pos - bs;
                var pick = Values.FirstOrDefault(v => v.V <= lim && rel % Math.Min(v.Type * 3, Math.Max(beat, 1)) == 0);
                if (pick.V == 0) pick = Values.FirstOrDefault(v => v.V <= lim);
                if (pick.V == 0) pick = (lim, 1, false);
                r.Add((pos, pick.V, pick.Type, pick.Dot, 0));
                pos += pick.V; len -= pick.V;
            }
            else if (g is 8 or 9)
            {
                // 4分の3連符：2拍で1つのまとまり（4分の3連＝8、2分の3連＝16）
                int gs = (g == 8 ? bi : bi - 1) * Div, glen = 2 * Div;
                int lim = Math.Min(len, gs + glen - pos);
                if (pos == gs && lim == glen) r.Add((pos, glen, 8, false, 0));
                else
                {
                    int d = lim >= 16 && (pos - gs) % 8 == 0 ? 16 : Math.Min(8, lim);
                    r.Add((pos, d, d >= 16 ? 8 : 4, false, gs + 1));
                }
                int used = r[^1].Item2;
                pos += used; len -= used;
            }
            else
            {
                int glen = g == 4 ? Div : Div / 2;
                int gs = bi * Div + (pos - bi * Div) / glen * glen;
                int lim = Math.Min(len, gs + glen - pos);
                if (pos == gs && lim == glen)
                    r.Add((pos, glen, g == 4 ? 4 : 2, false, 0));              // まとまり全体なら普通の4分・8分
                else
                {
                    int d = g == 4 ? (lim >= 8 ? 8 : 4) : (lim >= 4 ? 4 : 2);
                    if (d > lim) d = lim;
                    int type = g == 4 ? (d >= 8 ? 4 : 2) : (d >= 4 ? 2 : 1);
                    r.Add((pos, d, type, false, gs + 1));
                }
                int used = r[^1].Item2;
                pos += used; len -= used;
            }
        }
        return r;
    }

    public static (int Fifths, bool Minor) KeyFifths(string key)
    {
        int root; bool minor;
        try { (root, minor) = Scales.Parse(key); } catch (DawException) { return (0, false); }
        int major = minor ? (root + 3) % 12 : root;
        bool flat = key.Contains('b') || key.Contains('♭');
        int[] sharps = [0, 7, 2, 9, 4, 11, 6, 1], flats = [0, 5, 10, 3, 8, 1, 6, 11];
        int si = Array.IndexOf(sharps, major), fi = Array.IndexOf(flats, major);
        if (flat && fi >= 0) return (-fi, minor);
        if (si >= 0) return (si, minor);
        return (-fi, minor);
    }

    static readonly int[] SharpOrder = [3, 0, 4, 1, 5, 2, 6], FlatOrder = [6, 2, 5, 1, 4, 0, 3];

    /// <summary>調号でシャープ・フラットが付く音（C=0 … B=6 ごとの変化）。</summary>
    public static int[] KeyAlters(int fifths)
    {
        var a = new int[7];
        for (int i = 0; i < Math.Min(7, Math.Abs(fifths)); i++)
            a[fifths > 0 ? SharpOrder[i] : FlatOrder[i]] = fifths > 0 ? 1 : -1;
        return a;
    }

    public static IEnumerable<int> KeySigSteps(int fifths) => (fifths > 0 ? SharpOrder : FlatOrder).Take(Math.Min(7, Math.Abs(fifths)));

    /// <summary>MIDI の高さを音名（C=0 … B=6）・変化・オクターブにする。調に合わせてシャープかフラットで書く。</summary>
    public static (int Step, int Alter, int Octave) Spell(int midi, int fifths)
    {
        int pc = midi % 12, oct = midi / 12 - 1;
        var ka = KeyAlters(fifths);
        // 調の音ならその書き方を使う（F# 長調の E# など）
        for (int st = 0; st < 7; st++)
        {
            int natural = new[] { 0, 2, 4, 5, 7, 9, 11 }[st];
            int v = natural + ka[st];
            if (((v % 12) + 12) % 12 == pc)
            {
                int o = oct + (v < 0 ? 1 : v >= 12 ? -1 : 0);
                return (st, ka[st], o);
            }
        }
        // 調に無い音：シャープの調でも B♭・E♭ はフラットで、フラットの調でも F# はシャープで書く
        (int, int)[] sharp = [(0, 0), (0, 1), (1, 0), (2, -1), (2, 0), (3, 0), (3, 1), (4, 0), (4, 1), (5, 0), (6, -1), (6, 0)];
        (int, int)[] flat = [(0, 0), (1, -1), (1, 0), (2, -1), (2, 0), (3, 0), (3, 1), (4, 0), (5, -1), (5, 0), (6, -1), (6, 0)];
        var (s, a) = (fifths < 0 ? flat : sharp)[pc];
        return (s, a, oct);
    }

    /// <summary>小節の中で、調号やそれまでの臨時記号と違う音に臨時記号を付ける。</summary>
    static void MarkAccidentals(ScoreMeasure m, int fifths)
    {
        var ka = KeyAlters(fifths);
        var state = new Dictionary<int, int>();
        foreach (var ev in m.Events)
            foreach (var n in ev.Notes)
            {
                int cur = state.TryGetValue(n.Diatonic, out var c) ? c : ka[n.Step];
                if (n.TieStop && ev.Start == 0) { state[n.Diatonic] = n.Alter; if (cur != n.Alter) n.Accidental = n.Alter; continue; }
                if (n.TieStop) { state[n.Diatonic] = n.Alter; continue; }
                if (cur != n.Alter) n.Accidental = n.Alter;
                state[n.Diatonic] = n.Alter;
            }
    }

    public static string TypeName(int type) => type switch { 16 => "whole", 8 => "half", 4 => "quarter", 2 => "eighth", _ => "16th" };
}

/// <summary>MusicXML（楽譜ソフトの共通の形式）で書き出す。</summary>
public static class MusicXmlWriter
{
    static readonly string[] Steps = ["C", "D", "E", "F", "G", "A", "B"];

    public static void Write(string path, Project p)
    {
        var s = Score.Build(p);
        var set = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var w = XmlWriter.Create(path, set);
        w.WriteStartDocument();
        w.WriteDocType("score-partwise", "-//Recordare//DTD MusicXML 4.0 Partwise//EN", "http://www.musicxml.org/dtds/partwise.dtd", null);
        w.WriteStartElement("score-partwise");
        w.WriteAttributeString("version", "4.0");
        w.WriteStartElement("work"); w.WriteElementString("work-title", s.Title); w.WriteEndElement();
        w.WriteStartElement("identification");
        w.WriteStartElement("encoding"); w.WriteElementString("software", "Tekuteku DAW"); w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("part-list");
        for (int i = 0; i < s.Parts.Count; i++)
        {
            w.WriteStartElement("score-part"); w.WriteAttributeString("id", $"P{i + 1}");
            w.WriteElementString("part-name", s.Parts[i].Name);
            w.WriteEndElement();
        }
        w.WriteEndElement();

        for (int pi = 0; pi < s.Parts.Count; pi++)
        {
            var part = s.Parts[pi];
            w.WriteStartElement("part"); w.WriteAttributeString("id", $"P{pi + 1}");
            for (int mi = 0; mi < part.Measures.Count; mi++)
            {
                var m = part.Measures[mi];
                w.WriteStartElement("measure"); w.WriteAttributeString("number", m.Bar.ToString(CultureInfo.InvariantCulture));
                if (mi == 0 || m.NewTime)
                {
                    w.WriteStartElement("attributes");
                    if (mi == 0)
                    {
                        w.WriteElementString("divisions", Score.Div.ToString(CultureInfo.InvariantCulture));
                        w.WriteStartElement("key");
                        w.WriteElementString("fifths", (part.Drums ? 0 : s.Fifths).ToString(CultureInfo.InvariantCulture));
                        w.WriteElementString("mode", s.Minor ? "minor" : "major");
                        w.WriteEndElement();
                    }
                    if (m.NewTime)
                    {
                        w.WriteStartElement("time");
                        w.WriteElementString("beats", m.Num.ToString(CultureInfo.InvariantCulture));
                        w.WriteElementString("beat-type", m.Den.ToString(CultureInfo.InvariantCulture));
                        w.WriteEndElement();
                    }
                    if (mi == 0)
                    {
                        w.WriteStartElement("clef");
                        w.WriteElementString("sign", part.Clef switch { ClefKind.Bass => "F", ClefKind.Percussion => "percussion", _ => "G" });
                        if (!part.Drums) w.WriteElementString("line", part.Clef == ClefKind.Bass ? "4" : "2");
                        w.WriteEndElement();
                    }
                    w.WriteEndElement();
                }
                if (pi == 0)
                {
                    if (s.Markers[mi] is { } mk)
                    {
                        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "above");
                        w.WriteStartElement("direction-type"); w.WriteElementString("rehearsal", mk); w.WriteEndElement();
                        w.WriteEndElement();
                    }
                    if (mi == 0) Tempo(w, s.Bpm, 0);
                }
                foreach (var ev in m.Events)
                {
                    if (pi == 0)
                    {
                        foreach (var (pos, name) in s.Chords[mi].Where(c => c.Pos >= ev.Start && c.Pos < ev.Start + ev.Dur)) Harmony(w, name, pos - ev.Start);
                        foreach (var (pos, bpm) in s.Tempos[mi].Where(c => c.Pos >= ev.Start && c.Pos < ev.Start + ev.Dur)) Tempo(w, bpm, pos - ev.Start);
                    }
                    if (ev.IsRest) { Note(w, ev, null, false, part.Drums); continue; }
                    for (int k = 0; k < ev.Notes.Count; k++) Note(w, ev, ev.Notes[k], k > 0, part.Drums);
                }
                if (mi == part.Measures.Count - 1)
                {
                    w.WriteStartElement("barline"); w.WriteAttributeString("location", "right");
                    w.WriteElementString("bar-style", "light-heavy");
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    static void Tempo(XmlWriter w, double bpm, int offset)
    {
        string v = Math.Round(bpm, 2).ToString(CultureInfo.InvariantCulture);
        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "above");
        w.WriteStartElement("direction-type");
        w.WriteStartElement("metronome");
        w.WriteElementString("beat-unit", "quarter");
        w.WriteElementString("per-minute", v);
        w.WriteEndElement();
        w.WriteEndElement();
        if (offset > 0) w.WriteElementString("offset", offset.ToString(CultureInfo.InvariantCulture));
        w.WriteStartElement("sound"); w.WriteAttributeString("tempo", v); w.WriteEndElement();
        w.WriteEndElement();
    }

    static void Note(XmlWriter w, ScoreEvent ev, ScoreNote? n, bool chord, bool drums)
    {
        w.WriteStartElement("note");
        if (chord) w.WriteElementString("chord", "");
        if (n == null)
        {
            w.WriteStartElement("rest");
            if (ev.FullBar) w.WriteAttributeString("measure", "yes");
            w.WriteEndElement();
        }
        else if (drums)
        {
            w.WriteStartElement("unpitched");
            w.WriteElementString("display-step", Steps[n.Step]);
            w.WriteElementString("display-octave", n.Octave.ToString(CultureInfo.InvariantCulture));
            w.WriteEndElement();
        }
        else
        {
            w.WriteStartElement("pitch");
            w.WriteElementString("step", Steps[n.Step]);
            if (n.Alter != 0) w.WriteElementString("alter", n.Alter.ToString(CultureInfo.InvariantCulture));
            w.WriteElementString("octave", n.Octave.ToString(CultureInfo.InvariantCulture));
            w.WriteEndElement();
        }
        w.WriteElementString("duration", ev.Dur.ToString(CultureInfo.InvariantCulture));
        if (n?.TieStop == true) { w.WriteStartElement("tie"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
        if (n?.TieStart == true) { w.WriteStartElement("tie"); w.WriteAttributeString("type", "start"); w.WriteEndElement(); }
        w.WriteElementString("voice", "1");
        if (!ev.FullBar)
        {
            w.WriteElementString("type", Score.TypeName(ev.Type));
            if (ev.Dot) w.WriteElementString("dot", "");
        }
        if (n?.Accidental is { } acc) w.WriteElementString("accidental", acc switch { 1 => "sharp", -1 => "flat", 2 => "double-sharp", -2 => "flat-flat", _ => "natural" });
        if (ev.Tuplet != 0)
        {
            w.WriteStartElement("time-modification");
            w.WriteElementString("actual-notes", "3");
            w.WriteElementString("normal-notes", "2");
            w.WriteEndElement();
        }
        if (drums && n != null) w.WriteElementString("stem", "up");
        if (n?.XHead == true) w.WriteElementString("notehead", "x");
        bool tup = !chord && (ev.TupletStart || ev.TupletStop);
        if (n != null && (n.TieStart || n.TieStop) || tup)
        {
            w.WriteStartElement("notations");
            if (n?.TieStop == true) { w.WriteStartElement("tied"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
            if (n?.TieStart == true) { w.WriteStartElement("tied"); w.WriteAttributeString("type", "start"); w.WriteEndElement(); }
            if (!chord && ev.TupletStart) { w.WriteStartElement("tuplet"); w.WriteAttributeString("type", "start"); w.WriteEndElement(); }
            if (!chord && ev.TupletStop) { w.WriteStartElement("tuplet"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    static readonly Dictionary<string, string> Kinds = new()
    {
        [""] = "major", ["M"] = "major", ["m"] = "minor", ["7"] = "dominant", ["M7"] = "major-seventh", ["maj7"] = "major-seventh",
        ["m7"] = "minor-seventh", ["dim"] = "diminished", ["dim7"] = "diminished-seventh", ["m7b5"] = "half-diminished",
        ["aug"] = "augmented", ["sus4"] = "suspended-fourth", ["sus2"] = "suspended-second", ["6"] = "major-sixth",
        ["m6"] = "minor-sixth", ["add9"] = "major", ["9"] = "dominant-ninth", ["m9"] = "minor-ninth", ["M9"] = "major-ninth",
        ["7sus4"] = "dominant", ["mM7"] = "major-minor",
    };

    static void Harmony(XmlWriter w, string name, int offset)
    {
        var m = Regex.Match(name.Trim(), @"^([A-G])([#b♯♭]?)([^/]*)(?:/([A-G])([#b♯♭]?))?$");
        if (!m.Success) return;
        static string Alter(string a) => a is "#" or "♯" ? "1" : a is "b" or "♭" ? "-1" : "";
        w.WriteStartElement("harmony");
        w.WriteStartElement("root");
        w.WriteElementString("root-step", m.Groups[1].Value);
        if (Alter(m.Groups[2].Value) is { Length: > 0 } ra) w.WriteElementString("root-alter", ra);
        w.WriteEndElement();
        string q = m.Groups[3].Value;
        w.WriteStartElement("kind");
        w.WriteAttributeString("text", q);
        w.WriteString(Kinds.TryGetValue(q, out var k) ? k : "other");
        w.WriteEndElement();
        if (m.Groups[4].Success)
        {
            w.WriteStartElement("bass");
            w.WriteElementString("bass-step", m.Groups[4].Value);
            if (Alter(m.Groups[5].Value) is { Length: > 0 } ba) w.WriteElementString("bass-alter", ba);
            w.WriteEndElement();
        }
        if (offset > 0) w.WriteElementString("offset", offset.ToString(CultureInfo.InvariantCulture));
        w.WriteEndElement();
    }
}

/// <summary>楽譜を描く。画面と印刷で同じものを使う。</summary>
public sealed class ScoreLayout
{
    public const double Sp = 8;                 // 五線の間隔
    const double StaffH = Sp * 4;
    const double StaffGap = 84;                 // 同じ段の五線どうしの上端の間隔
    const double SystemGap = 46;
    const double LeftPad = 16;

    public sealed class Line
    {
        public int First, Count;                // 小節の範囲
        public double Top;                      // 1本目の五線の上端
        public double Height;
        public double[] MeasureX = [];          // 各小節の左端（Count+1 個。最後は右端）
        public double HeaderW;
        public List<Dictionary<int, double>> PosX = [];   // 小節ごと：16分音符の位置 → x
    }

    public Score Score { get; }
    public double Width { get; }
    public double Height { get; private set; }
    public List<Line> Lines { get; } = [];
    readonly double _titleH;
    double _nameW;
    readonly bool _showTitle;

    static readonly Typeface Sym = new(new FontFamily("Segoe UI Symbol"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Brush Ink = Theme.B("#1F2933");
    static readonly Pen LinePen = Theme.P("#1F2933", 1), StemPen = Theme.P("#1F2933", 1.2), BarPen = Theme.P("#1F2933", 1.2),
        LedgerPen = Theme.P("#1F2933", 1.2), ThickPen = Theme.P("#1F2933", 4), TiePen = Theme.P("#1F2933", 1.3);

    public ScoreLayout(Score score, double width, bool showTitle = true)
    {
        Score = score;
        Width = Math.Max(320, width);
        _showTitle = showTitle;
        _titleH = showTitle && score.Title.Length > 0 ? 54 : 12;
        _nameW = score.Parts.Count > 1 ? score.Parts.Max(p => Text(p.Name, 12).Width) + 12 : 0;
        Layout();
    }

    double PartsH => (Score.Parts.Count - 1) * StaffGap + StaffH;

    static double Gap(int d) => 15 + 10.5 * Math.Sqrt(d / 3.0);

    (Dictionary<int, double> Pos, double W) MeasureContent(int mi)
    {
        var points = new SortedSet<int>();
        int len = Score.Parts[0].Measures[mi].Len;
        bool acc = false;
        foreach (var p in Score.Parts)
            foreach (var ev in p.Measures[mi].Events) { points.Add(ev.Start); acc |= ev.Notes.Any(n => n.Accidental != null); }
        foreach (var (pos, _) in Score.Chords[mi]) points.Add(pos);
        var list = points.ToList();
        var map = new Dictionary<int, double>();
        double x = 12;
        for (int i = 0; i < list.Count; i++)
        {
            int next = i + 1 < list.Count ? list[i + 1] : len;
            bool hasAcc = Score.Parts.Any(p => p.Measures[mi].Events.Any(e => e.Start == list[i] && e.Notes.Any(n => n.Accidental != null)));
            if (hasAcc) x += 9;
            map[list[i]] = x;
            double g = Gap(Math.Max(1, next - list[i]));
            if (Score.Chords[mi].Any(c => c.Pos == list[i])) g = Math.Max(g, 12 + Score.Chords[mi].First(c => c.Pos == list[i]).Name.Length * 7.5);
            x += g;
        }
        _ = acc;
        return (map, x + 4);
    }

    double HeaderWidth(int mi, bool first)
    {
        double w = 34 + Math.Abs(Score.Fifths) * 9;
        var m = Score.Parts[0].Measures[mi];
        if (first && mi == 0 || m.NewTime) w += 24;
        return w;
    }

    void Layout()
    {
        int n = Score.MeasureCount;
        var contents = Enumerable.Range(0, n).Select(MeasureContent).ToList();
        double avail = Width - LeftPad * 2;
        double y = _titleH + 28;
        int i = 0;
        while (i < n)
        {
            var line = new Line { First = i };
            line.HeaderW = HeaderWidth(i, true) + (i == 0 ? _nameW : 0);
            double used = line.HeaderW;
            int count = 0;
            while (i + count < n)
            {
                double w = contents[i + count].W + (count > 0 && Score.Parts[0].Measures[i + count].NewTime ? 26 : 0);
                if (count > 0 && used + w > avail) break;
                used += w; count++;
            }
            line.Count = count;
            bool last = i + count >= n;
            double natural = used - line.HeaderW;
            double target = avail - line.HeaderW;
            double scale = last && natural < target * 0.65 ? 1 : target / natural;
            line.MeasureX = new double[count + 1];
            double x = LeftPad + line.HeaderW;
            for (int k = 0; k < count; k++)
            {
                int mi = i + k;
                line.MeasureX[k] = x;
                double extra = k > 0 && Score.Parts[0].Measures[mi].NewTime ? 26 : 0;
                var map = contents[mi].Pos.ToDictionary(kv => kv.Key, kv => x + extra + kv.Value * scale);
                line.PosX.Add(map);
                x += (contents[mi].W + extra) * scale;
            }
            line.MeasureX[count] = x;
            bool chordsHere = Enumerable.Range(i, count).Any(mi => Score.Chords[mi].Count > 0 || Score.Markers[mi] != null || Score.Tempos[mi].Count > 0 || mi == 0);
            line.Top = Math.Round(y + (chordsHere ? 30 : 10));
            line.Height = (line.Top - y) + PartsH + 26;
            y += line.Height + SystemGap;
            Lines.Add(line);
            i += count;
        }
        Height = y;
    }

    double StaffTop(Line l, int part) => l.Top + part * StaffGap;

    /// <summary>五線の中の位置（下の線から半間隔いくつ上か）を y にする。</summary>
    static double Y(double staffTop, ClefKind clef, int diatonic)
    {
        int bottomRef = clef == ClefKind.Bass ? 2 * 7 + 4 : 4 * 7 + 2;   // ト音：E4、ヘ音：G2
        return staffTop + StaffH - (diatonic - bottomRef) * Sp / 2;
    }

    /// <summary>曲の位置（拍）の x と、その段の上下。</summary>
    public (double X, double Top, double Bottom)? Locate(double beat)
    {
        foreach (var l in Lines)
            for (int k = 0; k < l.Count; k++)
            {
                var m = Score.Parts[0].Measures[l.First + k];
                double end = m.StartBeat + m.Len / (double)Score.Div;
                bool lastMeasure = l.First + k == Score.MeasureCount - 1;
                if (beat < m.StartBeat - 1e-9 || (beat >= end - 1e-9 && !lastMeasure)) continue;
                double pos = Math.Min((beat - m.StartBeat) * Score.Div, m.Len);
                var pts = l.PosX[k].OrderBy(kv => kv.Key).ToList();
                double x0 = l.MeasureX[k] + 6, p0 = 0;
                double x = l.MeasureX[k + 1];
                foreach (var (p, px) in pts.Select(kv => (kv.Key, kv.Value)))
                {
                    if (p > pos) { x = x0 + (px - x0) * (pos - p0) / Math.Max(1e-9, p - p0); break; }
                    x0 = px; p0 = p;
                    x = double.NaN;
                }
                if (double.IsNaN(x)) x = x0 + (l.MeasureX[k + 1] - 4 - x0) * (pos - p0) / Math.Max(1e-9, m.Len - p0);
                return (x, l.Top - 8, l.Top + PartsH + 8);
            }
        return null;
    }

    /// <summary>クリックした場所を曲の位置（拍）にする。</summary>
    public double? BeatAt(Point pt)
    {
        foreach (var l in Lines)
        {
            if (pt.Y < l.Top - 30 || pt.Y > l.Top + PartsH + 30) continue;
            for (int k = 0; k < l.Count; k++)
            {
                if (pt.X < l.MeasureX[k] || pt.X > l.MeasureX[k + 1]) continue;
                var m = Score.Parts[0].Measures[l.First + k];
                var best = l.PosX[k].OrderBy(kv => Math.Abs(kv.Value - pt.X)).FirstOrDefault();
                int pos = l.PosX[k].Count == 0 || pt.X < best.Value - 18 && best.Key == 0 ? 0 : best.Key;
                return m.StartBeat + pos / (double)Score.Div;
            }
        }
        return null;
    }

    FormattedText Text(string s, double size, Typeface? face = null, Brush? brush = null) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face ?? Theme.Face, size, brush ?? Ink, 1.0);

    static readonly Dictionary<string, Geometry> GlyphCache = [];

    /// <summary>記号（Segoe UI Symbol）を、形の上端と下端が top・bottom に来るように描く。x は左端、center なら中央。</summary>
    static double FitGlyph(DrawingContext dc, string s, double x, double top, double bottom, bool center = false)
    {
        if (!GlyphCache.TryGetValue(s, out var g))
        {
            var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sym, 100, Brushes.Black, 1.0);
            g = ft.BuildGeometry(new Point(0, 0));
            g.Freeze();
            GlyphCache[s] = g;
        }
        var b = g.Bounds;
        double k = (bottom - top) / b.Height;
        double w = b.Width * k;
        var tg = new TransformGroup();
        tg.Children.Add(new TranslateTransform(-b.X, -b.Y));
        tg.Children.Add(new ScaleTransform(k, k));
        tg.Children.Add(new TranslateTransform(center ? x - w / 2 : x, top));
        dc.PushTransform(tg);
        dc.DrawGeometry(Ink, null, g);
        dc.Pop();
        return w;
    }

    public void Draw(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
        if (_showTitle && Score.Title.Length > 0)
        {
            var t = Text(Score.Title, 22, Theme.Bold);
            dc.DrawText(t, new Point((Width - t.Width) / 2, 14));
        }
        for (int li = 0; li < Lines.Count; li++) DrawLine(dc, Lines[li], li);
    }

    void DrawLine(DrawingContext dc, Line l, int li)
    {
        double left = LeftPad + (l.First == 0 ? _nameW : 0), right = l.MeasureX[l.Count];
        for (int pi = 0; pi < Score.Parts.Count; pi++)
        {
            var part = Score.Parts[pi];
            double top = StaffTop(l, pi);
            for (int k = 0; k < 5; k++) dc.DrawLine(LinePen, new Point(left, top + k * Sp + 0.5), new Point(right, top + k * Sp + 0.5));
            // 音部記号・調号・拍子
            if (part.Clef == ClefKind.Treble) FitGlyph(dc, "\U0001D11E", left + 3, top - 1.7 * Sp, top + 5.6 * Sp);
            else if (part.Clef == ClefKind.Bass) FitGlyph(dc, "\U0001D122", left + 3, top - 0.05 * Sp, top + 3.1 * Sp);
            else
            {
                dc.DrawRectangle(Ink, null, new Rect(left + 8, top + Sp, 3, 2 * Sp));
                dc.DrawRectangle(Ink, null, new Rect(left + 14, top + Sp, 3, 2 * Sp));
            }
            double x = left + 30;
            foreach (int st in part.Drums ? [] : Score.KeySigSteps(Score.Fifths))
            {
                int d = KeySigDiatonic(st, Score.Fifths > 0, part.Clef);
                DrawAccidental(dc, Score.Fifths > 0 ? 1 : -1, x, Y(top, part.Clef, d));
                x += 9;
            }
            var m0 = part.Measures[l.First];
            if (l.First == 0 || m0.NewTime) DrawTimeSig(dc, x + 4, top, m0.Num, m0.Den);
            if (l.First == 0 && _nameW > 0)
            {
                var nm = Text(part.Name, 12, Theme.Face, Theme.B("#3E4C59"));
                dc.DrawText(nm, new Point(left - 8 - nm.Width, top + 2 * Sp - nm.Height / 2));
            }
        }
        // 段の左の線（パートが複数なら全部を結ぶ）
        double sysTop = StaffTop(l, 0), sysBot = StaffTop(l, Score.Parts.Count - 1) + StaffH;
        dc.DrawLine(BarPen, new Point(left, sysTop), new Point(left, sysBot));
        // 小節番号
        if (l.First > 0) dc.DrawText(Text((l.First + 1).ToString(CultureInfo.InvariantCulture), 10, Theme.Face, Theme.B("#7B8794")), new Point(left, sysTop - 16));

        for (int k = 0; k < l.Count; k++)
        {
            int mi = l.First + k;
            double mx = l.MeasureX[k], mx2 = l.MeasureX[k + 1];
            bool final = mi == Score.MeasureCount - 1;
            // 小節線
            if (final)
            {
                dc.DrawLine(BarPen, new Point(mx2 - 6, sysTop), new Point(mx2 - 6, sysBot));
                dc.DrawLine(ThickPen, new Point(mx2 - 2, sysTop), new Point(mx2 - 2, sysBot));
            }
            else
                for (int pi = 0; pi < Score.Parts.Count; pi++)
                {
                    double top = StaffTop(l, pi);
                    dc.DrawLine(BarPen, new Point(mx2, top), new Point(mx2, pi < Score.Parts.Count - 1 ? StaffTop(l, pi + 1) : top + StaffH));
                }
            // 途中の拍子の変化
            var m0 = Score.Parts[0].Measures[mi];
            if (k > 0 && m0.NewTime)
                for (int pi = 0; pi < Score.Parts.Count; pi++) DrawTimeSig(dc, mx + 6, StaffTop(l, pi), m0.Num, m0.Den);
            // コード・マーカー・テンポ（上の五線の上）
            double above = sysTop - 12;
            if (Score.Markers[mi] is { } mk)
            {
                var t = Text(mk, 12, Theme.Bold);
                var r = new Rect(mi == 0 ? LeftPad + _nameW : mx + 2, above - 30, t.Width + 8, t.Height + 2);
                dc.DrawRectangle(Brushes.White, Theme.P("#1F2933", 1), r);
                dc.DrawText(t, new Point(r.X + 4, r.Y + 1));
            }
            if (mi == 0)
                DrawTempo(dc, Score.Bpm, LeftPad + _nameW + 4 + (Score.Markers[0] != null ? Text(Score.Markers[0]!, 12, Theme.Bold).Width + 30 : 0), above - 30);
            foreach (var (pos, bpm) in Score.Tempos[mi])
                if (l.PosX[k].TryGetValue(pos, out var tx)) DrawTempo(dc, bpm, tx, above - 30);
            foreach (var (pos, name) in Score.Chords[mi])
                if (l.PosX[k].TryGetValue(pos, out var cx))
                    dc.DrawText(Text(name, 13, Theme.Bold), new Point(cx - 4, above - 8));

            for (int pi = 0; pi < Score.Parts.Count; pi++) DrawMeasure(dc, l, k, pi);
        }
    }

    void DrawTempo(DrawingContext dc, double bpm, double x, double y)
    {
        FitGlyph(dc, "\u2669", x, y + 1, y + 15);
        dc.DrawText(Text(" = " + Math.Round(bpm, 1).ToString(CultureInfo.InvariantCulture), 12), new Point(x + 8, y));
    }

    static int KeySigDiatonic(int step, bool sharp, ClefKind clef)
    {
        // ト音記号の位置：シャープ F5 C5 G5 D5 A4 E5 B4、フラット B4 E5 A4 D5 G4 C5 F4
        int d = sharp ? step switch { 3 => 38, 0 => 35, 4 => 39, 1 => 36, 5 => 33, 2 => 37, _ => 34 }
                      : step switch { 6 => 34, 2 => 37, 5 => 33, 1 => 36, 4 => 32, 0 => 35, _ => 31 };
        return clef == ClefKind.Bass ? d - 14 : d;
    }

    void DrawTimeSig(DrawingContext dc, double x, double top, int num, int den)
    {
        var a = Text(num.ToString(CultureInfo.InvariantCulture), 19, new Typeface(new FontFamily("Times New Roman"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
        var b = Text(den.ToString(CultureInfo.InvariantCulture), 19, new Typeface(new FontFamily("Times New Roman"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
        double w = Math.Max(a.Width, b.Width);
        dc.DrawText(a, new Point(x + (w - a.Width) / 2, top + Sp - a.Baseline + 6));
        dc.DrawText(b, new Point(x + (w - b.Width) / 2, top + 3 * Sp - b.Baseline + 6));
    }

    void DrawAccidental(DrawingContext dc, int alter, double x, double y)
    {
        if (alter == -1) FitGlyph(dc, "\u266D", x, y - 1.75 * Sp, y + 0.55 * Sp, true);
        else FitGlyph(dc, alter == 1 ? "\u266F" : "\u266E", x, y - 1.35 * Sp, y + 1.35 * Sp, true);
    }

    void DrawMeasure(DrawingContext dc, Line l, int k, int pi)
    {
        int mi = l.First + k;
        var part = Score.Parts[pi];
        var m = part.Measures[mi];
        double top = StaffTop(l, pi);
        // 真ん中の線：ト音 B4、ヘ音 D3。ドラム譜は符幹をいつも上に向ける
        int mid = part.Drums ? int.MaxValue : part.Clef == ClefKind.Bass ? 3 * 7 + 1 : 4 * 7 + 6;
        var evs = m.Events;
        var xs = evs.Select(e => l.PosX[k].TryGetValue(e.Start, out var v) ? v : l.MeasureX[k] + 10).ToList();

        // 連桁（8分・16分を拍ごとにまとめる）
        int beat = Score.BeatUnit(m.Num, m.Den);
        var groups = new List<List<int>>();
        for (int i = 0; i < evs.Count; i++)
        {
            var e = evs[i];
            bool beamable = !e.IsRest && e.Type <= 2;
            if (beamable && groups.Count > 0 && groups[^1].Count > 0)
            {
                var prev = evs[groups[^1][^1]];
                if (prev.Start + prev.Dur == e.Start && prev.Start / beat == e.Start / beat) { groups[^1].Add(i); continue; }
            }
            groups.Add(beamable ? [i] : []);
            if (!beamable) groups[^1] = [];
        }
        var inBeam = new Dictionary<int, (bool Up, double StemEndY)>();
        foreach (var g in groups.Where(g => g.Count >= 2))
        {
            var all = g.SelectMany(i => evs[i].Notes).ToList();
            bool up = all.Average(n => n.Diatonic) < mid;
            double Tip(int i)
            {
                var ns = evs[i].Notes;
                return up ? Y(top, part.Clef, ns.Max(n => n.Diatonic)) - 3.5 * Sp : Y(top, part.Clef, ns.Min(n => n.Diatonic)) + 3.5 * Sp;
            }
            double y = up ? g.Min(Tip) : g.Max(Tip);
            y = up ? Math.Min(y, top + 2 * Sp) : Math.Max(y, top + 2 * Sp);
            foreach (int i in g) inBeam[i] = (up, y);
            double hx(int i) => xs[i] + (up ? Sp * 0.62 : -Sp * 0.62);
            var beamBrush = Ink;
            double th = Sp * 0.5;
            double y1 = up ? y : y - th;
            dc.DrawRectangle(beamBrush, null, new Rect(hx(g[0]), y1, hx(g[^1]) - hx(g[0]) + 0.8, th));
            // 2本目（16分）
            for (int j = 0; j < g.Count; j++)
            {
                int i = g[j];
                if (evs[i].Type != 1) continue;
                double y2 = up ? y1 + th * 1.6 : y1 - th * 1.6;
                bool prev16 = j > 0 && evs[g[j - 1]].Type == 1, next16 = j < g.Count - 1 && evs[g[j + 1]].Type == 1;
                if (next16) dc.DrawRectangle(beamBrush, null, new Rect(hx(i), y2, hx(g[j + 1]) - hx(i) + 0.8, th));
                else if (!prev16)
                {
                    double len = Sp * 1.2;
                    double xa = j == g.Count - 1 ? hx(i) - len : hx(i);
                    dc.DrawRectangle(beamBrush, null, new Rect(xa, y2, len, th));
                }
            }
        }

        var topY = new double[evs.Count];
        var botY = new double[evs.Count];
        for (int i = 0; i < evs.Count; i++)
        {
            var e = evs[i];
            double x = xs[i];
            topY[i] = top + Sp; botY[i] = top + 3 * Sp;
            if (e.IsRest) { DrawRest(dc, e, e.FullBar ? (l.MeasureX[k] + l.MeasureX[k + 1]) / 2 : x, top); continue; }
            bool up; double stemEnd;
            if (inBeam.TryGetValue(i, out var b)) (up, stemEnd) = b;
            else
            {
                up = e.Notes.Average(n => n.Diatonic) < mid;
                stemEnd = up ? Y(top, part.Clef, e.Notes.Max(n => n.Diatonic)) - 3.5 * Sp : Y(top, part.Clef, e.Notes.Min(n => n.Diatonic)) + 3.5 * Sp;
                if (up && stemEnd > top + 2 * Sp) stemEnd = top + 2 * Sp;
                if (!up && stemEnd < top + 2 * Sp) stemEnd = top + 2 * Sp;
            }
            var sorted = e.Notes.OrderBy(n => n.Diatonic).ToList();
            // 2度でぶつかる音は符頭をずらす
            var shift = new bool[sorted.Count];
            for (int j = 1; j < sorted.Count; j++)
                if (sorted[j].Diatonic - sorted[j - 1].Diatonic == 1 && !shift[j - 1]) shift[j] = true;
            double hw = Sp * 0.62;
            for (int j = 0; j < sorted.Count; j++)
            {
                var n = sorted[j];
                double y = Y(top, part.Clef, n.Diatonic);
                double nx = x + (shift[j] ? (up ? 2 * hw : -2 * hw) : 0);
                // 加線
                if (n.Diatonic < (part.Clef == ClefKind.Bass ? 20 : 32) - 1)
                    for (int d = (part.Clef == ClefKind.Bass ? 18 : 30) - 2; d >= n.Diatonic; d -= 2) dc.DrawLine(LedgerPen, new Point(nx - hw - 3, Y(top, part.Clef, d) + 0.5), new Point(nx + hw + 3, Y(top, part.Clef, d) + 0.5));
                if (n.Diatonic > (part.Clef == ClefKind.Bass ? 26 : 38) + 1)
                    for (int d = (part.Clef == ClefKind.Bass ? 26 : 38) + 2; d <= n.Diatonic; d += 2) dc.DrawLine(LedgerPen, new Point(nx - hw - 3, Y(top, part.Clef, d) + 0.5), new Point(nx + hw + 3, Y(top, part.Clef, d) + 0.5));
                if (n.XHead) DrawXHead(dc, nx, y);
                else DrawHead(dc, nx, y, e.Type >= 8, e.Type == 16);
                topY[i] = Math.Min(topY[i], y - Sp); botY[i] = Math.Max(botY[i], y + Sp);
                if (n.Accidental is { } a) DrawAccidental(dc, a, x - hw - 8 - (shift.Any(s => s) && !up ? 2 * hw : 0), y);
                if (e.Dot)
                {
                    bool onLine = (n.Diatonic - (part.Clef == ClefKind.Bass ? 18 : 30)) % 2 == 0;
                    dc.DrawEllipse(Ink, null, new Point(x + hw + 6 + (shift.Any(s => s) && up ? 2 * hw : 0), y - (onLine ? Sp / 2 : 0)), 1.8, 1.8);
                }
                if (n.TieStart)
                {
                    double x2 = i + 1 < evs.Count ? xs[i + 1]
                        : k + 1 < l.Count ? (l.PosX[k + 1].TryGetValue(0, out var v0) ? v0 : l.MeasureX[k + 1] + 12)
                        : l.MeasureX[l.Count] + 6;
                    DrawTie(dc, nx, y, up, x2);
                }
            }
            if (e.Type < 16)
            {
                double sx = x + (up ? hw - 0.6 : -hw + 0.6);
                double y0 = up ? Y(top, part.Clef, sorted[0].Diatonic) : Y(top, part.Clef, sorted[^1].Diatonic);
                dc.DrawLine(StemPen, new Point(sx, y0), new Point(sx, stemEnd));
                if (!inBeam.ContainsKey(i) && e.Type <= 2) DrawFlags(dc, sx, stemEnd, up, e.Type == 1 ? 2 : 1);
                topY[i] = Math.Min(topY[i], stemEnd); botY[i] = Math.Max(botY[i], stemEnd);
            }
        }

        // 3連符の「3」（連桁でつながっていないときはかぎ括弧も）
        foreach (var grp in Enumerable.Range(0, evs.Count).Where(i => evs[i].Tuplet != 0).GroupBy(i => evs[i].Tuplet))
        {
            var idx = grp.ToList();
            bool beamed = idx.All(inBeam.ContainsKey);
            bool below = beamed && idx.All(i => !inBeam[i].Up);
            double x1 = xs[idx[0]] - Sp * 0.6, x2 = xs[idx[^1]] + Sp * 0.6;
            double y = below ? idx.Max(i => botY[i]) + 4 : idx.Min(i => topY[i]) - 4;
            var t = Text("3", 11, new Typeface(new FontFamily("Times New Roman"), FontStyles.Italic, FontWeights.Bold, FontStretches.Normal));
            double cx = (x1 + x2) / 2;
            if (!beamed)
            {
                dc.DrawLine(StemPen, new Point(x1, y + 3), new Point(x1, y));
                dc.DrawLine(StemPen, new Point(x1, y), new Point(cx - t.Width / 2 - 2, y));
                dc.DrawLine(StemPen, new Point(cx + t.Width / 2 + 2, y), new Point(x2, y));
                dc.DrawLine(StemPen, new Point(x2, y), new Point(x2, y + 3));
            }
            dc.DrawText(t, new Point(cx - t.Width / 2, below ? y - 2 : y - t.Height / 2 - (beamed ? 3 : 0)));
        }
    }

    void DrawXHead(DrawingContext dc, double x, double y)
    {
        double r = Sp * 0.5;
        var pen = Theme.P("#1F2933", 1.6);
        dc.DrawLine(pen, new Point(x - r, y - r), new Point(x + r, y + r));
        dc.DrawLine(pen, new Point(x - r, y + r), new Point(x + r, y - r));
    }

    void DrawHead(DrawingContext dc, double x, double y, bool hollow, bool whole)
    {
        double rx = Sp * 0.62, ry = Sp * 0.46;
        var geo = new EllipseGeometry(new Point(x, y), rx, ry, new RotateTransform(whole ? 0 : -20, x, y));
        if (!hollow) { dc.DrawGeometry(Ink, null, geo); return; }
        var inner = new EllipseGeometry(new Point(x, y), whole ? rx * 0.5 : rx * 0.78, whole ? ry * 0.62 : ry * 0.42, new RotateTransform(whole ? 40 : -20, x, y));
        dc.DrawGeometry(Ink, null, new CombinedGeometry(GeometryCombineMode.Exclude, geo, inner));
    }

    void DrawFlags(DrawingContext dc, double sx, double y, bool up, int count)
    {
        for (int f = 0; f < count; f++)
        {
            double yy = y + (up ? f * Sp * 0.9 : -f * Sp * 0.9);
            double dir = up ? 1 : -1;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(sx, yy), true, true);
                c.BezierTo(new Point(sx + 2, yy + dir * Sp * 1.2), new Point(sx + Sp * 1.3, yy + dir * Sp * 1.6), new Point(sx + Sp * 0.9, yy + dir * Sp * 3.0), true, true);
                c.BezierTo(new Point(sx + Sp * 1.1, yy + dir * Sp * 1.9), new Point(sx + 1, yy + dir * Sp * 1.6), new Point(sx, yy + dir * Sp * 1.2), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(Ink, null, g);
        }
    }

    void DrawRest(DrawingContext dc, ScoreEvent e, double x, double top)
    {
        int type = e.FullBar ? 16 : e.Type;
        if (type == 16) { dc.DrawRectangle(Ink, null, new Rect(x - Sp * 0.7, top + Sp, Sp * 1.4, Sp * 0.5)); }
        else if (type == 8) { dc.DrawRectangle(Ink, null, new Rect(x - Sp * 0.7, top + 2 * Sp - Sp * 0.5, Sp * 1.4, Sp * 0.5)); }
        else if (type == 4) FitGlyph(dc, "\U0001D13D", x, top + 0.5 * Sp, top + 3.5 * Sp, true);
        else if (type == 2) FitGlyph(dc, "\U0001D13E", x, top + 1.1 * Sp, top + 3.0 * Sp, true);
        else FitGlyph(dc, "\U0001D13F", x, top + 1.1 * Sp, top + 4.0 * Sp, true);
        if (e.Dot && !e.FullBar) dc.DrawEllipse(Ink, null, new Point(x + Sp * 1.1, top + 1.5 * Sp), 1.8, 1.8);
    }

    void DrawTie(DrawingContext dc, double x, double y, bool up, double x2)
    {
        double x1 = x + Sp * 0.7, xe = x2 - Sp * 0.7;
        double dir = up ? 1 : -1;     // 符幹が上なら、タイは下に
        double yy = y + dir * Sp * 0.6;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x1, yy), false, false);
            c.BezierTo(new Point(x1 + (xe - x1) * 0.25, yy + dir * Sp * 1.1), new Point(x1 + (xe - x1) * 0.75, yy + dir * Sp * 1.1), new Point(xe, yy), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, TiePen, g);
    }

    /// <summary>楽譜を画像（PNG）に書き出す。</summary>
    public static void ExportPng(Project p, string path, double width = 1100)
    {
        var lay = new ScoreLayout(Score.Build(p), width);
        Theme.Render(lay.Draw, lay.Width, lay.Height, path);
    }

    /// <summary>印刷：紙の大きさに合わせて段を並べ直し、ページに分ける。</summary>
    public static List<DrawingVisual> Pages(Score score, Size page, double margin)
    {
        var lay = new ScoreLayout(score, page.Width - margin * 2);
        var pages = new List<DrawingVisual>();
        double usable = page.Height - margin * 2;
        int li = 0;
        while (li < lay.Lines.Count || pages.Count == 0)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(margin, margin));
                double startY = li == 0 ? 0 : lay.Lines[li].Top - 40;
                double endY = startY + usable;
                int first = li;
                while (li < lay.Lines.Count && (li == first || lay.Lines[li].Top - 40 + lay.Lines[li].Height + 10 <= endY)) li++;
                double clipBottom = li < lay.Lines.Count ? lay.Lines[li].Top - 40 : lay.Height;
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, lay.Width, clipBottom - startY)));
                dc.PushTransform(new TranslateTransform(0, -startY));
                lay.Draw(dc);
                dc.Pop(); dc.Pop(); dc.Pop();
            }
            pages.Add(dv);
            if (lay.Lines.Count == 0) break;
        }
        return pages;
    }
}
