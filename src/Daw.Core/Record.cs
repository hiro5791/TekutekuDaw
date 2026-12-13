using System.Diagnostics;
using System.IO;
using NAudio.Midi;
using NAudio.Wave;

namespace Tekuteku.Daw;

/// <summary>録音・演奏に使える機器。</summary>
public static class Devices
{
    public static List<string> AudioInputs()
    {
        var list = new List<string>();
        try { for (int i = 0; i < WaveInEvent.DeviceCount; i++) list.Add(WaveInEvent.GetCapabilities(i).ProductName); }
        catch (Exception) { }
        return list;
    }

    public static List<string> MidiInputs()
    {
        var list = new List<string>();
        try { for (int i = 0; i < MidiIn.NumberOfDevices; i++) list.Add(MidiIn.DeviceInfo(i).ProductName); }
        catch (Exception) { }
        return list;
    }

    /// <summary>名前で選ぶ。無ければ最初のもの（無ければ -1）。</summary>
    public static int Pick(List<string> list, string? name)
    {
        int i = name == null ? -1 : list.IndexOf(name);
        return i >= 0 ? i : list.Count > 0 ? 0 : -1;
    }
}

/// <summary>マイクから WAV に録音する。</summary>
public sealed class Recorder : IDisposable
{
    WaveInEvent? _in;
    WaveFileWriter? _w;
    readonly ManualResetEventSlim _done = new(true);
    volatile float _peak;

    public string Path { get; private set; } = "";
    /// <summary>録音を始めた時刻（Stopwatch）。ファイルの先頭はこの時刻の音。</summary>
    public long StartTicks { get; private set; }
    public string? Error { get; private set; }
    public bool IsRecording => _w != null;

    /// <summary>この前に読んでからの入力のいちばん大きい値（0〜1）</summary>
    public float TakePeak() { float p = _peak; _peak = 0; return p; }

    public void Start(int device, string path)
    {
        if (device < 0) throw new DawException(Loc.T("err.noMic"));
        Path = path;
        Error = null;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        int ch = 1;
        try { ch = Math.Clamp(WaveInEvent.GetCapabilities(device).Channels, 1, 2); } catch (Exception) { }
        var fmt = new WaveFormat(Synth.SampleRate, 16, ch);
        // 画面のスレッドに知らせを回させない（止めるときに画面のスレッドで待つので、回すと固まる）
        var ctx = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try { _in = new WaveInEvent { DeviceNumber = device, WaveFormat = fmt, BufferMilliseconds = 30, NumberOfBuffers = 4 }; }
        finally { SynchronizationContext.SetSynchronizationContext(ctx); }
        _w = new WaveFileWriter(path, fmt);
        _in.DataAvailable += (_, e) =>
        {
            _w?.Write(e.Buffer, 0, e.BytesRecorded);
            float pk = _peak;
            for (int i = 0; i + 1 < e.BytesRecorded; i += 2) pk = Math.Max(pk, Math.Abs(BitConverter.ToInt16(e.Buffer, i) / 32768f));
            _peak = pk;
        };
        _in.RecordingStopped += (_, e) =>
        {
            if (e.Exception != null) Error = e.Exception.Message;
            _w?.Dispose(); _w = null;
            _in?.Dispose(); _in = null;
            _done.Set();
        };
        _done.Reset();
        try
        {
            StartTicks = Stopwatch.GetTimestamp();
            _in.StartRecording();
        }
        catch (Exception e)
        {
            _w.Dispose(); _w = null; _in.Dispose(); _in = null; _done.Set();
            throw new DawException(Loc.T("err.recStart", e.Message));
        }
    }

    /// <summary>止めて、ファイルを書き終えるまで待つ。</summary>
    public void Stop()
    {
        _in?.StopRecording();
        _done.Wait(3000);
    }

    public void Dispose() => Stop();
}

/// <summary>MIDI キーボードから音を受け取る。</summary>
public sealed class MidiInput : IDisposable
{
    MidiIn? _in;
    /// <summary>（音の高さ, 強さ）。強さ 0 は鍵盤を離したとき。演奏の別スレッドから呼ばれる。</summary>
    public event Action<int, int>? Note;
    public string? Name { get; private set; }

