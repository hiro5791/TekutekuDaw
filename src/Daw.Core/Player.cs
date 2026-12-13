using NAudio.Wave;

namespace Tekuteku.Daw;

class BufferSource(float[] data) : ISampleProvider
{
    int _pos;
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Synth.SampleRate, 2);
    public int Frame { get => Volatile.Read(ref _pos) / 2; set => _pos = Math.Clamp(value * 2, 0, data.Length); }

    public int Read(float[] buffer, int offset, int count)
    {
        int n = Math.Min(count, data.Length - _pos);
        if (n <= 0) return 0;
        // NAudio はバイト配列を float[] に見せかけて渡してくるので、Array.Copy は使えない
        for (int i = 0; i < n; i++) buffer[offset + i] = data[_pos + i];
        _pos += n;
        return n;
    }
}

/// <summary>PC のスピーカーから鳴らす。</summary>
public class Player : IDisposable
{
    WaveOutEvent? _out;
    BufferSource? _src;
    TempoMap? _tempo;

    public event Action? Stopped;
    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;
    public double DurationSec { get; private set; }
    /// <summary>再生中に音声デバイスで起きたエラー（無ければ null）。</summary>
    public string? LastError { get; private set; }

    /// <summary>いま鳴っている位置（拍）。出力の遅れぶんを引いた、おおよその値。</summary>
    public double PositionBeat => _src == null || _tempo == null ? 0 : _tempo.Beat(Math.Max(0, _src.Frame / (double)Synth.SampleRate - 0.1));

    public void Play(Project p, double fromBeat = 0)
    {
        Stop();
        LastError = null;
        var buf = Synth.Render(p);
        _tempo = new TempoMap(p);
        double from = _tempo.Seconds(Math.Max(0, fromBeat));
        _src = new BufferSource(buf) { Frame = (int)(from * Synth.SampleRate) };
        DurationSec = Math.Max(0, buf.Length / 2.0 / Synth.SampleRate - from);
        var o = new WaveOutEvent { DesiredLatency = 100 };
        o.PlaybackStopped += (_, e) => { if (e.Exception != null) LastError = e.Exception.Message; Stopped?.Invoke(); };
        o.Init(_src);
        o.Play();
        _out = o;
    }

    public void Stop()
    {
        var o = _out;
        _out = null;
        if (o == null) return;
        o.Stop();
        o.Dispose();
    }

    public static void Preview(Track track, string? baseDir, int pitch, double seconds = 0.3)
    {
        var o = new WaveOutEvent { DesiredLatency = 80 };
        o.PlaybackStopped += (_, _) => o.Dispose();
        o.Init(new BufferSource(Synth.RenderNote(track, baseDir, pitch, seconds)));
        o.Play();
    }

    public void Dispose() => Stop();
}
