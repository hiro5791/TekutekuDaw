using NAudio.Wave;

namespace Tekuteku.Daw;

class BufferSource(float[] initial) : ISampleProvider
{
    int _pos;
    volatile float[] data = initial;
    /// <summary>鳴らしている途中で中身を差し替える（ミキサーで値を変えたとき）。位置はそのまま。</summary>
    public void Swap(float[] d) => data = d;
    /// <summary>終わりまで来ても止めず、無音を出し続ける（録音中）</summary>
    public bool Endless;
    /// <summary>メトロノームのクリックを鳴らすフレームと、小節の頭かどうか（並び順）</summary>
    public (int Frame, bool Accent)[] Clicks = [];
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Synth.SampleRate, 2);
    public int Frame { get => Volatile.Read(ref _pos) / 2; set => _pos = Math.Max(0, value * 2); }
    /// <summary>ループ再生：LoopEnd のフレームまで来たら LoopStart へ戻る（LoopEnd が 0 ならループしない）</summary>
    public int LoopStart, LoopEnd;
    /// <summary>一度でもループの頭へ戻ったか</summary>
    public volatile bool Wrapped;

    // クリックは、メロディより高い音（E7・B6）に、頭の「カッ」というノイズを足す。
    // 前は小さく短い 1175・1760 Hz の音で、音を置いた所では曲に埋もれて聞こえなかった（2026-12-19 ゆか「音を置いた所だとメトロノームが聞こえません」）。
    // 音の種類と音量は設定で選ぶ（2026-12-19 ゆか「両方足して」）。
    public float[] Hi = Player.ClickSound("click", true, 80), Lo = Player.ClickSound("click", false, 80);

    public int Read(float[] buffer, int offset, int count)
    {
        if (LoopEnd <= LoopStart || _pos >= LoopEnd * 2) return ReadPart(buffer, offset, count);
        // ループの終わりで頭へ戻りながら読む
        int done = 0;
        while (done < count)
        {
            int part = Math.Min(count - done, LoopEnd * 2 - _pos);
            int n = ReadPart(buffer, offset + done, part);
            // 曲の終わりよりループの終わりが後ろなら、そこまでは無音
            for (int i = n; i < part; i++) buffer[offset + done + i] = 0;
            _pos += part - n;
            done += part;
            if (_pos >= LoopEnd * 2) { _pos = LoopStart * 2; Wrapped = true; }
        }
        return count;
    }

    int ReadPart(float[] buffer, int offset, int count)
    {
        var data = this.data;
        int n = Math.Min(count, data.Length - _pos);
        if (n < 0) n = 0;
        // NAudio はバイト配列を float[] に見せかけて渡してくるので、Array.Copy は使えない
        for (int i = 0; i < n; i++) buffer[offset + i] = data[_pos + i];
        if (Endless) { for (int i = n; i < count; i++) buffer[offset + i] = 0; n = count; }
        if (n == 0) return 0;
        int f0 = _pos / 2, f1 = (_pos + n) / 2;
        foreach (var (cf, acc) in Clicks)
        {
            var c = acc ? Hi : Lo;
            if (cf >= f1) break;
            if (cf + c.Length <= f0) continue;
            for (int f = Math.Max(f0, cf); f < Math.Min(f1, cf + c.Length); f++)
            {
                int k = offset + (f - f0) * 2;
                buffer[k] = Math.Clamp(buffer[k] + c[f - cf], -1f, 1f); buffer[k + 1] = Math.Clamp(buffer[k + 1] + c[f - cf], -1f, 1f);
            }
        }
        _pos += n;
        return n;
    }
}

/// <summary>再生のしかた。</summary>
public record PlayOptions(bool Metronome = false, int CountInBars = 0, bool Endless = false, double LoopStart = 0, double LoopEnd = 0,
                          string MetroSound = "click", int MetroVolume = 80);

/// <summary>PC のスピーカーから鳴らす。</summary>
public class Player : IDisposable
{
    WaveOutEvent? _out;
    BufferSource? _src;
    TempoMap? _tempo;
    double _fromSec, _countSec;

    /// <summary>出力の遅れ（秒）。鳴らした位置から実際に聞こえるまで。</summary>
    public const double OutputLatency = 0.1;

    public event Action? Stopped;
    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;
    public double DurationSec { get; private set; }
    /// <summary>再生中に音声デバイスで起きたエラー（無ければ null）。</summary>
    public string? LastError { get; private set; }
    /// <summary>再生を始めた時刻（Stopwatch）</summary>
    public long StartTicks { get; private set; }
    public double FromSec => _fromSec;
    public double CountInSec => _countSec;
    /// <summary>カウントを鳴らしている途中か</summary>
    public bool InCountIn => _src != null && _src.Frame / (double)Synth.SampleRate - OutputLatency < _countSec;