    public void Open(string? name)
    {
        Close();
        var list = Devices.MidiInputs();
        int i = Devices.Pick(list, name);
        if (i < 0) return;
        try
        {
            _in = new MidiIn(i);
            _in.MessageReceived += (_, e) =>
            {
                if (e.MidiEvent is NoteOnEvent on) Note?.Invoke(on.NoteNumber, on.Velocity);
                else if (e.MidiEvent is NoteEvent off && off.CommandCode == MidiCommandCode.NoteOff) Note?.Invoke(off.NoteNumber, 0);
            };
            _in.Start();
            Name = list[i];
        }
        catch (Exception) { _in?.Dispose(); _in = null; Name = null; }
    }

    public void Close()
    {
        try { _in?.Stop(); _in?.Dispose(); } catch (Exception) { }
        _in = null; Name = null;
    }

    public void Dispose() => Close();
}

/// <summary>鍵盤を弾いた音をその場で鳴らす（トラックの音色で。エフェクトは通さない）。</summary>
public sealed class LiveSynth : ISampleProvider, IDisposable
{
    sealed class Voice { public float[] Buf = []; public int Pos; public int Pitch; public int Off = -1; }
    readonly List<Voice> _voices = [];
    WaveOutEvent? _out;
    const int Fade = Synth.SampleRate / 12;
    /// <summary>押したまま鳴らせる長さ（秒）</summary>
    const double Hold = 6;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Synth.SampleRate, 2);

    void Ensure()
    {
        if (_out != null) return;
        _out = new WaveOutEvent { DesiredLatency = 60 };
        _out.Init(this);
        _out.Play();
    }

    public void NoteOn(Track t, string? baseDir, int pitch, int velocity)
    {
        var buf = Synth.RenderNote(t, baseDir, pitch, Hold, velocity);
        float g = (float)t.Volume;
        for (int i = 0; i < buf.Length; i++) buf[i] *= g;
        lock (_voices)
        {
            NoteOffLocked(pitch);
            _voices.Add(new Voice { Buf = buf, Pitch = pitch });
        }
        Ensure();
    }

    public void NoteOff(int pitch) { lock (_voices) NoteOffLocked(pitch); }

    void NoteOffLocked(int pitch)
    {
        foreach (var v in _voices) if (v.Pitch == pitch && v.Off < 0) v.Off = v.Pos;
    }

    public void AllOff() { lock (_voices) foreach (var v in _voices) if (v.Off < 0) v.Off = v.Pos; }

    public int Read(float[] buffer, int offset, int count)
    {
        for (int i = 0; i < count; i++) buffer[offset + i] = 0;
        lock (_voices)
        {
            foreach (var v in _voices)
            {
                for (int i = 0; i < count && v.Pos < v.Buf.Length; i += 2, v.Pos += 2)
                {
                    float g = v.Off < 0 ? 1 : Math.Max(0, 1 - (v.Pos - v.Off) / 2f / Fade);
                    buffer[offset + i] += v.Buf[v.Pos] * g;
                    buffer[offset + i + 1] += v.Buf[v.Pos + 1] * g;
                }
            }
            _voices.RemoveAll(v => v.Pos >= v.Buf.Length || (v.Off >= 0 && v.Pos - v.Off >= Fade * 2));
        }
        return count;
    }

    public void Dispose()
    {
        _out?.Stop();
        _out?.Dispose();
        _out = null;
    }
}

/// <summary>
/// 録音の時刻を曲の中の位置に直す。再生を始めた時刻と、聞こえるまでの遅れ、カウントの長さから計算する。
/// </summary>
public static class RecordTiming
{
    /// <summary>Stopwatch の時刻 → 曲の中の秒。</summary>
    public static double SongSec(Player pl, long ticks, int latencyMs) =>
        (ticks - pl.StartTicks) / (double)Stopwatch.Frequency - Player.OutputLatency - latencyMs / 1000.0 - pl.CountInSec + pl.FromSec;

    /// <summary>マイクの録音ファイルの中で、曲の再生を始めた位置（FromSec）にあたる秒。</summary>
    public static double FileOffset(Player pl, Recorder rec, int latencyMs) =>
        (pl.StartTicks - rec.StartTicks) / (double)Stopwatch.Frequency + Player.OutputLatency + latencyMs / 1000.0 + pl.CountInSec;
}
