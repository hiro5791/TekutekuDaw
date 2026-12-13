using System.Text.Json.Serialization;

namespace Tekuteku.Daw;

// ---- 保存するデータ ----

/// <summary>トラック・バス・マスターに差すエフェクト1つ。値は既定と違うものだけ持つ。</summary>
public class Effect
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Bypass { get; set; }
    public Dictionary<string, double> Params { get; set; } = [];

    public double Get(string name) => Params.TryGetValue(name, out var v) ? v : FxTypes.Find(Type)?.Param(name)?.Default ?? 0;
}

/// <summary>センド先のバス（リバーブやディレイを複数のトラックで共有する）。</summary>
public class Bus
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double Volume { get; set; } = 0.8;
    public double Pan { get; set; }
    public bool Mute { get; set; }
    public List<Effect> Effects { get; set; } = [];
}

public class MasterBus
{
    public double Volume { get; set; } = 1.0;
    public List<Effect> Effects { get; set; } = [];
}

// ---- エフェクトの種類 ----

public record FxParam(string Name, double Min, double Max, double Default, bool Log = false, string Unit = "", string[]? Choices = null)
{
    public double Clamp(double v) => Math.Clamp(v, Min, Max);
}

public record FxType(string Name, FxParam[] Params)
{
    public FxParam? Param(string name) => Params.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

public static class FxTypes
{
    public static readonly FxType[] All =
    [
        new("eq", [
            new("lowCut", 10, 1000, 10, true, "Hz"),
            new("lowFreq", 20, 500, 100, true, "Hz"), new("low", -18, 18, 0, false, "dB"),
            new("midFreq", 200, 8000, 1000, true, "Hz"), new("mid", -18, 18, 0, false, "dB"), new("midQ", 0.3, 6, 1, true),
            new("highFreq", 1500, 16000, 6000, true, "Hz"), new("high", -18, 18, 0, false, "dB"),
        ]),
        new("comp", [
            new("threshold", -60, 0, -18, false, "dB"), new("ratio", 1, 20, 4, true),
            new("attack", 0.1, 100, 10, true, "ms"), new("release", 10, 1000, 120, true, "ms"),
            new("makeup", 0, 24, 0, false, "dB"),
        ]),
        new("reverb", [
            new("size", 0, 1, 0.7), new("damp", 0, 1, 0.4), new("predelay", 0, 200, 10, false, "ms"),
            new("width", 0, 1, 1), new("mix", 0, 1, 0.3),
        ]),
        new("delay", [
            new("time", 0.0625, 4, 0.75, true, "beat"), new("feedback", 0, 0.95, 0.35),
            new("tone", 500, 16000, 6000, true, "Hz"), new("pingpong", 0, 1, 0, Choices: ["off", "on"]), new("mix", 0, 1, 0.25),
        ]),
        new("chorus", [new("rate", 0.05, 5, 0.8, true, "Hz"), new("depth", 0.5, 15, 4, true, "ms"), new("mix", 0, 1, 0.5)]),
        new("drive", [new("amount", 0, 36, 6, false, "dB"), new("tone", 500, 16000, 8000, true, "Hz"), new("output", -24, 6, -3, false, "dB"), new("mix", 0, 1, 1)]),
        new("filter", [new("mode", 0, 2, 0, Choices: ["lowpass", "highpass", "bandpass"]), new("cutoff", 20, 20000, 1000, true, "Hz"), new("resonance", 0.5, 10, 0.7, true)]),
        new("limiter", [new("gain", 0, 24, 0, false, "dB"), new("ceiling", -12, 0, -1, false, "dB"), new("release", 10, 1000, 100, true, "ms")]),
    ];