    /// <summary>いま聞こえている曲の中の時刻（秒）。</summary>
    public double PositionSec
    {
        get
        {
            if (_src == null) return 0;
            double raw = (_src.Frame - _src.LoopStart) / (double)Synth.SampleRate - OutputLatency;
            // ループで頭へ戻った直後は、まだ前の周回の終わりが鳴っている
            if (_src.Wrapped && _src.LoopEnd > _src.LoopStart && raw < 0) raw += (_src.LoopEnd - _src.LoopStart) / (double)Synth.SampleRate;
            double sec = raw + _src.LoopStart / (double)Synth.SampleRate - _countSec + _fromSec;
            return _src.Wrapped ? sec : Math.Max(_fromSec, sec);
        }
    }

    /// <summary>いま鳴っている位置（拍）。出力の遅れぶんを引いた、おおよその値。</summary>
    public double PositionBeat => _src == null || _tempo == null ? 0 : _tempo.Beat(PositionSec);

    /// <summary>いま鳴らしている曲のメーターの値（トラック・バスの id と "master"）</summary>
    public Dictionary<string, (float[] L, float[] R)>? Meters { get; private set; }
    /// <summary>いま聞こえているメーターの区切り</summary>
    public int MeterBlock => _src == null || InCountIn ? -1 : (int)(PositionSec * Synth.SampleRate) / Synth.MeterBlock;
    public List<string> Warnings { get; private set; } = [];

    int _gen;

    /// <summary>曲の from からあとを、カウントのぶん後ろにずらして並べる。</summary>
    float[] Compose(float[] song)
    {
        int cf = (int)(_countSec * Synth.SampleRate), ff = (int)(_fromSec * Synth.SampleRate);
        int rest = Math.Max(0, song.Length / 2 - ff);
        var buf = new float[(cf + rest) * 2];
        for (int i = 0; i < rest * 2; i++) buf[cf * 2 + i] = song[ff * 2 + i];
        return buf;
    }

    /// <summary>鳴らしたまま、曲を作り直した音に差し替える（重いので裏で作る）。</summary>
    public void Refresh(Project p)
    {
        if (_src == null) return;
        int gen = ++_gen;
        Task.Run(() =>
        {
            try
            {
                var r = Synth.RenderFull(p);
                if (gen != _gen || _src == null) return;
                Meters = r.Meters;
                _src.Swap(Compose(r.Buffer));
            }
            catch (Exception) { /* 鳴らし直せないときは前の音のまま */ }
        });
    }

    public void Play(Project p, double fromBeat = 0, PlayOptions? opt = null)
    {
        opt ??= new();
        Stop();
        LastError = null;
        _gen++;
        var r = Synth.RenderFull(p);
        Meters = r.Meters;
        Warnings = r.Warnings;
        _tempo = new TempoMap(p);
        fromBeat = Math.Max(0, fromBeat);
        _fromSec = _tempo.Seconds(fromBeat);
        var bar = p.BarAt(fromBeat);
        double beatSec = _tempo.Seconds(fromBeat + 1) - _fromSec;
        _countSec = opt.CountInBars * bar.Length * beatSec;
        var buf = Compose(r.Buffer);
        _src = new BufferSource(buf)
        {
            Endless = opt.Endless, Clicks = Clicks(p, fromBeat, opt, bar, beatSec),
            Hi = ClickSound(opt.MetroSound, true, opt.MetroVolume), Lo = ClickSound(opt.MetroSound, false, opt.MetroVolume),
        };
        if (opt.LoopEnd > opt.LoopStart && opt.LoopStart >= fromBeat - 1e-9)
        {
            // ループの頭・終わりをバッファのフレームにする（バッファの頭はカウントの頭、その後ろが fromBeat から）
            int sr = Synth.SampleRate, cf = (int)(_countSec * sr), ff = (int)(_fromSec * sr);
            _src.LoopStart = cf + (int)(_tempo.Seconds(opt.LoopStart) * sr) - ff;
            _src.LoopEnd = cf + (int)(_tempo.Seconds(opt.LoopEnd) * sr) - ff;
        }
        DurationSec = buf.Length / 2.0 / Synth.SampleRate;
        DurationSec = buf.Length / 2.0 / Synth.SampleRate;
        var o = new WaveOutEvent { DesiredLatency = (int)(OutputLatency * 1000) };
        o.PlaybackStopped += (_, e) => { if (e.Exception != null) LastError = e.Exception.Message; Stopped?.Invoke(); };
        o.Init(_src);
        StartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        o.Play();
        _out = o;
    }

