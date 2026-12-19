using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>録音・メトロノーム・鍵盤で弾く。</summary>
public partial class MainWindow
{
    readonly Recorder _rec = new();
    readonly MidiInput _midi = new();
    readonly LiveSynth _live = new();
    Settings _settings = Settings.Load();

    string? _recTrackId;
    bool _recAudio;
    double _recFrom;
    double? _recStopBeat;
    string? _lastRecMessage;
    readonly List<(int Pitch, int Vel, long On, long Off)> _recNotes = [];
    readonly Dictionary<int, (int Vel, long On)> _held = [];
    int _kbOctave = 60;

    public bool IsRecording => _recTrackId != null;

    void InitRecording()
    {
        _midi.Note += (pitch, vel) =>
        {
            long ticks = Stopwatch.GetTimestamp();
            Dispatcher.BeginInvoke(() => OnNote(pitch, vel, ticks));
        };
        _midi.Open(_settings.MidiInput);
        MetroBtn.IsChecked = _settings.Metronome;
        Closed += (_, _) => { if (IsRecording) StopRecording(); _midi.Dispose(); _live.Dispose(); };
    }

    void ApplyRecordLanguage()
    {
        RecBtn.Content = Loc.T("ui.record");
        RecBtn.ToolTip = Loc.T("ui.recordTip");
        LoopBtn.Content = Loc.T("ui.loop");
        LoopBtn.ToolTip = Loc.T("ui.loopTip");
        MetroBtn.Content = Loc.T("ui.metronome");
        MetroBtn.ToolTip = Loc.T("ui.metronomeTip");
        KeysBtn.Content = Loc.T("ui.keys");
        KeysBtn.ToolTip = Loc.T("ui.keysTip");
    }

    PlayOptions PlayOpts(bool rec) => rec || !_loopOn
        ? new(_settings.Metronome, rec ? _settings.CountIn : 0, rec, MetroSound: _settings.MetroSound, MetroVolume: _settings.MetroVolume)
        : new(_settings.Metronome, 0, false, _loopStart, _loopEnd, _settings.MetroSound, _settings.MetroVolume);

    // ---- ループ再生（同じ所をくり返し再生する） ----
    // ループの範囲は曲に保存する（2026-12-19 ゆか「ループの範囲も曲に保存してください」）
    bool _loopOn => Session.Project.Loop?.On == true;
    double _loopStart => Session.Project.Loop?.Start ?? 0;
    double _loopEnd => Session.Project.Loop?.End ?? 0;

    /// <summary>曲のループの範囲を、ボタンと画面に映す。</summary>
    void ShowLoop()
    {
        LoopBtn.IsChecked = _loopOn;
        foreach (var c in new TimelineControl[] { Roll, Arrange }) { c.LoopOn = _loopOn; c.LoopStart = _loopStart; c.LoopEnd = _loopEnd; c.InvalidateVisual(); }
    }

    void Loop_Click(object sender, RoutedEventArgs e) => SetLoop(LoopBtn.IsChecked == true);

    /// <summary>ループのオン・オフ。範囲が無ければ、カーソルの小節から4小節にする。再生中ならすぐ効く。</summary>
    void SetLoop(bool on, double? start = null, double? end = null)
    {
        var p = Session.Project;
        double s = _loopStart, en = _loopEnd;
        if (start is { } s0 && end is { } e0) { s = s0; en = e0; }
        else if (on && en <= s) { s = p.FloorBar(_cursor); en = p.AddBars(s, 4); }
        try { Session.SetLoop(s, en, on); } catch (Exception ex) { ShowError(ex.Message); }
        ShowLoop();
        if (on) StatusText.Text = Loc.T("msg.loopOn", p.FormatPos(_loopStart), p.FormatPos(_loopEnd));
        if (_player.IsPlaying && !IsRecording) Play(_player.PositionBeat);
    }

    // ---- 弾く（MIDI キーボードと PC のキーボード） ----

