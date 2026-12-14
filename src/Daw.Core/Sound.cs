using System.Text.Json.Serialization;

namespace Tekuteku.Daw;

/// <summary>
/// 内蔵シンセの音色の設定。プリセット（lead・piano…）に、トラックごとの調整（Track.Sound）を重ねて使う。
/// null の項目はプリセットの値のまま。
/// </summary>
public class SoundParams
{
    /// <summary>1つ目の波形：saw square triangle sine noise fm</summary>
    public string? Wave { get; set; }
    /// <summary>2つ目の波形（Mix2 が 0 なら鳴らない）</summary>
    public string? Wave2 { get; set; }
    public double? Mix2 { get; set; }
    /// <summary>2つ目の波形の高さのずれ（半音）</summary>
    public double? Semi2 { get; set; }
    /// <summary>2つの波形を互いにずらす量（セント）。厚みが出る</summary>
    public double? Detune { get; set; }
    public double? Noise { get; set; }
    public double? Attack { get; set; }
    public double? Decay { get; set; }
    public double? Sustain { get; set; }
    public double? Release { get; set; }
    /// <summary>フィルターの明るさ（C4 のときの Hz）</summary>
    public double? Cutoff { get; set; }
    /// <summary>音の高さに合わせてフィルターも動かす割合（0〜1）</summary>
    public double? Keytrack { get; set; }
    public double? Resonance { get; set; }
    /// <summary>鳴り始めにフィルターを開く量（オクターブ）</summary>
    public double? FilterEnv { get; set; }
    public double? FilterDecay { get; set; }
    /// <summary>ビブラートの深さ（セント）</summary>
    public double? Vibrato { get; set; }
    public double? VibratoRate { get; set; }
    /// <summary>FM の強さ（Wave が fm のとき）</summary>
    public double? Fm { get; set; }
    public double? FmRatio { get; set; }
    public double? FmDecay { get; set; }
    public double? Gain { get; set; }

    public SoundParams Clone() => (SoundParams)MemberwiseClone();

    /// <summary>other の null でない項目で上書きしたものを返す。</summary>
    public SoundParams With(SoundParams? other)
    {
        var r = Clone();
        if (other == null) return r;
        foreach (var p in Params.All)
            if (p.Get(other) is { } v) p.Set(r, v);
        if (other.Wave != null) r.Wave = other.Wave;
        if (other.Wave2 != null) r.Wave2 = other.Wave2;
        return r;
    }

    [JsonIgnore] public bool IsEmpty => Wave == null && Wave2 == null && Params.All.All(p => p.Get(this) == null);
}

/// <summary>調整できる数値の一覧（名前・範囲）。コマンド・画面・確認で共通に使う。</summary>
public record ParamInfo(string Name, double Min, double Max, Func<SoundParams, double?> Get, Action<SoundParams, double?> Set, bool Log = false);

public static class Params
{
    public static readonly string[] Waves = ["saw", "square", "triangle", "sine", "noise", "fm"];

    public static readonly ParamInfo[] All =
    [
        new("mix2", 0, 2, s => s.Mix2, (s, v) => s.Mix2 = v),
        new("semi2", -24, 24, s => s.Semi2, (s, v) => s.Semi2 = v),
        new("detune", 0, 100, s => s.Detune, (s, v) => s.Detune = v),
        new("noise", 0, 1, s => s.Noise, (s, v) => s.Noise = v),
        new("attack", 0.001, 4, s => s.Attack, (s, v) => s.Attack = v, true),
        new("decay", 0.01, 8, s => s.Decay, (s, v) => s.Decay = v, true),
        new("sustain", 0, 1, s => s.Sustain, (s, v) => s.Sustain = v),
        new("release", 0.01, 6, s => s.Release, (s, v) => s.Release = v, true),
        new("cutoff", 40, 20000, s => s.Cutoff, (s, v) => s.Cutoff = v, true),
        new("keytrack", 0, 1, s => s.Keytrack, (s, v) => s.Keytrack = v),
        new("resonance", 0, 0.95, s => s.Resonance, (s, v) => s.Resonance = v),
        new("filterEnv", 0, 6, s => s.FilterEnv, (s, v) => s.FilterEnv = v),
        new("filterDecay", 0.01, 4, s => s.FilterDecay, (s, v) => s.FilterDecay = v, true),
        new("vibrato", 0, 100, s => s.Vibrato, (s, v) => s.Vibrato = v),
        new("vibratoRate", 0.5, 12, s => s.VibratoRate, (s, v) => s.VibratoRate = v),
        new("fm", 0, 10, s => s.Fm, (s, v) => s.Fm = v),
        new("fmRatio", 0.25, 12, s => s.FmRatio, (s, v) => s.FmRatio = v),
        new("fmDecay", 0.01, 8, s => s.FmDecay, (s, v) => s.FmDecay = v, true),
        new("gain", 0, 2, s => s.Gain, (s, v) => s.Gain = v),
    ];

