using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

public record HistoryRow(string Text, Brush Brush);

public partial class MainWindow : Window
{
    static readonly double[] Lengths = [4, 2, 1, 0.5, 0.25];
    static readonly string[] LengthKeys = ["len.whole", "len.half", "len.quarter", "len.eighth", "len.sixteenth"];
    static readonly Brush UserBrush = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8));
    static readonly Brush ClaudeBrush = new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C));

    public Session Session { get; }
    readonly Player _player = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    readonly ApiServer _api;
    readonly bool _apiOn;
    bool _refreshing;
    string? _trackId;

    public MainWindow(string path)
    {
        InitializeComponent();
        Session = File.Exists(path)
            ? Session.Open(path)
            : Session.Create(path, Path.GetFileName(path).Split('.')[0], 120, withTrack: true);
        _trackId = Session.Project.Tracks.FirstOrDefault()?.Id;

        Roll.Session = Session;
        Roll.Error += msg => StatusText.Text = msg;
        Keys.Layout = Roll.Layout;

        Session.Changed += RefreshAll;
        Loc.Changed += ApplyLanguage;
        _player.Stopped += () => Dispatcher.BeginInvoke(UpdatePlayState);
        _timer.Tick += (_, _) => UpdatePlayhead();

        _api = new ApiServer(this);
        _apiOn = _api.Start();

        ApplyLanguage();
        Loaded += (_, _) => RollScroll.ScrollToVerticalOffset(Roll.Layout.Y(79));
        Closed += (_, _) => { _api.Stop(); _player.Dispose(); };
    }

    // ---- 表示の更新 ----

    void ApplyLanguage()
    {
        _refreshing = true;
        FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        PlayBtn.Content = Loc.T("ui.play");
        StopBtn.Content = Loc.T("ui.stop");
        TempoLabel.Text = Loc.T("ui.tempo");
        TrackLabel.Text = Loc.T("ui.track");
        AddTrackBtn.Content = Loc.T("ui.addTrack");
        InstrumentLabel.Text = Loc.T("ui.instrument");
        LengthLabel.Text = Loc.T("ui.noteLength");
        UndoBtn.Content = Loc.T("ui.undo");
        RedoBtn.Content = Loc.T("ui.redo");
        WavBtn.Content = Loc.T("ui.exportWav");
        MidiBtn.Content = Loc.T("ui.exportMidi");
        LanguageLabel.Text = Loc.T("ui.language");
        HistoryLabel.Text = Loc.T("ui.history");
        LegendText.Text = Loc.T("ui.legend") + "\n" + Loc.T("ui.hint");
        ApiText.Text = Loc.T(_apiOn ? "ui.apiOn" : "ui.apiOff", ApiServer.Port);

        int li = LengthCombo.SelectedIndex < 0 ? 2 : LengthCombo.SelectedIndex;
        LengthCombo.ItemsSource = LengthKeys.Select(k => Loc.T(k)).ToList();
        LengthCombo.SelectedIndex = li;
        InstrumentCombo.ItemsSource = Synth.Instruments.Select(Synth.DisplayName).ToList();
        LanguageCombo.ItemsSource = Loc.Languages.Select(l => l.Name).ToList();
        LanguageCombo.SelectedIndex = Array.FindIndex(Loc.Languages, l => l.Code == Loc.Lang);
        _refreshing = false;
        RefreshAll();
    }

    void RefreshAll()
    {
        _refreshing = true;
        var p = Session.Project;
        Title = $"{p.Title} - {Loc.T("app.name")}";
        if (!TempoBox.IsKeyboardFocused) TempoBox.Text = Loc.N(p.Bpm);

        if (p.Tracks.All(t => t.Id != _trackId)) _trackId = p.Tracks.FirstOrDefault()?.Id;
        TrackCombo.ItemsSource = p.Tracks.Select(t => t.Name).ToList();
        TrackCombo.SelectedIndex = p.Tracks.FindIndex(t => t.Id == _trackId);
        var sel = p.Tracks.FirstOrDefault(t => t.Id == _trackId);
        InstrumentCombo.SelectedIndex = sel == null ? -1 : Array.IndexOf(Synth.Instruments, sel.Instrument);
        InstrumentCombo.IsEnabled = sel != null;

        HistoryList.ItemsSource = Session.History.Reverse()
            .Select(e => new HistoryRow(
                Loc.T("ui.historyItem", Loc.T(e.By == "claude" ? "who.claude" : "who.user"), e.Text),
                e.By == "claude" ? ClaudeBrush : UserBrush))
            .ToList();
        UndoBtn.IsEnabled = Session.CanUndo;
        RedoBtn.IsEnabled = Session.CanRedo;

        Roll.TrackId = _trackId;
        Roll.Refresh();
        _refreshing = false;
    }

    void UpdatePlayState()
    {
        if (_player.IsPlaying) return;
        _timer.Stop();
        Playhead.Visibility = Visibility.Collapsed;
    }

    void UpdatePlayhead()
    {
        if (!_player.IsPlaying) { UpdatePlayState(); return; }
        Playhead.Margin = new Thickness(Roll.Layout.X(_player.PositionBeat), 0, 0, 0);
    }

    // ---- 画面と Claude の両方から呼ぶ操作 ----

    public double Play(double fromBeat = 0)
    {
        _player.Play(Session.Project, fromBeat);
        Playhead.Visibility = Visibility.Visible;
        _timer.Start();
        return _player.DurationSec;
    }

    public void StopPlayback()
    {
        _player.Stop();
        UpdatePlayState();
    }

    public string SelectTrack(string key)
    {
        var t = Session.Project.FindTrack(key);
        _trackId = t.Id;
        RefreshAll();
        return Loc.T("cli.selected", t.Name);
    }

    public void SaveScreenshot(string path)
    {
        var root = (FrameworkElement)Content;
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            // 右から左の言語では画面全体が鏡像で組まれているので、写すときに左右を戻す
            if (FlowDirection == FlowDirection.RightToLeft) dc.PushTransform(new ScaleTransform(-1, 1, root.ActualWidth / 2, 0));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(dv);
        PianoRollPainter.SavePng(bmp, path);
    }

    /// <summary>Claude のコマンドからの依頼を処理する（画面のスレッドで呼ばれる）。</summary>
    public JsonObject HandleApi(string path, JsonObject body)
    {
        switch (path)
        {
            case "/ping":
                return new JsonObject { ["ok"] = true, ["app"] = "tekuteku-daw", ["project"] = Session.FilePath };
            case "/state":
                return new JsonObject { ["ok"] = true, ["project"] = JsonNode.Parse(ProjectIO.ToJson(Session.Project, false)) };
            case "/op":
            {
                string by = body["by"]?.ToString() ?? "claude";
                body.Remove("by");
                return Ok(Session.Apply(body, by));
            }
            case "/undo": return Ok(Session.Undo());
            case "/redo": return Ok(Session.Redo());
            case "/play":
            {
                double from = body["from"] is JsonValue v && v.TryGetValue(out double d) ? d : 0;
                return new JsonObject { ["ok"] = true, ["seconds"] = Math.Round(Play(from), 1) };
            }
            case "/status":
                return new JsonObject
                {
                    ["ok"] = true, ["playing"] = _player.IsPlaying, ["beat"] = Math.Round(_player.PositionBeat, 2),
                    ["error"] = _player.LastError, ["track"] = Session.Project.Tracks.FirstOrDefault(t => t.Id == _trackId)?.Name,
                    ["language"] = Loc.Lang,
                };
            case "/language":
            {
                string code = body["language"]?.ToString() ?? "";
                if (!Loc.IsSupported(code)) throw new DawException(Loc.T("cli.languageUnknown", code, string.Join(" ", Loc.Languages.Select(l => l.Code))));
                Loc.SetLanguage(code);
                return Ok(Loc.Languages.First(l => l.Code == code).Name);
            }
            case "/stop": StopPlayback(); return Ok("");
            case "/select": return Ok(SelectTrack(body["track"]?.ToString() ?? ""));
            case "/screenshot":
                SaveScreenshot(body["path"]?.ToString() ?? throw new DawException(Loc.T("err.missing", "path")));
                return Ok("");
            default:
                throw new DawException(Loc.T("err.unknownOp", path));
        }
    }

    static JsonObject Ok(string message) => new() { ["ok"] = true, ["message"] = message };

    // ---- 画面の操作 ----

    void Try(Action a)
    {
        try { a(); StatusText.Text = ""; }
        catch (DawException e) { StatusText.Text = e.Message; }
    }

    void Apply(JsonObject op) => Try(() => Session.Apply(op, "user"));

    void Play_Click(object sender, RoutedEventArgs e) => Play();
    void Stop_Click(object sender, RoutedEventArgs e) => StopPlayback();
    void Undo_Click(object sender, RoutedEventArgs e) => Try(() => Session.Undo());
    void Redo_Click(object sender, RoutedEventArgs e) => Try(() => Session.Redo());
    void AddTrack_Click(object sender, RoutedEventArgs e)
    {
        Apply(new JsonObject { ["op"] = "addTrack" });
        _trackId = Session.Project.Tracks.LastOrDefault()?.Id;
        RefreshAll();
    }

    void TempoBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { TempoBox_Commit(sender, e); Keyboard.ClearFocus(); e.Handled = true; }
    }

    void TempoBox_Commit(object sender, RoutedEventArgs e)
    {
        if (double.TryParse(TempoBox.Text, System.Globalization.CultureInfo.InvariantCulture, out double bpm))
        {
            if (Math.Abs(bpm - Session.Project.Bpm) > 0.001) Apply(new JsonObject { ["op"] = "setTempo", ["bpm"] = bpm });
        }
        TempoBox.Text = Loc.N(Session.Project.Bpm);
    }

    void TrackCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || TrackCombo.SelectedIndex < 0) return;
        _trackId = Session.Project.Tracks[TrackCombo.SelectedIndex].Id;
        RefreshAll();
    }

    void InstrumentCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || InstrumentCombo.SelectedIndex < 0 || _trackId == null) return;
        Apply(new JsonObject { ["op"] = "setTrack", ["track"] = _trackId, ["instrument"] = Synth.Instruments[InstrumentCombo.SelectedIndex] });
    }

    void LengthCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (LengthCombo.SelectedIndex >= 0) Roll.NewNoteLength = Lengths[LengthCombo.SelectedIndex];
    }

    void LanguageCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || LanguageCombo.SelectedIndex < 0) return;
        string code = Loc.Languages[LanguageCombo.SelectedIndex].Code;
        new Settings { Language = code }.Save();
        Loc.SetLanguage(code);
    }

    void RollScroll_Changed(object sender, ScrollChangedEventArgs e) => KeysScroll.ScrollToVerticalOffset(e.VerticalOffset);

    void ExportWav_Click(object sender, RoutedEventArgs e) =>
        Export(Loc.T("ui.fileWav") + "|*.wav", ".wav", path => WavWriter.Write(path, Synth.Render(Session.Project)));

    void ExportMidi_Click(object sender, RoutedEventArgs e) =>
        Export(Loc.T("ui.fileMidi") + "|*.mid", ".mid", path => MidiWriter.Write(path, Session.Project));

    void Export(string filter, string ext, Action<string> write)
    {
        var dlg = new SaveFileDialog { Filter = filter, FileName = Session.Project.Title + ext };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            write(dlg.FileName);
            StatusText.Text = Loc.T("msg.exported", dlg.FileName);
        }
        catch (IOException ex) { StatusText.Text = ex.Message; }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (TempoBox.IsKeyboardFocused) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.Space) { if (_player.IsPlaying) StopPlayback(); else Play(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Z) { Try(() => Session.Undo()); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y) { Try(() => Session.Redo()); e.Handled = true; }
    }
}