    /// <summary>カウントとメトロノームのクリックの位置。拍は拍子の分母の音符で数える（6/8 なら8分音符6つ）。</summary>
    (int, bool)[] Clicks(Project p, double fromBeat, PlayOptions opt, BarInfo bar, double beatSec)
    {
        var list = new List<(int, bool)>();
        int sr = Synth.SampleRate;
        for (int b = 0; b < opt.CountInBars; b++)
            for (int k = 0; k < bar.Num; k++)
                list.Add(((int)((b * bar.Length + k * bar.Length / bar.Num) * beatSec * sr), k == 0));
        if (opt.Metronome)
        {
            double until = Math.Max(p.NotesEnd, fromBeat) + 4 * 400;
            foreach (var bi in p.Bars(until))
                for (int k = 0; k < bi.Num; k++)
                {
                    double beat = bi.Start + k * bi.Length / bi.Num;
                    if (beat < fromBeat - 1e-6) continue;
                    list.Add(((int)((_countSec + _tempo!.Seconds(beat) - _fromSec) * sr), k == 0));
                }
        }
        return [.. list.OrderBy(x => x.Item1)];
    }

    public void Stop()
    {
        var o = _out;
        _out = null;
        if (o == null) return;
        o.Stop();
        o.Dispose();
    }

    /// <summary>メトロノームの音の種類。click＝カッ、beep＝ピッ（電子音）、wood＝コッ（木の音）、bell＝カウベル。</summary>
    public static readonly string[] MetroSounds = ["click", "beep", "wood", "bell"];

    /// <summary>メトロノームの音を名前（click・beep・wood・bell）か番号（1始まり）で選ぶ。</summary>
    public static string PickMetroSound(string key)
    {
        if (int.TryParse(key, out int n) && n >= 1 && n <= Player.MetroSounds.Length) return Player.MetroSounds[n - 1];
        return Player.MetroSounds.FirstOrDefault(x => x.Equals(key.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new DawException(Loc.T("err.metroSound", key, string.Join(" / ", Player.MetroSounds)));
    }

    /// <summary>
    /// メトロノームの1回分の音。accent は小節の頭（高い音）。volume は 0〜100。
    /// どの種類も、いちばん大きい所が volume/100 になるようにそろえる。
    /// </summary>
    public static float[] ClickSound(string sound, bool accent, int volume)
    {
        int sr = Synth.SampleRate;
        var rnd = new Random(1);
        double Env(int i, double ms) => Math.Exp(-i / (ms / 1000 * sr));
        double Sin(double f, int i) => Math.Sin(2 * Math.PI * f * i / sr);
        double Sq(double f, int i) => Math.Sign(Sin(f, i)) * 0.6 + Sin(f, i) * 0.4;
        double len = sound switch { "bell" => 0.18, "beep" => 0.07, _ => 0.06 };
        Func<int, double> f = sound switch
        {
            // ピッ：電子音。高さだけの音
            "beep" => i => Sin(accent ? 1760 : 1319, i) * Math.Min(1, i / (0.001 * sr)) * Env(i, 40),
            // コッ：木をたたいた音。少し低く、短い
            "wood" => i => (Sin(accent ? 1250 : 950, i) + 0.5 * Sin((accent ? 1250 : 950) * 2.76, i)) * Env(i, 18)
                           + (rnd.NextDouble() * 2 - 1) * Env(i, 1.5) * 0.6,
            // カウベル：2つの高さを重ねた、金属をたたいた音
            "bell" => i => (Sq(accent ? 800 : 587, i) + Sq(accent ? 1180 : 845, i)) * Env(i, 55),
            // カッ：メロディより高い音（E7・B6）に、頭のノイズを足す
            _ => i => Sin(accent ? 2637 : 1976, i) * Env(i, 25) + (rnd.NextDouble() * 2 - 1) * Env(i, 2) * 0.5,
        };
        var c = new float[(int)(len * sr)];
        for (int i = 0; i < c.Length; i++) c[i] = (float)f(i);
        float peak = c.Max(Math.Abs), g = peak > 0 ? Math.Clamp(volume, 0, 100) / 100f / peak : 0;
        for (int i = 0; i < c.Length; i++) c[i] *= g;
        return c;
    }

    /// <summary>メトロノームの音を試しに鳴らす（1小節ぶん、4回。最初が小節の頭）。</summary>
    public static void PreviewMetronome(string sound, int volume)
    {
        int sr = Synth.SampleRate, step = (int)(0.5 * sr);
        var buf = new float[(step * 4) * 2];
        for (int k = 0; k < 4; k++)
        {
            var c = ClickSound(sound, k == 0, volume);
            for (int i = 0; i < c.Length; i++) { buf[(k * step + i) * 2] += c[i]; buf[(k * step + i) * 2 + 1] += c[i]; }
        }
        var o = new WaveOutEvent { DesiredLatency = 80 };
        o.PlaybackStopped += (_, _) => o.Dispose();
        o.Init(new BufferSource(buf));
        o.Play();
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