    public static ParamInfo? Find(string name) => All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>内蔵シンセのプリセット。</summary>
public static class Presets
{
    static SoundParams P(string wave, double a, double d, double s, double r, double cutoff = 20000, double keytrack = 1,
        string wave2 = "sine", double mix2 = 0, double semi2 = 0, double detune = 0, double fenv = 0, double fdecay = 0.3,
        double res = 0, double vib = 0, double vibRate = 5.5, double fm = 0, double fmRatio = 1, double fmDecay = 1, double gain = 1, double noise = 0) => new()
    {
        Wave = wave, Wave2 = wave2, Mix2 = mix2, Semi2 = semi2, Detune = detune, Noise = noise,
        Attack = a, Decay = d, Sustain = s, Release = r, Cutoff = cutoff, Keytrack = keytrack, Resonance = res,
        FilterEnv = fenv, FilterDecay = fdecay, Vibrato = vib, VibratoRate = vibRate, Fm = fm, FmRatio = fmRatio, FmDecay = fmDecay, Gain = gain,
    };

    public static readonly Dictionary<string, SoundParams> Map = new()
    {
        ["lead"] = P("saw", 0.01, 0.08, 0.75, 0.12, cutoff: 1570, wave2: "square", mix2: 0.67, vib: 8, vibRate: 5.5),
        ["piano"] = P("saw", 0.003, 3.2, 0.12, 0.25, cutoff: 520, wave2: "sine", mix2: 0.85, fenv: 2.2, fdecay: 0.25),
        ["epiano"] = P("fm", 0.002, 1.6, 0, 0.3, wave2: "sine", mix2: 0.5, fm: 1.6, fmRatio: 1, fmDecay: 0.5),
        ["organ"] = P("sine", 0.005, 0.05, 1, 0.06, wave2: "sine", mix2: 0.6, semi2: 12, noise: 0, vib: 10, vibRate: 6.5, gain: 0.8),
        ["strings"] = P("saw", 0.15, 0.3, 0.9, 0.45, cutoff: 650, wave2: "saw", mix2: 1, detune: 14, vib: 12, vibRate: 5.5, gain: 0.8),
        ["pad"] = P("saw", 0.25, 0.3, 0.8, 0.5, cutoff: 785, wave2: "saw", mix2: 1, detune: 14),
        ["brass"] = P("saw", 0.04, 0.25, 0.8, 0.15, cutoff: 330, wave2: "saw", mix2: 0.8, detune: 6, fenv: 2.5, fdecay: 0.3, vib: 6),
        ["pluck"] = P("saw", 0.001, 0.6, 0, 0.12, cutoff: 400, wave2: "square", mix2: 0.4, fenv: 3, fdecay: 0.15),
        ["bell"] = P("fm", 0.001, 2.5, 0, 0.6, fm: 2.4, fmRatio: 3.5, fmDecay: 1.2, gain: 0.9),
        ["bass"] = P("saw", 0.005, 0.15, 0.7, 0.08, cutoff: 785, wave2: "sine", mix2: 1.14, fenv: 1.4, fdecay: 0.15),
        ["subbass"] = P("sine", 0.005, 0.1, 0.9, 0.08, wave2: "triangle", mix2: 0.3, gain: 1.2),
        ["sine"] = P("sine", 0.01, 0.05, 0.9, 0.1),
    };
}

/// <summary>内蔵シンセで音を1つ作る。</summary>
static class SynthVoice
{
    const int SR = Synth.SampleRate;

    static double PolyBlep(double t, double dt)
    {
        if (t < dt) { t /= dt; return t + t - t * t - 1; }
        if (t > 1 - dt) { t = (t - 1) / dt; return t * t + t + t + 1; }
        return 0;
    }

    static double Osc(string wave, double ph, double dt, Random rnd) => wave switch
    {
        "saw" => 2 * ph - 1 - PolyBlep(ph, dt),
        "square" => Square(ph, dt),
        "triangle" => 1 - 4 * Math.Abs(ph - 0.5),
        "noise" => rnd.NextDouble() * 2 - 1,
        _ => Math.Sin(2 * Math.PI * ph),
    };

