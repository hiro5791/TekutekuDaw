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

    /// <summary>
    /// 曲全体をレンダリングする。戻り値は L R L R … の並び。
    /// trim なら、最後の音の後ろの無音を切る（残響のために余分に取った長さが、鳴っていなければ無音のまま残るため。
    /// 2026-12-19 ゆか「音が半分くらいまでしか入ってなくて、残り無音なのは何でですか？」）。
    /// </summary>
    public static float[] Render(Project p, bool trim = true)
    {
        var r = RenderFull(p);
        Warnings.Clear();
        Warnings.AddRange(r.Warnings);
        return trim ? TrimSilence(r.Buffer, (int)(new TempoMap(p).Seconds(p.NotesEnd) * SampleRate)) : r.Buffer;
    }

    /// <summary>
    /// from〜to（拍）の範囲だけを書き出す音（2026-12-19 ゆか「A の4つを足して」：範囲を決めて書き出す）。
    /// 範囲の前から鳴っている音や響きはそのまま入り、範囲の終わりでぴったり切る。
    /// </summary>
    public static float[] RenderRange(Project p, double from, double to)
    {
        if (to <= from) throw new DawException(Loc.T("err.range"));
        var all = Render(p, trim: false);
        var tm = new TempoMap(p);
        int a = (int)(tm.Seconds(from) * SampleRate) * 2, e = (int)(tm.Seconds(to) * SampleRate) * 2;
        var r = new float[e - a];
        if (a < all.Length) Array.Copy(all, a, r, 0, Math.Min(r.Length, all.Length - a));
        return r;
    }

    /// <summary>後ろの無音（-80 dB より小さい音）を切る。最後に聞こえる音の 0.2 秒後まで残し、minFrames より短くはしない。</summary>
    public static float[] TrimSilence(float[] buf, int minFrames)
    {
        const float quiet = 1e-4f;
        int last = buf.Length - 1;
        while (last >= 0 && Math.Abs(buf[last]) < quiet) last--;
        int frames = Math.Max(minFrames, last / 2 + 1 + (int)(0.2 * SampleRate));
        if (frames * 2 >= buf.Length) return buf;
        return buf[..(frames * 2)];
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
        var ctx = new MixContext(p, tm);
        bool anySolo = p.Tracks.Any(t => t.Solo);
        foreach (var t in p.Tracks)
        {
            if (t.Mute || (anySolo && !t.Solo)) continue;
            var buf = new float[frames * 2];
            try
            {
                if (!t.IsAudio)
                {
                    var voice = VoiceFor(t, p.BaseDir);
                    foreach (var n in t.Sounding())
                    {
                        double s0 = tm.Seconds(n.Start);
                        voice(n.Pitch, tm.Seconds(n.Start + n.Length) - s0, n.Velocity, buf, (int)(s0 * SampleRate), 1f, 1f);
                    }
                }
                foreach (var c in t.Clips.Where(c => c.IsAudio))
                {
                    try { RenderAudio(c, p.BaseDir, tm, buf); }
                    catch (DawException e) { res.Warnings.Add($"{t.Name}: {e.Message}"); }
                }
            }
            catch (DawException e) { res.Warnings.Add($"{t.Name}: {e.Message}"); continue; }
            ApplyChain(ctx, t.Id, t.Effects, buf, frames, res.Warnings, t.Name);
            Fader(buf, frames, t.Volume, t.Pan, ctx.Curve(t.Id, "volume"), ctx.Curve(t.Id, "pan"));
            res.Meters[t.Id] = Meter(buf, frames);
            Add(master, buf, 1, null);
            foreach (var b in p.Buses)
            {
                var curve = ctx.Curve(t.Id, "send:" + b.Id);
                double amount = t.Sends.GetValueOrDefault(b.Id);
                if (amount <= 0 && curve == null) continue;
                Add(buses[b.Id] ??= new float[frames * 2], buf, (float)amount, curve);
            }
        }
        foreach (var b in p.Buses)
        {
            var buf = buses[b.Id];
            if (buf == null || b.Mute) continue;
            ApplyChain(ctx, b.Id, b.Effects, buf, frames, res.Warnings, b.Name);
            Fader(buf, frames, b.Volume, b.Pan, ctx.Curve(b.Id, "volume"), ctx.Curve(b.Id, "pan"));
            res.Meters[b.Id] = Meter(buf, frames);
            Add(master, buf, 1, null);
        }
        ApplyChain(ctx, "master", p.Master.Effects, master, frames, res.Warnings, Loc.T("mix.master"));
        Fader(master, frames, p.Master.Volume, 0, ctx.Curve("master", "volume"), null);
        for (int i = 0; i < master.Length; i++) master[i] = (float)Math.Tanh(master[i]);
        res.Meters["master"] = Meter(master, frames);
        res.Buffer = master;
        return res;
    }

    /// <summary>オートメーションを引くための、曲ごとの下ごしらえ。</summary>
    sealed class MixContext(Project p, TempoMap tm)
    {
        public readonly double MaxBeatSec = 60 / p.Tempos.Select(t => t.Bpm).Append(p.Bpm).Min();

        public double Beat(int frame) => tm.Beat(frame / (double)SampleRate);

        public double BeatSec(int frame)
        {
            double b = Beat(frame);
            return (tm.Seconds(b + 0.01) - tm.Seconds(b)) / 0.01;
        }

        /// <summary>そのフレームでの値。オートメーションが無ければ null。</summary>
        public Func<int, double>? Curve(string owner, string param)
        {
            var a = p.Automations.FirstOrDefault(x => x.Owner == owner && x.Param == param && x.Points.Count > 0);
            if (a == null) return null;
            return frame => a.At(Beat(frame));
        }
    }

    static void ApplyChain(MixContext ctx, string ownerId, List<Effect> chain, float[] buf, int frames, List<string> warn, string owner)
    {
        foreach (var e in chain)
        {
            if (e.Bypass) continue;
            var curves = new Dictionary<string, Func<int, double>?>();
            double Par(string name, int frame)
            {
                if (name == "beatSec") return ctx.BeatSec(frame);
                if (!curves.TryGetValue(name, out var c)) curves[name] = c = ctx.Curve(ownerId, e.Id + "." + name);
                return c != null ? c(frame) : e.Get(name);
            }
            try { FxTypes.Create(e, Par, ctx.MaxBeatSec).Process(buf, frames); }
            catch (DawException ex) { warn.Add($"{owner}: {ex.Message}"); }
        }
    }

    const int AutoBlock = 256;

    /// <summary>音量とパン（定パワー。中央で左右とも音量そのまま）。オートメーションがあれば 256 フレームごとの値を直線でつなぐ。</summary>
    static void Fader(float[] buf, int frames, double volume, double pan, Func<int, double>? volC, Func<int, double>? panC)
    {
        static (double L, double R) Gains(double v, double pn)
        {
            double ang = (Math.Clamp(pn, -1, 1) + 1) * Math.PI / 4;
            return (Math.Cos(ang) * Math.Sqrt(2) * v, Math.Sin(ang) * Math.Sqrt(2) * v);
        }
        if (volC == null && panC == null)
        {
            var (gl, gr) = Gains(volume, pan);
            for (int i = 0; i < frames; i++) { buf[2 * i] *= (float)gl; buf[2 * i + 1] *= (float)gr; }
            return;
        }
        (double, double) At(int f) => Gains(volC?.Invoke(f) ?? volume, panC?.Invoke(f) ?? pan);
        var (al, ar) = At(0);
        for (int s = 0; s < frames; s += AutoBlock)
        {
            int e = Math.Min(frames, s + AutoBlock);
            var (bl, br) = At(e);
            for (int i = s; i < e; i++)
            {
                double t = (i - s) / (double)AutoBlock;
                buf[2 * i] *= (float)(al + (bl - al) * t);
                buf[2 * i + 1] *= (float)(ar + (br - ar) * t);
            }
            (al, ar) = (bl, br);
        }
    }

    static void Add(float[] dst, float[] src, float amount, Func<int, double>? curve)
    {
        if (curve == null)
        {
            for (int i = 0; i < dst.Length; i++) dst[i] += src[i] * amount;
            return;
        }
        int frames = dst.Length / 2;
        double a = curve(0);
        for (int s = 0; s < frames; s += AutoBlock)
        {
            int e = Math.Min(frames, s + AutoBlock);
            double b = curve(e);
            for (int i = s; i < e; i++)
            {
                float g = (float)(a + (b - a) * (i - s) / AutoBlock);
                dst[2 * i] += src[2 * i] * g; dst[2 * i + 1] += src[2 * i + 1] * g;
            }
            a = b;
        }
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
    /// <summary>音声のクリップを鳴らす。テンポに合わせて伸び縮みはさせず、録った速さのまま鳴らす。</summary>
    public static void RenderAudio(Clip c, string? baseDir, TempoMap tm, float[] buf)
    {
        var au = AudioCache.Load(Resolve(baseDir, c.Audio!));
        double s0 = tm.Seconds(c.Start), dur = tm.Seconds(c.End) - s0;
        int start = (int)(s0 * SampleRate), n = (int)(dur * SampleRate);
        double ratio = au.Rate / (double)SampleRate, pos = c.Offset * au.Rate;
        double g = Db.ToGain(c.Gain);
        int len = au.L.Length;
        for (int i = 0; i < n; i++, pos += ratio)
        {
            if (pos < 0) continue;
            if (pos >= len - 1) break;
            int idx = (start + i) * 2;
            if (idx + 1 >= buf.Length) break;
            int p0 = (int)pos;
            double fr = pos - p0, t = i / (double)SampleRate;
            double env = Math.Min(1, Math.Min(t, dur - t) / 0.003);   // 切れ目のプチッという音を消す
            if (c.FadeIn > 0) env *= Math.Min(1, t / c.FadeIn);
            if (c.FadeOut > 0) env *= Math.Min(1, (dur - t) / c.FadeOut);
            env *= g;
            buf[idx] += (float)((au.L[p0] + (au.L[p0 + 1] - au.L[p0]) * fr) * env);
            buf[idx + 1] += (float)((au.R[p0] + (au.R[p0 + 1] - au.R[p0]) * fr) * env);
        }
    }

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
