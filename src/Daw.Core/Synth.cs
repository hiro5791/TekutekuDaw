using System.IO;
namespace Tekuteku.Daw;

/// <summary>
/// 内蔵の音源。曲全体を1回で波形（ステレオ・44.1kHz）にする。
/// 画面の再生も、WAV の書き出しも、この同じ計算を使う。
/// </summary>
public static class Synth
{
    public const int SampleRate = 44100;

    /// <summary>内蔵の音色（シンセのプリセットとドラム）。sample と sf2 はトラックの Source で使う。</summary>
    public static readonly string[] Instruments = [.. Presets.Map.Keys, "drums"];

    /// <summary>画面の音色の一覧に出すもの（内蔵の音色のあとに、ファイルから読む2つ）</summary>
    public static readonly string[] AllKinds = [.. Instruments, "sample", "sf2"];

    public static string DisplayName(string inst) => Loc.T("inst." + inst);

    /// <summary>トラックの音色の表示名（SoundFont なら音色名、サンプラーならファイル名）。</summary>
    public static string TrackSoundName(Track t) => t.Instrument switch
    {
        "sf2" when t.Source?.Name is { Length: > 0 } n => n,
        "sample" when t.Source?.Zones is { Count: > 0 } z => Path.GetFileNameWithoutExtension(z[0].File) + (z.Count > 1 ? $" +{z.Count - 1}" : ""),
        _ => DisplayName(t.Instrument),
    };

    /// <summary>曲のフォルダからの相対パスを、実際の場所にする。</summary>
    public static string Resolve(string? baseDir, string file) =>
        Path.IsPathRooted(file) || baseDir == null ? file : Path.GetFullPath(Path.Combine(baseDir, file));

    /// <summary>最後のレンダリングで鳴らせなかったトラック（ファイルが無いなど）。</summary>
    public static List<string> Warnings { get; } = [];

    /// <summary>曲全体をレンダリングする。戻り値は L R L R … の並び。</summary>
    public static float[] Render(Project p)
    {
        var r = RenderFull(p);
        Warnings.Clear();
        Warnings.AddRange(r.Warnings);
        return r.Buffer;
    }

    /// <summary>メーターの1区切りのフレーム数（約12ミリ秒）</summary>
    public const int MeterBlock = 512;

    public sealed class RenderResult
    {
        public float[] Buffer = [];
        public List<string> Warnings = [];
        /// <summary>トラック・バスの id と "master" → 区切りごとの左右のピーク</summary>
        public Dictionary<string, (float[] L, float[] R)> Meters = [];
    }

    /// <summary>
    /// 曲全体を鳴らす。トラックごとに：音を鳴らす → エフェクト → 音量とパン → マスターへ（とセンドでバスへ）。
    /// バス：エフェクト → 音量とパン → マスターへ。マスター：エフェクト → 音量 → 最後にやわらかく頭を抑える。
    /// </summary>
    public static RenderResult RenderFull(Project p)
    {
        var res = new RenderResult();
        var tm = new TempoMap(p);
        double tail = 2.5 + Math.Max(FxTypes.Tail(p.Tracks.SelectMany(t => t.Effects).Concat(p.Buses.SelectMany(b => b.Effects)).Concat(p.Master.Effects), p.Bpm), 0);
        int frames = (int)((tm.Seconds(p.NotesEnd) + Math.Min(tail, 20)) * SampleRate);
        var master = new float[frames * 2];
        var buses = p.Buses.ToDictionary(b => b.Id, _ => (float[]?)null);
        bool anySolo = p.Tracks.Any(t => t.Solo);
        foreach (var t in p.Tracks)
        {
            if (t.Mute || (anySolo && !t.Solo)) continue;
            var buf = new float[frames * 2];
            try
            {
                var voice = VoiceFor(t, p.BaseDir);
                foreach (var n in t.Placed())
                {
                    double s0 = tm.Seconds(n.Start);
                    voice(n.Pitch, tm.Seconds(n.End) - s0, n.Velocity, buf, (int)(s0 * SampleRate), 1f, 1f);
                }
            }
            catch (DawException e) { res.Warnings.Add($"{t.Name}: {e.Message}"); continue; }
            ApplyChain(t.Effects, buf, frames, p.Bpm, res.Warnings, t.Name);
            Fader(buf, frames, t.Volume, t.Pan);
            res.Meters[t.Id] = Meter(buf, frames);
            Add(master, buf, 1);
            foreach (var (busId, amount) in t.Sends)
            {
                if (amount <= 0 || !buses.ContainsKey(busId)) continue;
                Add(buses[busId] ??= new float[frames * 2], buf, (float)amount);
            }
        }
        foreach (var b in p.Buses)
        {
            var buf = buses[b.Id];
            if (buf == null || b.Mute) continue;
            ApplyChain(b.Effects, buf, frames, p.Bpm, res.Warnings, b.Name);
            Fader(buf, frames, b.Volume, b.Pan);
            res.Meters[b.Id] = Meter(buf, frames);
            Add(master, buf, 1);
        }
        ApplyChain(p.Master.Effects, master, frames, p.Bpm, res.Warnings, Loc.T("mix.master"));
        float mv = (float)p.Master.Volume;
        for (int i = 0; i < master.Length; i++) master[i] = (float)Math.Tanh(master[i] * mv);
        res.Meters["master"] = Meter(master, frames);
        res.Buffer = master;
        return res;
    }

