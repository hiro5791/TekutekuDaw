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

/// <summary>
/// オートメーション：曲の途中で値を変える。点と点のあいだは直線で結び、最初の点より前は最初の値、最後の点より後は最後の値。
/// Owner はトラック・バスの id か "master"。Param は volume・pan・send:バスid・エフェクトid.項目名。
/// </summary>
public class Automation
{
    public string Owner { get; set; } = "";
    public string Param { get; set; } = "";
    public List<AutoPoint> Points { get; set; } = [];

    public double At(double beat)
    {
        var pts = Points;
        if (pts.Count == 0) return 0;
        if (beat <= pts[0].Beat) return pts[0].Value;
        for (int i = 1; i < pts.Count; i++)
            if (beat <= pts[i].Beat)
            {
                var (a, b) = (pts[i - 1], pts[i]);
                return b.Beat - a.Beat < 1e-9 ? b.Value : a.Value + (b.Value - a.Value) * (beat - a.Beat) / (b.Beat - a.Beat);
            }
        return pts[^1].Value;
    }
}

public class AutoPoint
{
    public double Beat { get; set; }
    public double Value { get; set; }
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

    /// <summary>
    /// エフェクトを作る。par(項目名, フレーム) がその時点の値を返す（オートメーションがあれば曲の途中で変わる）。
    /// 項目は 256 フレームごとに読み直す。
    /// </summary>
    public static IFx Create(Effect e, Par par, double maxBeatSec) => e.Type switch
    {
        "eq" => new EqFx(par),
        "comp" => new CompFx(par),
        "reverb" => new ReverbFx(par),
        "delay" => new DelayFx(par, maxBeatSec),
        "chorus" => new ChorusFx(par),
        "drive" => new DriveFx(par),
        "filter" => new FilterFx(par),
        "limiter" => new LimiterFx(par),
        _ => throw new DawException(Loc.T("err.fxType", e.Type, string.Join(" ", All.Select(t => t.Name)))),
    };
}

/// <summary>項目の値（名前, フレーム）</summary>
public delegate double Par(string name, int frame);

// ---- 音の処理（L R L R … の並びをその場で書き換える） ----

public interface IFx { void Process(float[] buf, int frames); }

static class Db
{
    public static double ToGain(double db) => Math.Pow(10, db / 20);
    public static double FromGain(double g) => 20 * Math.Log10(Math.Max(1e-9, g));
}

/// <summary>2次のフィルター（RBJ の式）。係数を変えても中の状態は保つ。</summary>
struct Biquad
{
    double b0, b1, b2, a1, a2, z1L, z2L, z1R, z2R;
    const double SR = Synth.SampleRate;

    void Set(double B0, double B1, double B2, double A0, double A1, double A2)
    {
        b0 = B0 / A0; b1 = B1 / A0; b2 = B2 / A0; a1 = A1 / A0; a2 = A2 / A0;
    }

    public void Design(string kind, double f, double q, double gainDb = 0)
    {
        f = Math.Clamp(f, 10, SR * 0.45);
        double w = 2 * Math.PI * f / SR, cs = Math.Cos(w), sn = Math.Sin(w), alpha = sn / (2 * q), A = Math.Pow(10, gainDb / 40);
        switch (kind)
        {
            case "lowpass": Set((1 - cs) / 2, 1 - cs, (1 - cs) / 2, 1 + alpha, -2 * cs, 1 - alpha); break;
            case "highpass": Set((1 + cs) / 2, -(1 + cs), (1 + cs) / 2, 1 + alpha, -2 * cs, 1 - alpha); break;
            case "bandpass": Set(alpha, 0, -alpha, 1 + alpha, -2 * cs, 1 - alpha); break;
            case "peak": Set(1 + alpha * A, -2 * cs, 1 - alpha * A, 1 + alpha / A, -2 * cs, 1 - alpha / A); break;
            case "lowshelf":
            {
                double s = 2 * Math.Sqrt(A) * alpha;
                Set(A * ((A + 1) - (A - 1) * cs + s), 2 * A * ((A - 1) - (A + 1) * cs), A * ((A + 1) - (A - 1) * cs - s),
                    (A + 1) + (A - 1) * cs + s, -2 * ((A - 1) + (A + 1) * cs), (A + 1) + (A - 1) * cs - s);
                break;
            }
            case "highshelf":
            {
                double s = 2 * Math.Sqrt(A) * alpha;
                Set(A * ((A + 1) + (A - 1) * cs + s), -2 * A * ((A - 1) + (A + 1) * cs), A * ((A + 1) + (A - 1) * cs - s),
                    (A + 1) - (A - 1) * cs + s, 2 * ((A - 1) - (A + 1) * cs), (A + 1) - (A - 1) * cs - s);
                break;
            }
        }
    }