    static double Square(double ph, double dt)
    {
        double v = ph < 0.5 ? 1 : -1;
        v += PolyBlep(ph, dt);
        double ph2 = ph + 0.5; if (ph2 >= 1) ph2 -= 1;
        return v - PolyBlep(ph2, dt);
    }

    public static void Render(SoundParams s, int pitch, double dur, int vel, float[] buf, int start, float gl, float gr)
    {
        double amp = Math.Pow(vel / 127.0, 1.5) * 0.4 * (s.Gain ?? 1);
        double f = 440 * Math.Pow(2, (pitch - 69) / 12.0);
        double a = Math.Max(0.0005, s.Attack ?? 0.01), d = Math.Max(0.005, s.Decay ?? 0.1), sus = Math.Clamp(s.Sustain ?? 1, 0, 1), r = Math.Max(0.005, s.Release ?? 0.1);
        // 減衰する音（サステイン 0）は、高い音ほど早く消える
        if (sus == 0) d *= Math.Pow(2, -(pitch - 60) / 24.0);
        string w1 = s.Wave ?? "saw", w2 = s.Wave2 ?? "sine";
        double mix2 = s.Mix2 ?? 0, det = s.Detune ?? 0, noise = s.Noise ?? 0;
        double r1 = Math.Pow(2, -det / 2400), r2 = Math.Pow(2, ((s.Semi2 ?? 0) * 100 + det / 2) / 1200);
        double cutoff = (s.Cutoff ?? 20000) * Math.Pow(2, (s.Keytrack ?? 1) * (pitch - 60) / 12.0);
        double fenv = s.FilterEnv ?? 0, fdec = Math.Max(0.005, s.FilterDecay ?? 0.3);
        bool filter = cutoff < 18000 || fenv > 0;
        double k = 2 - 1.9 * Math.Clamp(s.Resonance ?? 0, 0, 0.95);
        double vib = s.Vibrato ?? 0, vibRate = s.VibratoRate ?? 5.5;
        double fm = s.Fm ?? 0, fmRatio = s.FmRatio ?? 1, fmDec = Math.Max(0.005, s.FmDecay ?? 1);
        var rnd = new Random(pitch * 7919 + start);

        double Env(double t)
        {
            if (t < a) return t / a;
            return sus + (1 - sus) * Math.Exp(-(t - a) * 3 / d);
        }

        double relLevel = Env(dur);
        int n = (int)((dur + r) * SR);
        double ph1 = 0, ph2 = rnd.NextDouble(), phm = 0;
        double ic1 = 0, ic2 = 0, g = 0, nyq = SR * 0.45;

        for (int i = 0; i < n; i++)
        {
            double t = i / (double)SR;
            double env = t < dur ? Env(t) : relLevel * (1 - (t - dur) / r);
            double bend = vib > 0 ? Math.Pow(2, vib * Math.Min(1, t / 0.6) * Math.Sin(2 * Math.PI * vibRate * t) / 1200) : 1;
            double dt1 = f * r1 * bend / SR, dt2 = f * r2 * bend / SR;

            double x;
            if (w1 == "fm")
            {
                double idx = fm * Math.Exp(-t / fmDec);
                x = Math.Sin(2 * Math.PI * ph1 + idx * Math.Sin(2 * Math.PI * phm));
                phm += f * fmRatio * bend / SR; if (phm >= 1) phm -= Math.Floor(phm);
            }
            else x = Osc(w1, ph1, dt1, rnd);
            if (mix2 > 0) x += mix2 * Osc(w2 == "fm" ? "sine" : w2, ph2, dt2, rnd);
            if (noise > 0) x += noise * (rnd.NextDouble() * 2 - 1);
            ph1 += dt1; if (ph1 >= 1) ph1 -= 1;
            ph2 += dt2; if (ph2 >= 1) ph2 -= 1;

            double y = x;
            if (filter)
            {
                if ((i & 15) == 0)
                {
                    double fc = Math.Min(nyq, cutoff * Math.Pow(2, fenv * Math.Exp(-t / fdec)));
                    g = Math.Tan(Math.PI * Math.Max(20, fc) / SR);
                }
                // 状態変数フィルター（ローパス）
                double v1 = (ic1 + g * (x - ic2)) / (1 + g * (g + k));
                double v2 = ic2 + g * v1;
                ic1 = 2 * v1 - ic1;
                ic2 = 2 * v2 - ic2;
                y = v2;
            }
            y *= env * amp;

            int idxb = (start + i) * 2;
            if (idxb + 1 >= buf.Length) break;
            buf[idxb] += (float)(y * gl);
            buf[idxb + 1] += (float)(y * gr);
        }
    }
}