    public static FxType? Find(string name) => All.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>"lowpass" のような選択肢の名前も数値にする。</summary>
    public static double ParseValue(FxParam p, string s)
    {
        if (p.Choices != null)
        {
            int i = Array.FindIndex(p.Choices, c => c.Equals(s, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return i;
        }
        if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return v;
        throw new DawException(Loc.T("err.number", s));
    }

    public static string Format(FxParam p, double v) =>
        p.Choices != null ? p.Choices[Math.Clamp((int)Math.Round(v), 0, p.Choices.Length - 1)]
        : Loc.N(Math.Round(v, Math.Abs(v) >= 100 ? 0 : Math.Abs(v) >= 10 ? 1 : 2)) + (p.Unit is "" or "beat" ? "" : " " + p.Unit);

    /// <summary>リバーブやディレイの残り（曲の終わりのあとに鳴る長さ、秒）。</summary>
    public static double Tail(IEnumerable<Effect> fx, double bpm) => fx.Where(e => !e.Bypass).Select(e => e.Type switch
    {
        "reverb" => 1.5 + 4 * e.Get("size"),
        "delay" => e.Get("time") * 60 / bpm * Math.Log(0.001) / Math.Log(Math.Max(0.01, e.Get("feedback"))),
        _ => 0,
    }).DefaultIfEmpty(0).Max();

    public static IFx Create(Effect e, double bpm) => e.Type switch
    {
        "eq" => new EqFx(e),
        "comp" => new CompFx(e),
        "reverb" => new ReverbFx(e),
        "delay" => new DelayFx(e, bpm),
        "chorus" => new ChorusFx(e),
        "drive" => new DriveFx(e),
        "filter" => new FilterFx(e),
        "limiter" => new LimiterFx(e),
        _ => throw new DawException(Loc.T("err.fxType", e.Type, string.Join(" ", All.Select(t => t.Name)))),
    };
}

// ---- 音の処理（L R L R … の並びをその場で書き換える） ----

public interface IFx { void Process(float[] buf, int frames); }

static class Db
{
    public static double ToGain(double db) => Math.Pow(10, db / 20);
    public static double FromGain(double g) => 20 * Math.Log10(Math.Max(1e-9, g));
}

/// <summary>2次のフィルター（RBJ の式）。</summary>
struct Biquad
{
    double b0, b1, b2, a1, a2, z1L, z2L, z1R, z2R;
    const double SR = Synth.SampleRate;

    void Set(double B0, double B1, double B2, double A0, double A1, double A2)
    {
        b0 = B0 / A0; b1 = B1 / A0; b2 = B2 / A0; a1 = A1 / A0; a2 = A2 / A0;
    }

    public static Biquad Make(string kind, double f, double q, double gainDb = 0)
    {
        var bq = new Biquad();
        f = Math.Clamp(f, 10, SR * 0.45);
        double w = 2 * Math.PI * f / SR, cs = Math.Cos(w), sn = Math.Sin(w), alpha = sn / (2 * q), A = Math.Pow(10, gainDb / 40);
        switch (kind)
        {
            case "lowpass": bq.Set((1 - cs) / 2, 1 - cs, (1 - cs) / 2, 1 + alpha, -2 * cs, 1 - alpha); break;
            case "highpass": bq.Set((1 + cs) / 2, -(1 + cs), (1 + cs) / 2, 1 + alpha, -2 * cs, 1 - alpha); break;
            case "bandpass": bq.Set(alpha, 0, -alpha, 1 + alpha, -2 * cs, 1 - alpha); break;
            case "peak": bq.Set(1 + alpha * A, -2 * cs, 1 - alpha * A, 1 + alpha / A, -2 * cs, 1 - alpha / A); break;
            case "lowshelf":
            {
                double s = 2 * Math.Sqrt(A) * alpha;
                bq.Set(A * ((A + 1) - (A - 1) * cs + s), 2 * A * ((A - 1) - (A + 1) * cs), A * ((A + 1) - (A - 1) * cs - s),
                    (A + 1) + (A - 1) * cs + s, -2 * ((A - 1) + (A + 1) * cs), (A + 1) + (A - 1) * cs - s);
                break;
            }
            case "highshelf":
            {
                double s = 2 * Math.Sqrt(A) * alpha;
                bq.Set(A * ((A + 1) + (A - 1) * cs + s), -2 * A * ((A - 1) + (A + 1) * cs), A * ((A + 1) + (A - 1) * cs - s),
                    (A + 1) - (A - 1) * cs + s, 2 * ((A - 1) - (A + 1) * cs), (A + 1) - (A - 1) * cs - s);
                break;
            }
        }
        return bq;
    }

    public void Process(float[] buf, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            double x = buf[2 * i];
            double y = b0 * x + z1L; z1L = b1 * x - a1 * y + z2L; z2L = b2 * x - a2 * y; buf[2 * i] = (float)y;
            x = buf[2 * i + 1];
            y = b0 * x + z1R; z1R = b1 * x - a1 * y + z2R; z2R = b2 * x - a2 * y; buf[2 * i + 1] = (float)y;
        }
    }
}

sealed class EqFx : IFx
{
    readonly List<Biquad> _bands = [];
    public EqFx(Effect e)
    {
        if (e.Get("lowCut") > 10.5) { _bands.Add(Biquad.Make("highpass", e.Get("lowCut"), 0.707)); _bands.Add(Biquad.Make("highpass", e.Get("lowCut"), 0.707)); }
        if (Math.Abs(e.Get("low")) > 0.01) _bands.Add(Biquad.Make("lowshelf", e.Get("lowFreq"), 0.707, e.Get("low")));
        if (Math.Abs(e.Get("mid")) > 0.01) _bands.Add(Biquad.Make("peak", e.Get("midFreq"), e.Get("midQ"), e.Get("mid")));
        if (Math.Abs(e.Get("high")) > 0.01) _bands.Add(Biquad.Make("highshelf", e.Get("highFreq"), 0.707, e.Get("high")));
    }
    public void Process(float[] buf, int frames)
    {
        for (int b = 0; b < _bands.Count; b++) { var bq = _bands[b]; bq.Process(buf, frames); _bands[b] = bq; }
    }
}

sealed class FilterFx(Effect e) : IFx
{
    Biquad _bq = Biquad.Make(((int)Math.Round(e.Get("mode"))) switch { 1 => "highpass", 2 => "bandpass", _ => "lowpass" }, e.Get("cutoff"), e.Get("resonance"));
    public void Process(float[] buf, int frames) => _bq.Process(buf, frames);
}

sealed class CompFx(Effect e) : IFx
{
    public void Process(float[] buf, int frames)
    {
        const double SR = Synth.SampleRate;
        double th = e.Get("threshold"), ratio = e.Get("ratio"), makeup = e.Get("makeup");
        double ca = Math.Exp(-1 / (e.Get("attack") / 1000 * SR)), cr = Math.Exp(-1 / (e.Get("release") / 1000 * SR));
        double gr = 0;   // 下げている量（dB、0 以上）
        for (int i = 0; i < frames; i++)
        {
            double lvl = Db.FromGain(Math.Max(Math.Abs(buf[2 * i]), Math.Abs(buf[2 * i + 1])));
            double target = lvl > th ? (lvl - th) * (1 - 1 / ratio) : 0;
            gr = target > gr ? ca * gr + (1 - ca) * target : cr * gr + (1 - cr) * target;
            float g = (float)Db.ToGain(makeup - gr);
            buf[2 * i] *= g; buf[2 * i + 1] *= g;
        }
    }
}

/// <summary>Freeverb と同じ作り（コム8本・オールパス4本を左右に）。</summary>
sealed class ReverbFx : IFx
{
    static readonly int[] CombT = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
    static readonly int[] ApT = [556, 441, 341, 225];
    const int Spread = 23;
    readonly Effect _e;
    public ReverbFx(Effect e) { _e = e; }

