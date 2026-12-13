using System.IO;
using NAudio.Wave;

namespace Tekuteku.Daw;

/// <summary>サンプラーの1つの音（ファイル1つと、それを鳴らす鍵盤の範囲）。</summary>
public class SampleZone
{
    /// <summary>曲のファイルからの相対パス（曲の外にあれば絶対パス）</summary>
    public string File { get; set; } = "";
    public int Lo { get; set; }
    public int Hi { get; set; } = 127;
    /// <summary>このファイルをそのまま鳴らしたときの高さ</summary>
    public int Root { get; set; } = 60;
    /// <summary>高さを変えず、音の長さに関係なく最後まで鳴らす（ドラムや効果音向け）</summary>
    public bool OneShot { get; set; }
    /// <summary>音を押さえているあいだ、ファイル全体をくり返す</summary>
    public bool Loop { get; set; }
    /// <summary>細かい高さの調整（セント）</summary>
    public double Tune { get; set; }
}

/// <summary>トラックの音を、内蔵シンセ以外（WAV のサンプラー・SoundFont）から出すときの設定。</summary>
public class SoundSource
{
    /// <summary>sample か sf2</summary>
    public string Kind { get; set; } = "sample";
    public List<SampleZone>? Zones { get; set; }
    /// <summary>SoundFont のファイル</summary>
    public string? File { get; set; }
    public int Bank { get; set; }
    public int Preset { get; set; }
    /// <summary>SoundFont の音色名（表示用）</summary>
    public string? Name { get; set; }
    /// <summary>ドラムとして扱う（ピアノロールを楽器名の行にする・MIDI で10チャンネル）</summary>
    public bool Drums { get; set; }
    /// <summary>サンプラーの音を離したあとの余韻（秒）</summary>
    public double? Release { get; set; }
}

/// <summary>音のファイルを読み込んでおく（同じファイルを何度も読まない）。</summary>
public static class AudioCache
{
    public record Audio(float[] L, float[] R, int Rate);

    static readonly Dictionary<string, (DateTime Time, Audio Data)> _cache = [];
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Audio, float[]> _peaks = [];

    /// <summary>波形を描くための、PeakStep サンプルごとの左右の大きいほうの値。</summary>
    public const int PeakStep = 256;
    public static float[] Peaks(Audio au) => _peaks.GetValue(au, a =>
    {
        var pk = new float[a.L.Length / PeakStep + 1];
        for (int i = 0; i < a.L.Length; i++)
        {
            float v = Math.Max(Math.Abs(a.L[i]), Math.Abs(a.R[i]));
            if (v > pk[i / PeakStep]) pk[i / PeakStep] = v;
        }
        return pk;
    });

    /// <summary>読み込み済みのものを捨てる（録音で同じ名前のファイルを書き直したとき）</summary>
    public static void Forget(string path) { lock (_cache) _cache.Remove(Path.GetFullPath(path)); }

    public static Audio Load(string path)
    {
        string full = Path.GetFullPath(path);
        if (!System.IO.File.Exists(full)) throw new DawException(Loc.T("err.fileMissing", path));
        var time = System.IO.File.GetLastWriteTimeUtc(full);
        lock (_cache)
            if (_cache.TryGetValue(full, out var c) && c.Time == time) return c.Data;
        Audio data;
        try
        {
            using var r = new AudioFileReader(full);
            int ch = r.WaveFormat.Channels;
            var all = new List<float>();
            var tmp = new float[r.WaveFormat.SampleRate * ch];
            int n;
            while ((n = r.Read(tmp, 0, tmp.Length)) > 0) all.AddRange(tmp.AsSpan(0, n).ToArray());
            int frames = all.Count / ch;
            var L = new float[frames];
            var R = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                L[i] = all[i * ch];
                R[i] = ch > 1 ? all[i * ch + 1] : L[i];
            }
            data = new Audio(L, R, r.WaveFormat.SampleRate);
        }
        catch (Exception e) when (e is not DawException)
        {
            throw new DawException(Loc.T("err.audioRead", path, e.Message));
        }
        lock (_cache) _cache[full] = (time, data);
        return data;
    }
}

/// <summary>サンプラーで音を1つ鳴らす。</summary>
static class SamplerVoice
{
    const int SR = Synth.SampleRate;

    public static void Render(SoundSource src, string baseDir, int pitch, double dur, int vel, float[] buf, int start, float gl, float gr)
    {
        if (src.Zones == null) return;
        foreach (var z in src.Zones)
        {
            if (pitch < z.Lo || pitch > z.Hi) continue;
            var au = AudioCache.Load(Synth.Resolve(baseDir, z.File));
            double amp = Math.Pow(vel / 127.0, 1.5) * 0.9;
            double ratio = (z.OneShot ? 1 : Math.Pow(2, (pitch - z.Root + z.Tune / 100) / 12.0)) * au.Rate / SR;
            double rel = Math.Max(0.005, src.Release ?? 0.08);
            int len = au.L.Length;
            int n = z.OneShot ? (int)(len / ratio) : (int)((dur + rel) * SR);
            double pos = 0;
            for (int i = 0; i < n; i++)
            {
                if (pos >= len - 1)
                {
                    if (!z.Loop || z.OneShot) break;
                    pos -= len - 1;
                }
                int p0 = (int)pos;
                double fr = pos - p0;
                double l = au.L[p0] + (au.L[p0 + 1] - au.L[p0]) * fr;
                double r = au.R[p0] + (au.R[p0 + 1] - au.R[p0]) * fr;
                double t = i / (double)SR;
                double env = Math.Min(1, t / 0.002);
                if (!z.OneShot && t > dur) env *= Math.Max(0, 1 - (t - dur) / rel);
                int idx = (start + i) * 2;
                if (idx + 1 >= buf.Length) break;
                buf[idx] += (float)(l * env * amp * gl);
                buf[idx + 1] += (float)(r * env * amp * gr);
                pos += ratio;
            }
        }
    }
}