    static void ApplyChain(List<Effect> chain, float[] buf, int frames, double bpm, List<string> warn, string owner)
    {
        foreach (var e in chain)
        {
            if (e.Bypass) continue;
            try { FxTypes.Create(e, bpm).Process(buf, frames); }
            catch (DawException ex) { warn.Add($"{owner}: {ex.Message}"); }
        }
    }

    /// <summary>音量とパン（定パワー。中央で左右とも音量そのまま）。</summary>
    static void Fader(float[] buf, int frames, double volume, double pan)
    {
        double ang = (Math.Clamp(pan, -1, 1) + 1) * Math.PI / 4;
        float gl = (float)(Math.Cos(ang) * Math.Sqrt(2) * volume), gr = (float)(Math.Sin(ang) * Math.Sqrt(2) * volume);
        for (int i = 0; i < frames; i++) { buf[2 * i] *= gl; buf[2 * i + 1] *= gr; }
    }

    static void Add(float[] dst, float[] src, float amount)
    {
        for (int i = 0; i < dst.Length; i++) dst[i] += src[i] * amount;
    }

    static (float[] L, float[] R) Meter(float[] buf, int frames)
    {
        int n = (frames + MeterBlock - 1) / MeterBlock;
        var l = new float[n]; var r = new float[n];
        for (int i = 0; i < frames; i++)
        {
            int b = i / MeterBlock;
            float a = Math.Abs(buf[2 * i]), c = Math.Abs(buf[2 * i + 1]);
            if (a > l[b]) l[b] = a;
            if (c > r[b]) r[b] = c;
        }
        return (l, r);
    }

    public delegate void Voice(int pitch, double dur, int vel, float[] buf, int start, float gl, float gr);

    /// <summary>トラックの音を鳴らす関数を選ぶ。</summary>
    public static Voice VoiceFor(Track t, string? baseDir)
    {
        switch (t.Instrument)
        {
            case "drums":
                return (pitch, _, vel, buf, start, gl, gr) => RenderDrum(pitch, Math.Pow(vel / 127.0, 1.5) * 0.4 * 2.2, buf, start, gl, gr);
            case "sample":
            {
                var src = t.Source ?? throw new DawException(Loc.T("err.noSource"));
                return (pitch, dur, vel, buf, start, gl, gr) => SamplerVoice.Render(src, baseDir ?? "", pitch, dur, vel, buf, start, gl, gr);
            }
            case "sf2":
            {
                var src = t.Source ?? throw new DawException(Loc.T("err.noSource"));
                var sf = SoundFont.Load(Resolve(baseDir, src.File ?? ""));
                var pr = sf.Find(src.Bank, src.Preset) ?? throw new DawException(Loc.T("err.sf2Preset", src.Bank, src.Preset));
                return (pitch, dur, vel, buf, start, gl, gr) => Sf2Voice.Render(sf, pr, pitch, dur, vel, buf, start, gl, gr);
            }
            default:
            {
                var sp = (Presets.Map.TryGetValue(t.Instrument, out var pre) ? pre : Presets.Map["lead"]).With(t.Sound);
                return (pitch, dur, vel, buf, start, gl, gr) => SynthVoice.Render(sp, pitch, dur, vel, buf, start, gl, gr);
            }
        }
    }