    public void Process(float[] buf, int frames)
    {
        double sc = Synth.SampleRate / 44100.0;
        double fb = 0.7 + 0.28 * _e.Get("size"), damp = 0.4 * _e.Get("damp"), mix = _e.Get("mix"), width = _e.Get("width");
        int pre = (int)(_e.Get("predelay") / 1000 * Synth.SampleRate);
        var cl = CombT.Select(t => new float[(int)(t * sc)]).ToArray();
        var cr = CombT.Select(t => new float[(int)((t + Spread) * sc)]).ToArray();
        var al = ApT.Select(t => new float[(int)(t * sc)]).ToArray();
        var ar = ApT.Select(t => new float[(int)((t + Spread) * sc)]).ToArray();
        int[] ci = new int[8], cri = new int[8], ai = new int[4], ari = new int[4];
        double[] fl = new double[8], fr = new double[8];
        var preBuf = new float[Math.Max(1, pre)];
        int pi = 0;
        double w1 = width / 2 + 0.5, w2 = (1 - width) / 2;
        for (int i = 0; i < frames; i++)
        {
            float dl = buf[2 * i], dr = buf[2 * i + 1];
            float input = (dl + dr) * 0.015f;
            if (pre > 0) { float t = preBuf[pi]; preBuf[pi] = input; pi = (pi + 1) % pre; input = t; }
            double ol = 0, or = 0;
            for (int c = 0; c < 8; c++)
            {
                float y = cl[c][ci[c]]; fl[c] = y * (1 - damp) + fl[c] * damp; cl[c][ci[c]] = (float)(input + fl[c] * fb); if (++ci[c] >= cl[c].Length) ci[c] = 0; ol += y;
                y = cr[c][cri[c]]; fr[c] = y * (1 - damp) + fr[c] * damp; cr[c][cri[c]] = (float)(input + fr[c] * fb); if (++cri[c] >= cr[c].Length) cri[c] = 0; or += y;
            }
            for (int a = 0; a < 4; a++)
            {
                float b = al[a][ai[a]]; al[a][ai[a]] = (float)(ol + b * 0.5); ol = b - ol; if (++ai[a] >= al[a].Length) ai[a] = 0;
                b = ar[a][ari[a]]; ar[a][ari[a]] = (float)(or + b * 0.5); or = b - or; if (++ari[a] >= ar[a].Length) ari[a] = 0;
            }
            double wl = (ol * w1 + or * w2) * 3, wr = (or * w1 + ol * w2) * 3;
            buf[2 * i] = (float)(dl * (1 - mix) + wl * mix);
            buf[2 * i + 1] = (float)(dr * (1 - mix) + wr * mix);
        }
    }
}

sealed class DelayFx(Effect e, double bpm) : IFx
{
    public void Process(float[] buf, int frames)
    {
        int len = Math.Max(1, (int)(e.Get("time") * 60 / bpm * Synth.SampleRate));
        double fb = e.Get("feedback"), mix = e.Get("mix");
        bool pp = e.Get("pingpong") >= 0.5;
        double k = 1 - Math.Exp(-2 * Math.PI * e.Get("tone") / Synth.SampleRate);
        var L = new float[len]; var R = new float[len];
        double lpL = 0, lpR = 0;
        int p = 0;
        for (int i = 0; i < frames; i++)
        {
            float xl = buf[2 * i], xr = buf[2 * i + 1];
            float yl = L[p], yr = R[p];
            lpL += k * (yl - lpL); lpR += k * (yr - lpR);
            if (pp) { L[p] = (float)((xl + xr) * 0.5 + lpR * fb); R[p] = (float)(lpL * fb); }
            else { L[p] = (float)(xl + lpL * fb); R[p] = (float)(xr + lpR * fb); }
            if (++p >= len) p = 0;
            buf[2 * i] = (float)(xl * (1 - mix) + yl * mix);
            buf[2 * i + 1] = (float)(xr * (1 - mix) + yr * mix);
        }
    }
}

sealed class ChorusFx(Effect e) : IFx
{
    public void Process(float[] buf, int frames)
    {
        const double SR = Synth.SampleRate;
        double rate = e.Get("rate"), depth = e.Get("depth") / 1000 * SR, baseD = 0.007 * SR, mix = e.Get("mix");
        int size = (int)(baseD + depth + 4);
        var L = new float[size]; var R = new float[size];
        int w = 0;
        double Read(float[] d, double delay)
        {
            double pos = w - delay;
            while (pos < 0) pos += size;
            int i0 = (int)pos; double f = pos - i0;
            return d[i0] + (d[(i0 + 1) % size] - d[i0]) * f;
        }
        for (int i = 0; i < frames; i++)
        {
            float xl = buf[2 * i], xr = buf[2 * i + 1];
            L[w] = xl; R[w] = xr;
            double ph = 2 * Math.PI * rate * i / SR;
            double yl = Read(L, baseD + depth * 0.5 * (1 + Math.Sin(ph)));
            double yr = Read(R, baseD + depth * 0.5 * (1 + Math.Cos(ph)));
            if (++w >= size) w = 0;
            buf[2 * i] = (float)(xl * (1 - mix * 0.5) + yl * mix * 0.7);
            buf[2 * i + 1] = (float)(xr * (1 - mix * 0.5) + yr * mix * 0.7);
        }
    }
}

sealed class DriveFx(Effect e) : IFx
{
    public void Process(float[] buf, int frames)
    {
        double pre = Db.ToGain(e.Get("amount")), post = Db.ToGain(e.Get("output")), mix = e.Get("mix");
        double k = 1 - Math.Exp(-2 * Math.PI * e.Get("tone") / Synth.SampleRate);
        double norm = 1 / Math.Tanh(pre);   // 小さい音の大きさを保つ
        double lpL = 0, lpR = 0;
        for (int i = 0; i < frames; i++)
        {
            double xl = buf[2 * i], xr = buf[2 * i + 1];
            lpL += k * (Math.Tanh(xl * pre) * Math.Min(norm, 1) - lpL);
            lpR += k * (Math.Tanh(xr * pre) * Math.Min(norm, 1) - lpR);
            buf[2 * i] = (float)((xl * (1 - mix) + lpL * mix) * post);
            buf[2 * i + 1] = (float)((xr * (1 - mix) + lpR * mix) * post);
        }
    }
}

/// <summary>先読みのリミッター。録音済みの曲を書き出すので、先の音を見て下げ始められる。</summary>
sealed class LimiterFx(Effect e) : IFx
{
    public void Process(float[] buf, int frames)
    {
        double gain = Db.ToGain(e.Get("gain")), ceil = Db.ToGain(e.Get("ceiling"));
        double rel = Math.Exp(-1 / (e.Get("release") / 1000 * Synth.SampleRate));
        int la = (int)(0.003 * Synth.SampleRate);
        var need = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            double pk = Math.Max(Math.Abs(buf[2 * i]), Math.Abs(buf[2 * i + 1])) * gain;
            need[i] = (float)(pk > ceil ? ceil / pk : 1);
        }
        // その先 la サンプルの中のいちばん小さい値（単調な待ち行列）
        var mn = new float[frames];
        var dq = new LinkedList<int>();
        for (int i = frames - 1; i >= 0; i--)
        {
            while (dq.Count > 0 && need[dq.Last!.Value] >= need[i]) dq.RemoveLast();
            dq.AddLast(i);
            while (dq.First!.Value > i + la) dq.RemoveFirst();
            mn[i] = need[dq.First.Value];
        }
        // 下げ始めを la サンプルかけてなめらかにする（平均でも、山の所では必ず必要な量より下がる）
        double sum = 0, g2 = 1;
        for (int i = 0; i < frames; i++)
        {
            sum += mn[i];
            if (i >= la) sum -= mn[i - la];
            double g = i >= la ? sum / la : Math.Min(1, sum / (i + 1));
            g2 = g < g2 ? g : rel * g2 + (1 - rel) * g;
            buf[2 * i] = (float)(buf[2 * i] * gain * g2);
            buf[2 * i + 1] = (float)(buf[2 * i + 1] * gain * g2);
        }
    }
}