    void OnNote(int pitch, int vel, long ticks)
    {
        var t = (IsRecording ? Session.Project.Tracks.FirstOrDefault(x => x.Id == _recTrackId) : null) ?? SelectedTrack;
        if (t == null || t.IsAudio) return;
        if (vel > 0)
        {
            _live.NoteOn(t, Session.Project.BaseDir, pitch, vel);
            if (IsRecording && !_recAudio) _held[pitch] = (vel, ticks);
        }
        else
        {
            _live.NoteOff(pitch);
            if (_held.Remove(pitch, out var h)) _recNotes.Add((pitch, h.Vel, h.On, ticks));
        }
    }

    /// <summary>PC のキーボードの並び（A が ド、W が ド#、…）。</summary>
    static readonly Key[] KeyMap = [Key.A, Key.W, Key.S, Key.E, Key.D, Key.F, Key.T, Key.G, Key.Y, Key.H, Key.U, Key.J, Key.K, Key.O, Key.L, Key.P];

    bool KeyboardNote(KeyEventArgs e, bool down)
    {
        if (KeysBtn.IsChecked != true || Keyboard.Modifiers != ModifierKeys.None) return false;
        if (down && e.Key is Key.Z or Key.X)
        {
            _kbOctave = Math.Clamp(_kbOctave + (e.Key == Key.Z ? -12 : 12), 24, 96);
            _live.AllOff();
            StatusText.Text = Loc.T("msg.keysOctave", Pitch.Name(_kbOctave));
            return true;
        }
        int i = Array.IndexOf(KeyMap, e.Key);
        if (i < 0) return false;
        if (down && e.IsRepeat) return true;
        OnNote(_kbOctave + i, down ? 100 : 0, Stopwatch.GetTimestamp());
        return true;
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;
        if (KeyboardNote(e, false)) e.Handled = true;
    }

    void Keys_Click(object sender, RoutedEventArgs e)
    {
        if (KeysBtn.IsChecked == true)
        {
            Keyboard.ClearFocus();
            StatusText.Text = Loc.T("msg.keysOn", Pitch.Name(_kbOctave));
        }
        else { _live.AllOff(); StatusText.Text = ""; }
    }

    void Metro_Click(object sender, RoutedEventArgs e) => SetMetronome(MetroBtn.IsChecked == true);

