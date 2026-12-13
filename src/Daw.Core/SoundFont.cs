using System.IO;
using System.Text;

namespace Tekuteku.Daw;

/// <summary>SoundFont（.sf2）の音色1つ。</summary>
public record Sf2Preset(string Name, int Bank, int Preset, List<Sf2Zone> Zones);

/// <summary>音色または楽器の中の1つの範囲と、その設定（ジェネレーター）。</summary>
public class Sf2Zone
{
    public readonly short[] Gen = new short[61];
    public readonly bool[] Has = new bool[61];
    public int Lo => Has[G.KeyRange] ? Gen[G.KeyRange] & 0xFF : 0;
    public int Hi => Has[G.KeyRange] ? (Gen[G.KeyRange] >> 8) & 0xFF : 127;
    public int VLo => Has[G.VelRange] ? Gen[G.VelRange] & 0xFF : 0;
    public int VHi => Has[G.VelRange] ? (Gen[G.VelRange] >> 8) & 0xFF : 127;
    public bool Matches(int key, int vel) => key >= Lo && key <= Hi && vel >= VLo && vel <= VHi;
}

/// <summary>ジェネレーターの番号（SoundFont 2.01 の仕様の番号）。</summary>
static class G
{
    public const int StartOffset = 0, EndOffset = 1, StartLoopOffset = 2, EndLoopOffset = 3, StartCoarse = 4,
        FilterFc = 8, FilterQ = 9, EndCoarse = 12, Pan = 17,
        DelayVol = 33, AttackVol = 34, HoldVol = 35, DecayVol = 36, SustainVol = 37, ReleaseVol = 38,
        Instrument = 41, KeyRange = 43, VelRange = 44, StartLoopCoarse = 45, Keynum = 46, Velocity = 47,
        Attenuation = 48, EndLoopCoarse = 50, CoarseTune = 51, FineTune = 52, SampleId = 53, SampleModes = 54,
        ScaleTuning = 56, OverridingRootKey = 58;

    /// <summary>音色の側で指定できない（足し合わせない）もの</summary>
    public static bool NotAdditive(int g) => g is KeyRange or VelRange or Instrument or SampleId or SampleModes or Keynum or Velocity
        or OverridingRootKey or StartOffset or EndOffset or StartLoopOffset or EndLoopOffset or StartCoarse or EndCoarse or StartLoopCoarse or EndLoopCoarse or 57;

    public static short Default(int g) => g switch
    {
        FilterFc => 13500,
        DelayVol or AttackVol or HoldVol or DecayVol or ReleaseVol => -12000,
        ScaleTuning => 100,
        Keynum or Velocity or OverridingRootKey => -1,
        _ => 0,
    };
}

public record Sf2Sample(string Name, int Start, int End, int LoopStart, int LoopEnd, int Rate, int Root, int Correction);

/// <summary>1つの音を鳴らすのに使う、まとめ終わった設定。</summary>
public record Sf2Region(Sf2Sample Sample, int[] V);

public class SoundFont
{
    public string Path { get; }
    public List<Sf2Preset> Presets { get; } = [];
    public List<(string Name, List<Sf2Zone> Zones)> Instruments { get; } = [];
    public List<Sf2Sample> Samples { get; } = [];
    public float[] Data { get; private set; } = [];

    SoundFont(string path) { Path = path; }

    static readonly Dictionary<string, (DateTime, SoundFont)> _cache = [];