    public void Process(float[] buf, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            double x = buf[2 * i];
            double y = b0 * x + z1L; z1L = b1 * x - a1 * y + z2L; z2L = b2 * x - a2 * y; buf[2 * i] = (float)y;
            x = buf[2 * i + 1];
            y = b0 * x + z1R; z1R = b1 * x - a1 * y + z2R; z2R = b2 * x - a2 * y; buf[2 * i + 1] = (float)y;
        }
    }
}

/// <summary>256 フレームずつ、項目を読み直しながら処理する下地。</summary>
abstract class BlockFx(Par par) : IFx
{
    protected const int Block = 256;
    protected const double SR = Synth.SampleRate;
    protected double P(string name, int frame) => par(name, frame);

    public void Process(float[] buf, int frames)
    {
        for (int s = 0; s < frames; s += Block) Run(buf, s, Math.Min(frames, s + Block));
    }

    protected abstract void Run(float[] buf, int from, int to);
}

sealed class EqFx(Par par) : BlockFx(par)
{
    Biquad _hp1, _hp2, _low, _mid, _high;
    protected override void Run(float[] buf, int from, int to)
    {
        double cut = P("lowCut", from), low = P("low", from), mid = P("mid", from), high = P("high", from);
        if (cut > 10.5) { _hp1.Design("highpass", cut, 0.707); _hp2.Design("highpass", cut, 0.707); _hp1.Process(buf, from, to); _hp2.Process(buf, from, to); }
        if (Math.Abs(low) > 0.01) { _low.Design("lowshelf", P("lowFreq", from), 0.707, low); _low.Process(buf, from, to); }
        if (Math.Abs(mid) > 0.01) { _mid.Design("peak", P("midFreq", from), P("midQ", from), mid); _mid.Process(buf, from, to); }
        if (Math.Abs(high) > 0.01) { _high.Design("highshelf", P("highFreq", from), 0.707, high); _high.Process(buf, from, to); }
    }
}

sealed class FilterFx(Par par) : BlockFx(par)
{
    Biquad _bq;
    protected override void Run(float[] buf, int from, int to)
    {
        _bq.Design(((int)Math.Round(P("mode", from))) switch { 1 => "highpass", 2 => "bandpass", _ => "lowpass" }, P("cutoff", from), P("resonance", from));
        _bq.Process(buf, from, to);
    }
}

sealed class CompFx(Par par) : BlockFx(par)
{
    double _gr;   // 下げている量（dB、0 以上）
    protected override void Run(float[] buf, int from, int to)
    {
        double th = P("threshold", from), ratio = P("ratio", from), makeup = P("makeup", from);
        double ca = Math.Exp(-1 / (P("attack", from) / 1000 * SR)), cr = Math.Exp(-1 / (P("release", from) / 1000 * SR));
        for (int i = from; i < to; i++)
        {
            double lvl = Db.FromGain(Math.Max(Math.Abs(buf[2 * i]), Math.Abs(buf[2 * i + 1])));
            double target = lvl > th ? (lvl - th) * (1 - 1 / ratio) : 0;
            _gr = target > _gr ? ca * _gr + (1 - ca) * target : cr * _gr + (1 - cr) * target;
            float g = (float)Db.ToGain(makeup - _gr);
            buf[2 * i] *= g; buf[2 * i + 1] *= g;
        }
    }
}

/// <summary>Freeverb と同じ作り（コム8本・オールパス4本を左右に）。</summary>
sealed class ReverbFx : BlockFx
{
    static readonly int[] CombT = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
    static readonly int[] ApT = [556, 441, 341, 225];
    const int Spread = 23;
    readonly float[][] _cl, _cr, _al, _ar;
    readonly int[] _ci = new int[8], _cri = new int[8], _ai = new int[4], _ari = new int[4];
    readonly double[] _fl = new double[8], _fr = new double[8];
    readonly float[] _pre = new float[(int)(0.2 * SR) + 1];
    int _pw;