    void Metro_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e) { e.Handled = true; ShowMetronomeSettings(); }

    /// <summary>メトロノームの設定（鳴らすか・音の種類・音量）。再生中なら新しい音で鳴らし直す。</summary>
    void ShowMetronomeSettings()
    {
        if (MetronomeDialog.Show(this, _settings) is not { } r) return;
        _settings.Metronome = r.On; _settings.MetroSound = r.Sound; _settings.MetroVolume = r.Volume;
        _settings.Save();
        MetroBtn.IsChecked = r.On;
        StatusText.Text = Loc.T("msg.metroSaved", Loc.T(r.On ? "msg.metronomeOn" : "msg.metronomeOff"), Loc.T("ui.metro." + r.Sound), r.Volume);
        if (_player.IsPlaying && !IsRecording) Play(_player.PositionBeat);
    }

    public string SetMetronome(bool on)
    {
        _settings.Metronome = on;
        _settings.Save();
        MetroBtn.IsChecked = on;
        if (_player.IsPlaying && !IsRecording) Play(_player.PositionBeat);
        return Loc.T(on ? "msg.metronomeOn" : "msg.metronomeOff");
    }

    // ---- 録音 ----

    void Rec_Click(object sender, RoutedEventArgs e)
    {
        try { StatusText.Text = IsRecording ? StopRecording() : StartRecording(); }
        catch (DawException ex) { StatusText.Text = ex.Message; }
    }

    /// <summary>録音を始める。オーディオトラックならマイク、それ以外なら鍵盤（MIDI キーボードと PC のキーボード）。</summary>
    public string StartRecording(double? from = null, string? trackKey = null, double? seconds = null, double? bars = null)
    {
        if (IsRecording) throw new DawException(Loc.T("err.recording"));
        var p = Session.Project;
        var t = trackKey != null ? p.FindTrack(trackKey) : SelectedTrack ?? throw new DawException(Loc.T("err.recNoTrack"));
        _trackId = t.Id;
        _recFrom = Math.Max(0, from ?? _cursor);
        var tm = new TempoMap(p);
        _recStopBeat = bars is { } b ? p.AddBars(_recFrom, b) : seconds is { } s ? tm.Beat(tm.Seconds(_recFrom) + s) : null;
        _recAudio = t.IsAudio;
        _recNotes.Clear(); _held.Clear();
        _player.Stop();
        if (_recAudio)
        {
            string dir = Session.AudioDir;
            var inputs = Devices.AudioInputs();
            _rec.Start(Devices.Pick(inputs, _settings.AudioInput), Path.Combine(dir, $"rec_{DateTime.Now:yyyyMMdd_HHmmss}.wav"));
        }
        _recTrackId = t.Id;
        try { _player.Play(p, _recFrom, PlayOpts(true)); }
        catch (Exception)
        {
            _recTrackId = null;
            if (_recAudio) _rec.Stop();
            throw;
        }
        RollPlayhead.Visibility = Visibility.Visible;
        ArrPlayhead.Visibility = Visibility.Visible;
        _timer.Start();
        UpdateRecButton();
        RefreshAll();
        return Loc.T(_recAudio ? "msg.recAudio" : "msg.recMidi", t.Name, p.FormatPos(_recFrom));
    }

    /// <summary>録音を止めて、録ったものを曲に入れる。</summary>
    public string StopRecording()
    {
        if (!IsRecording) return "";
        var p = Session.Project;
        string trackId = _recTrackId!;
        long end = Stopwatch.GetTimestamp();
        var tm = new TempoMap(p);
        string msg;
        if (_recAudio)
        {
            double offset = RecordTiming.FileOffset(_player, _rec, _settings.LatencyMs);
            _player.Stop();
            _rec.Stop();
            _recTrackId = null;
            if (_rec.Error != null) msg = Loc.T("err.recStart", _rec.Error);
            else
            {
                AudioCache.Forget(_rec.Path);
                try
                {
                    msg = Session.Apply(new JsonObject
                    {
                        ["op"] = "addAudio", ["track"] = trackId, ["file"] = _rec.Path, ["start"] = _recFrom,
                        ["offset"] = Math.Round(offset, 4), ["replace"] = true,
                    }, "user");
                }
                catch (DawException e) { msg = e.Message; }
            }
        }
        else
        {
            foreach (var (pitch, h) in _held) _recNotes.Add((pitch, h.Vel, h.On, end));
            _held.Clear();
            _live.AllOff();
            var arr = new JsonArray();
            foreach (var n in _recNotes.OrderBy(n => n.On))
            {
                double s = tm.Beat(RecordTiming.SongSec(_player, n.On, _settings.LatencyMs));
                double e = tm.Beat(RecordTiming.SongSec(_player, n.Off, _settings.LatencyMs));
                if (s < _recFrom - 0.125) continue;   // カウントの途中で弾いたもの
                s = Math.Max(_recFrom, s);
                arr.Add(new JsonObject { ["pitch"] = n.Pitch, ["start"] = Math.Round(s, 4), ["length"] = Math.Round(Math.Max(1 / 32.0, e - s), 4), ["velocity"] = n.Vel });
            }
            _player.Stop();
            _recTrackId = null;
            if (arr.Count == 0) msg = Loc.T("msg.recNothing");
            else
            {
                try { msg = Session.Apply(new JsonObject { ["op"] = "recordNotes", ["track"] = trackId, ["notes"] = arr }, "user"); }
                catch (DawException e) { msg = e.Message; }
            }
        }
        _recStopBeat = null;
        _lastRecMessage = msg;
        UpdatePlayState();
        UpdateRecButton();
        RefreshAll();
        return msg;
    }

    /// <summary>録音中の表示（再生位置のタイマーから呼ぶ）。</summary>
    void UpdateRecording()
    {
        if (!IsRecording) return;
        if (_recStopBeat is { } sb && _player.PositionBeat >= sb) { StatusText.Text = StopRecording(); return; }
        if (_player.InCountIn) { StatusText.Text = Loc.T("msg.countIn"); return; }
        if (_recAudio)
        {
            double db = 20 * Math.Log10(Math.Max(1e-4, _rec.TakePeak()));
            StatusText.Text = Loc.T(db > -1 ? "msg.recLevelOver" : "msg.recLevel", Math.Round(db));
        }
        else StatusText.Text = Loc.T("msg.recNotes", _recNotes.Count + _held.Count);
    }

    void UpdateRecButton()
    {
        RecBtn.Background = IsRecording ? new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)) : null;
        RecBtn.Foreground = IsRecording ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));
    }

    void RecSettings_Click(object sender, RoutedEventArgs e)
    {
        if (RecordDialog.Show(this, _settings) is not { } s) return;
        _settings = s;
        _settings.Save();
        MetroBtn.IsChecked = s.Metronome;
        _midi.Open(s.MidiInput);
        StatusText.Text = Loc.T("msg.recSettingsSaved");
    }

    /// <summary>Claude から録音の設定を変える。</summary>
    public string SetRecordSettings(JsonObject body)
    {
        var changes = new List<string>();
        if (body["input"]?.ToString() is { } inp) { _settings.AudioInput = PickDevice(Devices.AudioInputs(), inp); changes.Add(_settings.AudioInput); }
        if (body["midi"]?.ToString() is { } mi) { _settings.MidiInput = PickDevice(Devices.MidiInputs(), mi); _midi.Open(_settings.MidiInput); changes.Add(_settings.MidiInput); }
        if (body["countIn"] is JsonNode ci) { _settings.CountIn = Math.Clamp((int)ci.GetValue<double>(), 0, 4); changes.Add(Loc.T("ui.countIn") + " " + _settings.CountIn); }
        if (body["latency"] is JsonNode la) { _settings.LatencyMs = Math.Clamp((int)la.GetValue<double>(), -500, 1000); changes.Add(Loc.T("ui.latency") + " " + _settings.LatencyMs); }
        if (body["metronome"] is JsonNode me) { _settings.Metronome = me.GetValue<bool>(); MetroBtn.IsChecked = _settings.Metronome; changes.Add(Loc.T(_settings.Metronome ? "msg.metronomeOn" : "msg.metronomeOff")); }
        if (body["metroSound"]?.ToString() is { } ms) { _settings.MetroSound = Player.PickMetroSound(ms); changes.Add(Loc.T("ui.metroSound") + " " + Loc.T("ui.metro." + _settings.MetroSound)); }
        if (body["metroVolume"] is JsonNode mv) { _settings.MetroVolume = Math.Clamp((int)mv.GetValue<double>(), 0, 100); changes.Add(Loc.T("ui.metroVolume") + " " + _settings.MetroVolume); }
        _settings.Save();
        return string.Join(", ", changes);
    }

    /// <summary>機器を番号（1始まり）か名前の一部で選ぶ。</summary>
    public static string PickDevice(List<string> list, string key)
    {
        if (int.TryParse(key, out int n) && n >= 1 && n <= list.Count) return list[n - 1];
        return list.FirstOrDefault(x => x.Contains(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new DawException(Loc.T("err.noDevice", key, list.Count == 0 ? "-" : string.Join(" / ", list)));
    }

    JsonObject DevicesJson() => new()
    {
        ["ok"] = true,
        ["audioInputs"] = new JsonArray([.. Devices.AudioInputs().Select(x => (JsonNode)x)]),
        ["midiInputs"] = new JsonArray([.. Devices.MidiInputs().Select(x => (JsonNode)x)]),
        ["audioInput"] = _settings.AudioInput, ["midiInput"] = _midi.Name,
        ["metronome"] = _settings.Metronome, ["metroSound"] = _settings.MetroSound, ["metroVolume"] = _settings.MetroVolume, ["countIn"] = _settings.CountIn, ["latency"] = _settings.LatencyMs,
    };
}