    public static SoundFont Load(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full)) throw new DawException(Loc.T("err.fileMissing", path));
        var time = File.GetLastWriteTimeUtc(full);
        lock (_cache)
            if (_cache.TryGetValue(full, out var c) && c.Item1 == time) return c.Item2;
        var sf = new SoundFont(full);
        try { sf.Parse(File.ReadAllBytes(full)); }
        catch (Exception e) when (e is not DawException) { throw new DawException(Loc.T("err.sf2Read", path, e.Message)); }
        lock (_cache) _cache[full] = (time, sf);
        return sf;
    }

    void Parse(byte[] b)
    {
        if (Encoding.ASCII.GetString(b, 0, 4) != "RIFF" || Encoding.ASCII.GetString(b, 8, 4) != "sfbk")
            throw new DawException(Loc.T("err.sf2Read", Path, "not sfbk"));
        var chunks = new Dictionary<string, (int Off, int Len)>();
        int pos = 12;
        while (pos + 8 <= b.Length)
        {
            string id = Encoding.ASCII.GetString(b, pos, 4);
            int len = BitConverter.ToInt32(b, pos + 4);
            if (id == "LIST")
            {
                int end = pos + 8 + len;
                int p2 = pos + 12;
                while (p2 + 8 <= end)
                {
                    string cid = Encoding.ASCII.GetString(b, p2, 4);
                    int clen = BitConverter.ToInt32(b, p2 + 4);
                    chunks[cid] = (p2 + 8, clen);
                    p2 += 8 + clen + (clen & 1);
                }
            }
            pos += 8 + len + (len & 1);
        }

        string Name(int off) { int e = Array.IndexOf(b, (byte)0, off, 20); return Encoding.ASCII.GetString(b, off, (e < 0 ? off + 20 : e) - off).Trim(); }

        // 波形（16bit）
        var (so, sl) = chunks["smpl"];
        Data = new float[sl / 2];
        for (int i = 0; i < Data.Length; i++) Data[i] = BitConverter.ToInt16(b, so + i * 2) / 32768f;

        var (sho, shl) = chunks["shdr"];
        for (int i = 0; i < shl / 46 - 1; i++)
        {
            int o = sho + i * 46;
            int root = b[o + 40];
            Samples.Add(new Sf2Sample(Name(o), BitConverter.ToInt32(b, o + 20), BitConverter.ToInt32(b, o + 24),
                BitConverter.ToInt32(b, o + 28), BitConverter.ToInt32(b, o + 32), BitConverter.ToInt32(b, o + 36),
                root > 127 ? 60 : root, (sbyte)b[o + 41]));
        }

        List<Sf2Zone> Zones(string bagId, string genId, int from, int to)
        {
            var (bo, _) = chunks[bagId];
            var (go, _) = chunks[genId];
            var list = new List<Sf2Zone>();
            for (int z = from; z < to; z++)
            {
                int g0 = BitConverter.ToUInt16(b, bo + z * 4), g1 = BitConverter.ToUInt16(b, bo + (z + 1) * 4);
                var zone = new Sf2Zone();
                for (int g = g0; g < g1; g++)
                {
                    int oper = BitConverter.ToUInt16(b, go + g * 4);
                    if (oper > 60) continue;
                    zone.Gen[oper] = BitConverter.ToInt16(b, go + g * 4 + 2);
                    zone.Has[oper] = true;
                }
                list.Add(zone);
            }
            return list;
        }

        var (io, il) = chunks["inst"];
        int ni = il / 22;
        for (int i = 0; i < ni - 1; i++)
        {
            int o = io + i * 22;
            Instruments.Add((Name(o), Zones("ibag", "igen", BitConverter.ToUInt16(b, o + 20), BitConverter.ToUInt16(b, o + 22 + 20))));
        }

        var (po, pl) = chunks["phdr"];
        int np = pl / 38;
        for (int i = 0; i < np - 1; i++)
        {
            int o = po + i * 38;
            Presets.Add(new Sf2Preset(Name(o), BitConverter.ToUInt16(b, o + 22), BitConverter.ToUInt16(b, o + 20),
                Zones("pbag", "pgen", BitConverter.ToUInt16(b, o + 24), BitConverter.ToUInt16(b, o + 38 + 24))));
        }
        Presets.Sort((x, y) => x.Bank != y.Bank ? x.Bank.CompareTo(y.Bank) : x.Preset.CompareTo(y.Preset));
    }

    public Sf2Preset? Find(int bank, int preset) => Presets.FirstOrDefault(p => p.Bank == bank && p.Preset == preset);

    /// <summary>その鍵盤と強さで鳴らす範囲を、音色と楽器の設定をまとめて返す。</summary>
    public IEnumerable<Sf2Region> Regions(Sf2Preset preset, int key, int vel)
    {
        var pGlobal = preset.Zones.Count > 0 && !preset.Zones[0].Has[G.Instrument] ? preset.Zones[0] : null;
        foreach (var pz in preset.Zones)
        {
            if (!pz.Has[G.Instrument] || !pz.Matches(key, vel)) continue;
            int ii = pz.Gen[G.Instrument];
            if (ii < 0 || ii >= Instruments.Count) continue;
            var izs = Instruments[ii].Zones;
            var iGlobal = izs.Count > 0 && !izs[0].Has[G.SampleId] ? izs[0] : null;
            foreach (var iz in izs)
            {
                if (!iz.Has[G.SampleId] || !iz.Matches(key, vel)) continue;
                int si = (ushort)iz.Gen[G.SampleId];
                if (si >= Samples.Count) continue;
                var v = new int[61];
                for (int g = 0; g < 61; g++)
                {
                    v[g] = iz.Has[g] ? iz.Gen[g] : iGlobal != null && iGlobal.Has[g] ? iGlobal.Gen[g] : G.Default(g);
                    if (G.NotAdditive(g)) continue;
                    v[g] += pz.Has[g] ? pz.Gen[g] : pGlobal != null && pGlobal.Has[g] ? pGlobal.Gen[g] : 0;
                }
                yield return new Sf2Region(Samples[si], v);
            }
        }
    }
}

/// <summary>SoundFont の音を1つ鳴らす。</summary>
static class Sf2Voice
{
    const int SR = Synth.SampleRate;

    /// <summary>SoundFont 全体の音量（内蔵の音色と同じくらいの大きさにする）</summary>
    public static double Gain = 1.4;

    static double Sec(int timecents) => timecents <= -12000 ? 0 : Math.Pow(2, timecents / 1200.0);