    public ReverbFx(Par par) : base(par)
    {
        double sc = SR / 44100.0;
        _cl = CombT.Select(t => new float[(int)(t * sc)]).ToArray();
        _cr = CombT.Select(t => new float[(int)((t + Spread) * sc)]).ToArray();
        _al = ApT.Select(t => new float[(int)(t * sc)]).ToArray();
        _ar = ApT.Select(t => new float[(int)((t + Spread) * sc)]).ToArray();
    }

    protected override void Run(float[] buf, int from, int to)
    {
        double fb = 0.7 + 0.28 * P("size", from), damp = 0.4 * P("damp", from), mix = P("mix", from), width = P("width", from);
        int pre = Math.Min(_pre.Length - 1, (int)(P("predelay", from) / 1000 * SR));
        double w1 = width / 2 + 0.5, w2 = (1 - width) / 2;
        for (int i = from; i < to; i++)
        {
            float dl = buf[2 * i], dr = buf[2 * i + 1];
            float input = (dl + dr) * 0.015f;
            _pre[_pw] = input;
            int rd = _pw - pre; if (rd < 0) rd += _pre.Length;
            input = _pre[rd];
            if (++_pw >= _pre.Length) _pw = 0;
            double ol = 0, or = 0;
            for (int c = 0; c < 8; c++)
            {
                float y = _cl[c][_ci[c]]; _fl[c] = y * (1 - damp) + _fl[c] * damp; _cl[c][_ci[c]] = (float)(input + _fl[c] * fb); if (++_ci[c] >= _cl[c].Length) _ci[c] = 0; ol += y;
                y = _cr[c][_cri[c]]; _fr[c] = y * (1 - damp) + _fr[c] * damp; _cr[c][_cri[c]] = (float)(input + _fr[c] * fb); if (++_cri[c] >= _cr[c].Length) _cri[c] = 0; or += y;
            }
            for (int a = 0; a < 4; a++)
            {
                float b = _al[a][_ai[a]]; _al[a][_ai[a]] = (float)(ol + b * 0.5); ol = b - ol; if (++_ai[a] >= _al[a].Length) _ai[a] = 0;
                b = _ar[a][_ari[a]]; _ar[a][_ari[a]] = (float)(or + b * 0.5); or = b - or; if (++_ari[a] >= _ar[a].Length) _ari[a] = 0;
            }
            double wl = (ol * w1 + or * w2) * 3, wr = (or * w1 + ol * w2) * 3;
            buf[2 * i] = (float)(dl * (1 - mix) + wl * mix);
            buf[2 * i + 1] = (float)(dr * (1 - mix) + wr * mix);
        }
    }
}

/// <summary>ディレイ。間隔は拍で決め、その時点のテンポで秒にする。</summary>
sealed class DelayFx : BlockFx
{
    readonly float[] _l, _r;
    int _w;
    double _lpL, _lpR;
    readonly Par _par;

    /// <param name="maxBeatSec">曲の中でいちばん遅いテンポの1拍の秒数</param>
    public DelayFx(Par par, double maxBeatSec) : base(par)
    {
        _par = par;
        int size = (int)Math.Min(4 * maxBeatSec * SR, 20 * SR) + 2;
        _l = new float[size]; _r = new float[size];
    }

    protected override void Run(float[] buf, int from, int to)
    {
        int len = (int)Math.Clamp(P("time", from) * _par("beatSec", from) * SR, 1, _l.Length - 1);
        double fb = P("feedback", from), mix = P("mix", from);
        bool pp = P("pingpong", from) >= 0.5;
        double k = 1 - Math.Exp(-2 * Math.PI * P("tone", from) / SR);
        int n = _l.Length;
        for (int i = from; i < to; i++)
        {
            float xl = buf[2 * i], xr = buf[2 * i + 1];
            int rd = _w - len; if (rd < 0) rd += n;
            float yl = _l[rd], yr = _r[rd];
            _lpL += k * (yl - _lpL); _lpR += k * (yr - _lpR);
            if (pp) { _l[_w] = (float)((xl + xr) * 0.5 + _lpR * fb); _r[_w] = (float)(_lpL * fb); }
            else { _l[_w] = (float)(xl + _lpL * fb); _r[_w] = (float)(xr + _lpR * fb); }
            if (++_w >= n) _w = 0;
            buf[2 * i] = (float)(xl * (1 - mix) + yl * mix);
            buf[2 * i + 1] = (float)(xr * (1 - mix) + yr * mix);
        }
    }
}