    /// <summary>音を1つだけ鳴らす（画面で音を置いたときの試聴用）。</summary>
    public static float[] RenderNote(Track t, string? baseDir, int pitch, double seconds, int velocity = 100)
    {
        var buf = new float[(int)((seconds + 1.2) * SampleRate) * 2];
        try { VoiceFor(t, baseDir)(pitch, seconds, velocity, buf, 0, 0.8f, 0.8f); }
        catch (DawException) { }
        return buf;
    }

    /// <summary>ドラム。音の高さは一般的な MIDI の割り当て（36 キック、38 スネア、42 ハイハット…）。</summary>
    static void RenderDrum(int pitch, double amp, float[] buf, int start, float gl, float gr)
    {
        var rnd = new Random(pitch * 7919 + start);
        double len, lp = 0, ph = 0;
        switch (pitch)
        {
            case 35 or 36: len = 0.45; break;
            case 38 or 40: len = 0.3; break;
            case 39: len = 0.35; break;
            case 37: len = 0.08; break;
            case 42 or 44: len = 0.08; break;
            case 46: len = 0.45; break;
            case 49 or 51 or 57: len = 1.4; break;
            default: len = 0.4; break;
        }
        int n = (int)(len * SampleRate);
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)SampleRate;
            double noise = rnd.NextDouble() * 2 - 1;
            double y;
            switch (pitch)
            {
                case 35 or 36:
                    ph += (45 + 110 * Math.Exp(-t * 28)) / SampleRate;
                    y = Math.Sin(2 * Math.PI * ph) * Math.Exp(-t * 9) + noise * 0.15 * Math.Exp(-t * 200);
                    break;
                case 38 or 40:
                    ph += 190.0 / SampleRate;
                    lp += 0.25 * (noise - lp);
                    y = (noise - lp) * 0.8 * Math.Exp(-t * 18) + Math.Sin(2 * Math.PI * ph) * 0.5 * Math.Exp(-t * 25);
                    break;
                case 39:   // クラップ：短いノイズを3回重ねる
                {
                    double env = t < 0.01 ? Math.Exp(-t * 300) : t < 0.02 ? Math.Exp(-(t - 0.01) * 300) : Math.Exp(-(t - 0.02) * 18);
                    lp += 0.35 * (noise - lp);
                    y = (noise - lp) * env;
                    break;
                }
                case 37:   // リムショット：高い短い音
                    ph += 1700.0 / SampleRate;
                    y = Math.Sin(2 * Math.PI * ph) * 0.6 * Math.Exp(-t * 60) + noise * 0.3 * Math.Exp(-t * 120);
                    break;
                case 42 or 44:
                    lp += 0.5 * (noise - lp);
                    y = (noise - lp) * 0.6 * Math.Exp(-t * 70);
                    break;
                case 46:
                    lp += 0.5 * (noise - lp);
                    y = (noise - lp) * 0.6 * Math.Exp(-t * 9);
                    break;
                case 49 or 51 or 57:
                    lp += 0.4 * (noise - lp);
                    y = (noise - lp) * 0.5 * Math.Exp(-t * 3);
                    break;
                default:   // タム類：音の高さに合わせた、下がっていくサイン波
                    double f0 = 440 * Math.Pow(2, (pitch - 69 - 5) / 12.0);
                    ph += f0 * (1 + 0.5 * Math.Exp(-t * 20)) / SampleRate;
                    y = Math.Sin(2 * Math.PI * ph) * Math.Exp(-t * 10);
                    break;
            }
            int idx = (start + i) * 2;
            if (idx + 1 >= buf.Length) break;
            buf[idx] += (float)(y * amp * gl);
            buf[idx + 1] += (float)(y * amp * gr);
        }
    }
}