    public static void Render(SoundFont sf, Sf2Preset preset, int pitch, double dur, int vel, float[] buf, int start, float gl, float gr)
    {
        foreach (var rg in sf.Regions(preset, pitch, vel))
        {
            var v = rg.V;
            var s = rg.Sample;
            int key = v[G.Keynum] >= 0 ? v[G.Keynum] : pitch;
            int root = v[G.OverridingRootKey] >= 0 ? v[G.OverridingRootKey] : s.Root;
            double cents = (key - root) * v[G.ScaleTuning] + v[G.CoarseTune] * 100 + v[G.FineTune] + s.Correction;
            double ratio = Math.Pow(2, cents / 1200) * s.Rate / SR;

            int st = s.Start + v[G.StartOffset] + v[G.StartCoarse] * 32768;
            int en = s.End + v[G.EndOffset] + v[G.EndCoarse] * 32768;
            int ls = s.LoopStart + v[G.StartLoopOffset] + v[G.StartLoopCoarse] * 32768;
            int le = s.LoopEnd + v[G.EndLoopOffset] + v[G.EndLoopCoarse] * 32768;
            st = Math.Clamp(st, 0, sf.Data.Length - 2);
            en = Math.Clamp(en, st + 1, sf.Data.Length - 1);
            int mode = v[G.SampleModes] & 3;
            bool loop = (mode == 1 || mode == 3) && le > ls + 1 && ls >= st && le <= en;

            double delay = Sec(v[G.DelayVol]), attack = Sec(v[G.AttackVol]), hold = Sec(v[G.HoldVol]);
            double decay = Sec(v[G.DecayVol]), release = Math.Max(0.006, Sec(v[G.ReleaseVol]));
            double susDb = Math.Clamp(v[G.SustainVol], 0, 1440) / 10.0;
            // 多くの再生ソフト（FluidSynth など）と同じく、減衰の値は 0.4 倍して使う（EMU の機械に合わせた作り）
            double amp = Math.Pow(10, -Math.Max(0, v[G.Attenuation]) * 0.4 / 200.0) * Math.Pow(vel / 127.0, 2) * Gain;
            double pan = Math.Clamp(v[G.Pan] / 500.0, -1, 1);
            double ang = (pan + 1) * Math.PI / 4;
            double pl = Math.Cos(ang) * Math.Sqrt(2), pr = Math.Sin(ang) * Math.Sqrt(2);
            bool filter = v[G.FilterFc] < 13500;
            double g = 0, kq = 1.414;
            if (filter)
            {
                double fc = Math.Min(SR * 0.45, 8.176 * Math.Pow(2, v[G.FilterFc] / 1200.0));
                g = Math.Tan(Math.PI * fc / SR);
                kq = 1 / (0.707 * Math.Pow(10, Math.Max(0, v[G.FilterQ]) / 200.0));
            }

            // 音量のエンベロープ（dB で考える）
            double DbAt(double t)
            {
                t -= delay;
                if (t < 0) return -200;
                if (t < attack) return 20 * Math.Log10(Math.Max(1e-5, t / attack));
                t -= attack;
                if (t < hold) return 0;
                t -= hold;
                if (decay <= 0) return -susDb;
                return Math.Max(-susDb, -100 * t / decay);
            }

            double relStartDb = DbAt(dur);
            double relDur = release * Math.Max(0.05, (100 + Math.Max(-100, relStartDb)) / 100);
            int n = (int)((dur + relDur) * SR);
            double pos = st, ic1 = 0, ic2 = 0;
            for (int i = 0; i < n; i++)
            {
                int p0 = (int)pos;
                if (loop && (i / (double)SR < dur || mode == 1))
                {
                    while (p0 >= le) { pos -= le - ls; p0 = (int)pos; }
                }
                else if (p0 >= en - 1) break;
                double fr = pos - p0;
                int p1 = loop && p0 + 1 >= le ? ls : p0 + 1;
                double x = sf.Data[p0] + (sf.Data[Math.Min(p1, sf.Data.Length - 1)] - sf.Data[p0]) * fr;
                double t = i / (double)SR;
                double db = t < dur ? DbAt(t) : relStartDb - 100 * (t - dur) / release;
                if (db < -100) { if (t >= dur) break; pos += ratio; continue; }
                double env = Math.Pow(10, db / 20);
                double y = x;
                if (filter)
                {
                    double v1 = (ic1 + g * (y - ic2)) / (1 + g * (g + kq));
                    double v2 = ic2 + g * v1;
                    ic1 = 2 * v1 - ic1; ic2 = 2 * v2 - ic2;
                    y = v2;
                }
                y *= env * amp;
                int idx = (start + i) * 2;
                if (idx + 1 >= buf.Length) break;
                buf[idx] += (float)(y * gl * pl);
                buf[idx + 1] += (float)(y * gr * pr);
                pos += ratio;
            }
        }
    }
}