sealed class ChorusFx(Par par) : BlockFx(par)
{
    readonly float[] _l = new float[(int)(0.025 * SR)], _r = new float[(int)(0.025 * SR)];
    int _w;
    double _ph;

    double Read(float[] d, double delay)
    {
        int size = d.Length;
        double pos = _w - delay;
        while (pos < 0) pos += size;
        int i0 = (int)pos; double f = pos - i0;
        return d[i0] + (d[(i0 + 1) % size] - d[i0]) * f;
    }

    protected override void Run(float[] buf, int from, int to)
    {
        double rate = P("rate", from), depth = P("depth", from) / 1000 * SR, baseD = 0.007 * SR, mix = P("mix", from);
        for (int i = from; i < to; i++)
        {
            float xl = buf[2 * i], xr = buf[2 * i + 1];
            _l[_w] = xl; _r[_w] = xr;
            _ph += 2 * Math.PI * rate / SR;
            double yl = Read(_l, baseD + depth * 0.5 * (1 + Math.Sin(_ph)));
            double yr = Read(_r, baseD + depth * 0.5 * (1 + Math.Cos(_ph)));
            if (++_w >= _l.Length) _w = 0;
            buf[2 * i] = (float)(xl * (1 - mix * 0.5) + yl * mix * 0.7);
            buf[2 * i + 1] = (float)(xr * (1 - mix * 0.5) + yr * mix * 0.7);
        }
    }
}

sealed class DriveFx(Par par) : BlockFx(par)
{
    double _lpL, _lpR;
    protected override void Run(float[] buf, int from, int to)
    {
        double pre = Db.ToGain(P("amount", from)), post = Db.ToGain(P("output", from)), mix = P("mix", from);
        double k = 1 - Math.Exp(-2 * Math.PI * P("tone", from) / SR);
        double norm = Math.Min(1, 1 / Math.Tanh(pre));
        for (int i = from; i < to; i++)
        {
            double xl = buf[2 * i], xr = buf[2 * i + 1];
            _lpL += k * (Math.Tanh(xl * pre) * norm - _lpL);
            _lpR += k * (Math.Tanh(xr * pre) * norm - _lpR);
            buf[2 * i] = (float)((xl * (1 - mix) + _lpL * mix) * post);
            buf[2 * i + 1] = (float)((xr * (1 - mix) + _lpR * mix) * post);
        }
    }
}

/// <summary>先読みのリミッター。録音済みの曲を書き出すので、先の音を見て下げ始められる。</summary>
sealed class LimiterFx(Par par) : IFx
{
    public void Process(float[] buf, int frames)
    {
        const int Blk = 256;
        int la = (int)(0.003 * Synth.SampleRate);
        var need = new float[frames];
        var gains = new float[frames];
        for (int s = 0; s < frames; s += Blk)
        {
            double gain = Db.ToGain(par("gain", s)), ceil = Db.ToGain(par("ceiling", s));
            for (int i = s; i < Math.Min(frames, s + Blk); i++)
            {
                gains[i] = (float)gain;
                double pk = Math.Max(Math.Abs(buf[2 * i]), Math.Abs(buf[2 * i + 1])) * gain;
                need[i] = (float)(pk > ceil ? ceil / pk : 1);
            }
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
        double sum = 0, g2 = 1, rel = 0;
        for (int i = 0; i < frames; i++)
        {
            if (i % Blk == 0) rel = Math.Exp(-1 / (par("release", i) / 1000 * Synth.SampleRate));
            sum += mn[i];
            if (i >= la) sum -= mn[i - la];
            double g = i >= la ? sum / la : Math.Min(1, sum / (i + 1));
            g2 = g < g2 ? g : rel * g2 + (1 - rel) * g;
            buf[2 * i] = (float)(buf[2 * i] * gains[i] * g2);
            buf[2 * i + 1] = (float)(buf[2 * i + 1] * gains[i] * g2);
        }
    }
}
