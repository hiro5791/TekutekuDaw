namespace Tekuteku.Daw;

/// <summary>
/// 内蔵の音源。曲全体を1回で波形（ステレオ・44.1kHz）にする。
/// 画面の再生も、WAV の書き出しも、この同じ計算を使う。
/// </summary>
public static class Synth
{
    public const int SampleRate = 44100;

    public static readonly string[] Instruments = ["lead", "piano", "bass", "pad", "sine", "drums"];

    public static string DisplayName(string inst) => Loc.T("inst." + inst);

    /// <summary>曲全体をレンダリングする。戻り値は L R L R … の並び。</summary>
    public static float[] Render(Project p)
    {
        var tm = new TempoMap(p);
        int frames = (int)((tm.Seconds(p.NotesEnd) + 1.5) * SampleRate);
        var buf = new float[frames * 2];
        bool anySolo = p.Tracks.Any(t => t.Solo);
        foreach (var t in p.Tracks)
        {
            if (t.Mute || (anySolo && !t.Solo)) continue;
            double ang = (t.Pan + 1) * Math.PI / 4;
            float gl = (float)(Math.Cos(ang) * Math.Sqrt(2) * t.Volume);
            float gr = (float)(Math.Sin(ang) * Math.Sqrt(2) * t.Volume);
            foreach (var n in t.Placed())
            {
                double s0 = tm.Seconds(n.Start);
                RenderVoice(t.Instrument, n.Pitch, tm.Seconds(n.End) - s0, n.Velocity, buf, (int)(s0 * SampleRate), gl, gr);
            }
        }
        for (int i = 0; i < buf.Length; i++) buf[i] = (float)Math.Tanh(buf[i]);
        return buf;
    }

    /// <summary>音を1つだけ鳴らす（画面で音を置いたときの試聴用）。</summary>
    public static float[] RenderNote(string instrument, int pitch, double seconds, int velocity = 100)
    {
        var buf = new float[(int)((seconds + 0.8) * SampleRate) * 2];
        RenderVoice(instrument, pitch, seconds, velocity, buf, 0, 0.8f, 0.8f);
        return buf;
    }

    static double PolyBlep(double t, double dt)
    {
        if (t < dt) { t /= dt; return t + t - t * t - 1; }
        if (t > 1 - dt) { t = (t - 1) / dt; return t * t + t + t + 1; }
        return 0;
    }

    static double Saw(double ph, double dt) => 2 * ph - 1 - PolyBlep(ph, dt);

    static double Square(double ph, double dt)
    {
        double v = ph < 0.5 ? 1 : -1;
        v += PolyBlep(ph, dt);
        double ph2 = ph + 0.5; if (ph2 >= 1) ph2 -= 1;
        v -= PolyBlep(ph2, dt);
        return v;
    }

    static void RenderVoice(string inst, int pitch, double dur, int vel, float[] buf, int start, float gl, float gr)
    {
        double amp = Math.Pow(vel / 127.0, 1.5) * 0.4;
        if (inst == "drums") { RenderDrum(pitch, amp * 2.2, buf, start, gl, gr); return; }

        double f = 440 * Math.Pow(2, (pitch - 69) / 12.0);
        double a, d, s, r;
        switch (inst)
        {
            case "piano": a = 0.003; d = 0; s = 1; r = 0.18; break;
            case "bass": a = 0.005; d = 0.15; s = 0.7; r = 0.08; break;
            case "pad": a = 0.25; d = 0.3; s = 0.8; r = 0.5; break;
            case "sine": a = 0.01; d = 0.05; s = 0.9; r = 0.1; break;
            default: a = 0.01; d = 0.08; s = 0.75; r = 0.12; break;
        }
        double pianoDecay = 1.2 + f / 500;

        double Env(double t)
        {
            if (inst == "piano") return Math.Min(1, t / a) * Math.Exp(-t * pianoDecay);
            if (t < a) return t / a;
            if (t < a + d) return 1 - (1 - s) * (t - a) / d;
            return s;
        }

        double relLevel = Env(dur);
        int n = (int)((dur + r) * SampleRate);
        double dt = f / SampleRate, dtA = dt * 1.004, dtB = dt * 0.996;
        double ph = 0, phA = 0.3, phB = 0.7, lp1 = 0, lp2 = 0;
        double nyq = SampleRate * 0.45;

        for (int i = 0; i < n; i++)
        {
            double t = i / (double)SampleRate;
            double env = t < dur ? Env(t) : relLevel * (1 - (t - dur) / r);
            double x, fc;
            switch (inst)
            {
                case "piano":
                    x = 0.6 * Saw(ph, dt) + 0.5 * Math.Sin(2 * Math.PI * ph);
                    fc = f * (2 + 7 * Math.Exp(-t * 4));
                    break;
                case "bass":
                    x = 0.7 * Saw(ph, dt) + 0.8 * Math.Sin(2 * Math.PI * ph);
                    fc = f * 3 + 900 * Math.Exp(-t * 8);
                    break;
                case "pad":
                    x = 0.5 * Saw(phA, dtA) + 0.5 * Saw(phB, dtB);
                    fc = f * 3;
                    break;
                case "sine":
                    x = Math.Sin(2 * Math.PI * ph);
                    fc = nyq;
                    break;
                default:
                    x = 0.6 * Saw(ph, dt) + 0.4 * Square(ph, dt);
                    fc = Math.Min(f * 6, 9000);
                    break;
            }
            ph += dt; if (ph >= 1) ph -= 1;
            phA += dtA; if (phA >= 1) phA -= 1;
            phB += dtB; if (phB >= 1) phB -= 1;

            double k = 1 - Math.Exp(-2 * Math.PI * Math.Min(fc, nyq) / SampleRate);
            lp1 += k * (x - lp1);
            lp2 += k * (lp1 - lp2);
            double y = lp2 * env * amp;

            int idx = (start + i) * 2;
            if (idx + 1 >= buf.Length) break;
            buf[idx] += (float)(y * gl);
            buf[idx + 1] += (float)(y * gr);
        }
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
