using System.Globalization;
using System.IO;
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
    // 付点（1.5倍）と3連符（2/3）も、クリック1回で置けるように（2026-12-14 ゆか「３や６は使いませんか？」）
    // 付点（1.5倍）と3連符（2/3）も、クリック1回で置けるように（2026-12-14 ゆか「３や６は使いませんか？」「できないことがあるのは良くないです」）
    static readonly double[] Lengths = [4, 3, 2, 1.5, 1, 0.75, 0.5, 0.25, 0.125, 4.0 / 3, 2.0 / 3, 1.0 / 3, 1.0 / 6];
    static readonly string[] LengthKeys = ["len.whole", "len.dottedHalf", "len.half", "len.dottedQuarter", "len.quarter", "len.dottedEighth", "len.eighth", "len.sixteenth", "len.thirtySecond",
        "len.halfTriplet", "len.quarterTriplet", "len.eighthTriplet", "len.sixteenthTriplet"];
    const int QuarterIndex = 4;
    static readonly double[] Grids = [1, 0.5, 0.25, 0.125, 1.0 / 3, 1.0 / 6];
    static readonly string[] GridKeys = ["grid.4", "grid.8", "grid.16", "grid.32", "grid.8t", "grid.16t"];
    static readonly Brush UserBrush = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8));
    static readonly Brush ClaudeBrush = new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C));

    public Session Session { get; }
    readonly Player _player = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    readonly ApiServer _api;
    readonly bool _apiOn;
    bool _refreshing;
    string? _trackId;
    double _cursor;
    string _view = "arrange";
    MixerView _mixer = null!;
    readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    Project? _preview;

    public MainWindow(string path)
    {
        InitializeComponent();
        Session = File.Exists(path)
            ? Session.Open(path)
            : Session.Create(path, Path.GetFileName(path).Split('.')[0], 120, withTrack: true);
        Settings.AddRecent(Session.FilePath);
        SidePanel.Visibility = _settings.ShowHistory ? Visibility.Visible : Visibility.Collapsed;
        _trackId = Session.Project.Tracks.FirstOrDefault()?.Id;

        Roll.Session = Session;
        Roll.LengthPicked += Roll_LengthPicked;
        Roll.NoteMenuRequested += ShowNoteMenu;
        Roll.LoopRequested += (a, b) => SetLoop(true, a, b);
        Arrange.LoopRequested += (a, b) => SetLoop(true, a, b);
        Arrange.Session = Session;
        Headers.Session = Session;
        Velocity.Session = Session;
        Keys.Layout = Roll.Layout;
        Velocity.Layout = Roll.Layout;
        Headers.Layout = Arrange.Layout;

        foreach (var c in new TimelineControl[] { Roll, Arrange })
        {
            c.Error += ShowError;
            c.CursorRequested += SetCursor;
            c.MarkerAddRequested += AddMarkerAt;
            c.MarkerMenuRequested += ShowMarkerMenu;
            c.ChordEditRequested += EditChord;
            c.ChordMenuRequested += ShowChordMenu;
        }
        Velocity.Error += ShowError;
        Headers.Error += ShowError;
        Headers.TrackSelected += t => { _trackId = t.Id; RefreshAll(); };
        Headers.TrackMenuRequested += ShowTrackMenu;
        Arrange.ClipSelected += (t, _) => { if (t != null) { _trackId = t.Id; RefreshAll(); } };
        Arrange.ClipOpenRequested += (t, c) => { if (c.IsAudio) return; _trackId = t.Id; SetView("roll"); Reveal(c.Start); };
        Arrange.ClipMenuRequested += ShowClipMenu;
        ScoreSheet.BeatClicked += b => { if (!_player.IsPlaying) SetCursor(b); };

        _mixer = new MixerView(MixerPanel, this)
        {
            Apply = Apply,
            SelectTrack = id => { _trackId = id; RefreshAll(); },
            EditAutomation = EditAutomation,
            Preview = p => { _preview = p; if (_player.IsPlaying) _player.Refresh(p ?? CloneSong()); },
        };
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); if (_player.IsPlaying) _player.Refresh(_preview ?? CloneSong()); };
        // 再生中に曲を変えたら、少し待ってから鳴らし直す（ミキサーの変更をその場で聞ける）
        Session.Changed += () => { if (_player.IsPlaying) { _refreshTimer.Stop(); _refreshTimer.Start(); } };
        Session.Changed += RefreshAll;
        Loc.Changed += ApplyLanguage;
        _player.Stopped += () => Dispatcher.BeginInvoke(() => { if (IsRecording && !_player.IsPlaying) StatusText.Text = StopRecording(); UpdatePlayState(); });
        InitRecording();
        _timer.Tick += (_, _) => UpdatePlayhead();

        _api = new ApiServer(this);
        _apiOn = _api.Start();

        ApplyLanguage();
        // 前に閉じたときの画面とトラックから始める。初めて開く曲はピアノロールから（次にするのは音を置くことなので）
        // （2026-12-14 ゆか「音が入ってても、次にやる作業は音を置くところからですよね」「前回、開いていた画面から始まるべきじゃないですか？」）
        var last = Settings.GetLastView(Session.FilePath);
        if (last?.Track is { } lt && Session.Project.Tracks.Any(t => t.Id == lt)) _trackId = lt;
        SetView(last?.View is "arrange" or "roll" or "mixer" or "score" ? last.View : "roll");
        Closed += (_, _) => Settings.SetLastView(Session.FilePath, _view, _trackId);
        Loaded += (_, _) => RollScroll.ScrollToVerticalOffset(Roll.Layout.Y(79) - Roll.Layout.TopH);
        Closed += (_, _) => { _api.Stop(); _player.Dispose(); };
    }

    Track? SelectedTrack => Session.Project.Tracks.FirstOrDefault(t => t.Id == _trackId);

    // ---- 表示の更新 ----

    void ApplyLanguage()
    {
        _refreshing = true;
        FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        FontFamily = new FontFamily(Loc.UiFont);
        PlayBtn.Content = Loc.T("ui.play");
        StopBtn.Content = Loc.T("ui.stop");
        TempoLabel.Text = Loc.T("ui.tempo");
        TimeSigLabel.Text = Loc.T("ui.timeSig");
        KeyLabel.Text = Loc.T("ui.key");
        UndoBtn.ToolTip = Loc.T("ui.undo") + " (Ctrl+Z)";
        RedoBtn.ToolTip = Loc.T("ui.redo") + " (Ctrl+Y)";
        PosText.ToolTip = Loc.T("ui.positionTip");
        BuildMenu();
        ArrangeTab.Content = Loc.T("ui.viewArrange");
        RollTab.Content = Loc.T("ui.viewRoll");
        MixerTab.Content = Loc.T("ui.viewMixer");
        ScoreTab.Content = Loc.T("ui.viewScore");
        TrackLabel.Text = Loc.T("ui.track");
        AddTrackBtn.Content = Loc.T("ui.addTrack");
        InstrumentLabel.Text = Loc.T("ui.instrument");
        SoundBtn.Content = Loc.T("ui.soundEdit");
        SoundBtn.ToolTip = Loc.T("ui.soundEditTip");
        LengthLabel.Text = Loc.T("ui.noteLength");
        GridLabel.Text = Loc.T("ui.grid");
        QuantizeBtn.Content = Loc.T("ui.quantize");
        QuantizeBtn.ToolTip = Loc.T("ui.quantizeTip");
        ScaleCheck.Content = Loc.T("ui.showScale");
        ChordsToTrackBtn.Content = Loc.T("ui.chordsToTrack");
        ChordsToTrackBtn.ToolTip = Loc.T("ui.chordsToTrackTip");
        ZoomOutBtn.ToolTip = Loc.T("ui.zoomOut");
        ZoomInBtn.ToolTip = Loc.T("ui.zoomIn");
        HistoryLabel.Text = Loc.T("ui.history");
        VelocityLabel.Text = Loc.T("ui.velocity");
        ApiText.Text = Loc.T(_apiOn ? "ui.apiOn" : "ui.apiOff", ApiServer.Port);
        ApplyRecordLanguage();

        RefreshLengthItems(LengthCombo.SelectedIndex < 0 ? QuarterIndex : LengthCombo.SelectedIndex);
        int gi = GridCombo.SelectedIndex < 0 ? 2 : GridCombo.SelectedIndex;
        GridCombo.ItemsSource = GridKeys.Select(k => Loc.T(k)).ToList();
        GridCombo.SelectedIndex = gi;
        ScaleCheck.IsChecked = Roll.ShowScale;
        _refreshing = false;
        RefreshAll();
    }

    void RefreshAll()
    {
        _refreshing = true;
        var p = Session.Project;
        ShowLoop();
        Title = $"{p.Title} - {Loc.T("app.name")}";
        if (!TempoBox.IsKeyboardFocused) TempoBox.Text = Loc.N(p.Bpm);
        if (!TimeSigBox.IsKeyboardFocused) TimeSigBox.Text = $"{p.TimeSig[0]}/{p.TimeSig[1]}";
        if (!KeyBox.IsKeyboardFocused) KeyBox.Text = p.Key;

        if (p.Tracks.All(t => t.Id != _trackId)) _trackId = p.Tracks.FirstOrDefault()?.Id;
        TrackCombo.ItemsSource = p.Tracks.Select(t => t.Name).ToList();
        TrackCombo.SelectedIndex = p.Tracks.FindIndex(t => t.Id == _trackId);
        var sel = SelectedTrack;
        // 音色の一覧。sample・sf2 は、そのトラックに設定済みならファイル名・音色名を出す
        InstrumentCombo.ItemsSource = Synth.AllKinds.Select(k =>
            k is "sample" or "sf2" && sel?.Source?.Kind == k ? Synth.DisplayName(k + "Set") + (Synth.DisplayName(k + "Set").EndsWith('：') ? "" : " ") + Synth.TrackSoundName(new Track { Instrument = k, Source = sel.Source }) : Synth.DisplayName(k)).ToList();
        InstrumentCombo.SelectedIndex = sel == null ? -1 : Array.IndexOf(Synth.AllKinds, sel.Instrument);
        InstrumentCombo.IsEnabled = sel != null && !sel.IsAudio;
        SoundBtn.IsEnabled = sel != null && sel.Instrument != "drums" && !sel.IsAudio;
        LegendText.Text = Loc.T("ui.legend") + "\n" + Loc.T(_view == "mixer" ? "ui.hintMixer" : _view == "score" ? "ui.hintScore" : _view == "arrange" ? "ui.hintArrange" : sel?.IsDrums == true ? "ui.hintDrums" : "ui.hint");
        if (_view == "mixer") { _mixer.Build(p, _trackId); _mixer.Fit(MixerView.ActualHeight); }
        if (_view == "score") { ScoreSheet.Refresh(p, ScoreWidth); UpdateCursor(); }
        RefreshMenu();

        HistoryList.ItemsSource = Session.History.Reverse()
            .Select(e => new HistoryRow(
                Loc.T("ui.historyItem", Loc.T(e.By == "claude" ? "who.claude" : "who.user"), e.Text),
                e.By == "claude" ? ClaudeBrush : UserBrush))
            .ToList();
        UndoBtn.IsEnabled = Session.CanUndo;
        RedoBtn.IsEnabled = Session.CanRedo;

        double beats = Math.Max(64, p.CeilBar(Math.Max(p.LengthBeats, Math.Max(p.NotesEnd, _cursor))) + 16);
        var L = Roll.Layout;
        L.Beats = beats;
        bool drum = sel?.IsDrums == true;
        if (drum != L.Drum || drum)
        {
            L.Drum = drum;
            L.Rows = drum ? RollLayout.DrumRows(sel) : RollLayout.Range(24, 108);
            L.RowH = drum ? 22 : 14;
            KeysColumn.Width = new GridLength(drum ? 100 : 56);
        }
        Arrange.Layout.Beats = beats;
        if (Roll.TrackId != _trackId) Roll.Sel.Clear();
        Roll.TrackId = _trackId;
        Velocity.TrackId = _trackId;
        Headers.SelTrackId = _trackId;
        if (Arrange.SelClipId != null && !p.Tracks.Any(t => t.Clips.Any(c => c.Id == Arrange.SelClipId))) Arrange.SelClipId = null;
        Roll.Refresh();
        Arrange.Refresh();
        Keys.InvalidateMeasure(); Keys.InvalidateVisual();
        Velocity.InvalidateMeasure(); Velocity.InvalidateVisual();
        Headers.InvalidateMeasure(); Headers.InvalidateVisual();
        UpdateCursor();
        _refreshing = false;
    }

    void SetView(string view)
    {
        _view = view;
        Settings.SetLastView(Session.FilePath, view, _trackId);
        RefreshMenu();   // 編集のメニューは画面で変わる（ピアノロールは音、編曲画面はクリップ）
        ArrangeView.Visibility = view == "arrange" ? Visibility.Visible : Visibility.Collapsed;
        RollView.Visibility = view == "roll" ? Visibility.Visible : Visibility.Collapsed;
        MixerView.Visibility = view == "mixer" ? Visibility.Visible : Visibility.Collapsed;
        ScoreView.Visibility = view == "score" ? Visibility.Visible : Visibility.Collapsed;
        ScoreTab.IsChecked = view == "score";
        ArrangeTab.IsChecked = view == "arrange";
        RollTab.IsChecked = view == "roll";
        MixerTab.IsChecked = view == "mixer";
        // 2段目は、いまの画面で使う道具だけを出す
        ContextBar.Visibility = view is "mixer" or "score" ? Visibility.Collapsed : Visibility.Visible;
        RollTools.Visibility = view == "roll" ? Visibility.Visible : Visibility.Collapsed;
        RefreshAll();
    }

    void ShowError(string message) => StatusText.Text = message;

    void SetCursor(double beat)
    {
        _cursor = Math.Max(0, beat);
        UpdateCursor();
    }

    void UpdateCursor()
    {
        RollCursor.Margin = new Thickness(Roll.Layout.X(_cursor), 0, 0, 0);
        ArrCursor.Margin = new Thickness(Arrange.Layout.X(_cursor), 0, 0, 0);
        PosText.Text = Session.Project.FormatPos(_cursor);
        PlaceScoreLine(ScoreCursor, _cursor);
    }

    double ScoreWidth => Math.Max(320, ScoreView.ActualWidth - 20);

    void ScoreView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_view != "score") return;
        ScoreSheet.Resize(ScoreWidth);
        UpdateCursor();
    }

    /// <summary>楽譜の上に、カーソルや再生位置の線を置く。</summary>
    bool PlaceScoreLine(System.Windows.Shapes.Rectangle line, double beat)
    {
        if (_view != "score" || ScoreSheet.Layout?.Locate(beat) is not { } at) { if (line == ScoreCursor) line.Visibility = Visibility.Collapsed; return false; }
        line.Margin = new Thickness(at.X, at.Top, 0, 0);
        line.Height = at.Bottom - at.Top;
        line.Visibility = Visibility.Visible;
        return true;
    }

    /// <summary>その位置が見えるように横へスクロールする。</summary>
    void Reveal(double beat)
    {
        UpdateLayout();
        if (_view == "roll") RollScroll.ScrollToHorizontalOffset(Math.Max(0, Roll.Layout.X(beat) - 40));
        else ArrangeScroll.ScrollToHorizontalOffset(Math.Max(0, Arrange.Layout.X(beat) - 40));
    }

    void UpdatePlayState()
    {
        if (_player.IsPlaying) return;
        _timer.Stop();
        _mixer.UpdateMeters(null, -1);
        RollPlayhead.Visibility = Visibility.Collapsed;
        ArrPlayhead.Visibility = Visibility.Collapsed;
        ScorePlayhead.Visibility = Visibility.Collapsed;
    }

    void UpdatePlayhead()
    {
        if (!_player.IsPlaying) { UpdatePlayState(); return; }
        if (_view == "mixer") _mixer.UpdateMeters(_player.Meters, _player.MeterBlock);
        UpdateRecording();
        if (!_player.IsPlaying) return;
        double beat = _player.PositionBeat;
        double xr = Roll.Layout.X(beat), xa = Arrange.Layout.X(beat);
        RollPlayhead.Margin = new Thickness(xr, 0, 0, 0);
        ArrPlayhead.Margin = new Thickness(xa, 0, 0, 0);
        var (sv, x) = _view == "roll" ? (RollScroll, xr) : (ArrangeScroll, xa);
        if (x > sv.HorizontalOffset + sv.ViewportWidth - 30 || x < sv.HorizontalOffset) sv.ScrollToHorizontalOffset(Math.Max(0, x - 60));
        PosText.Text = Session.Project.FormatPos(beat);
        if (_view == "score" && PlaceScoreLine(ScorePlayhead, beat))
        {
            double y = ScorePlayhead.Margin.Top;
            if (y < ScoreView.VerticalOffset || y + ScorePlayhead.Height > ScoreView.VerticalOffset + ScoreView.ViewportHeight)
                ScoreView.ScrollToVerticalOffset(Math.Max(0, y - 40));
        }
    }

    // ---- 画面と Claude の両方から呼ぶ操作 ----

    public double Play(double? fromBeat = null)
    {
        if (IsRecording) return 0;
        double from = fromBeat ?? _cursor;
        // ループがオンなら、範囲の外からは範囲の頭から鳴らす（範囲の中なら、その位置から）
        if (_loopOn && (from < _loopStart - 1e-9 || from >= _loopEnd - 1e-9)) from = _loopStart;
        _player.Play(Session.Project, from, PlayOpts(false));
        if (_player.Warnings.Count > 0) StatusText.Text = Loc.T("msg.renderWarn", string.Join(" / ", _player.Warnings));
        RollPlayhead.Visibility = Visibility.Visible;
        ArrPlayhead.Visibility = Visibility.Visible;
        _timer.Start();
        return _player.DurationSec;
    }

    public void StopPlayback()
    {
        if (IsRecording) { StatusText.Text = StopRecording(); return; }
        _player.Stop();
        UpdatePlayState();
        UpdateCursor();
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
        UpdateLayout();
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
        Theme.SavePng(bmp, path);
    }

    /// <summary>Claude のコマンドからの依頼を処理する（画面のスレッドで呼ばれる）。</summary>
    /// <summary>
    /// 返事を返したあとにすること（別の曲を開くなど）。曲を開き直すと受け口を閉じるので、
    /// 先に開くと返事が届かず、頼んだ側は「届かなかった」と思ってしまう。ApiServer が返事のあとに呼ぶ。
    /// </summary>
    Action? _afterApi;
    public Action? TakeAfterApi() { var a = _afterApi; _afterApi = null; return a; }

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
                double? from = body["from"] is JsonNode f ? Pos(f) : null;
                return new JsonObject { ["ok"] = true, ["seconds"] = Math.Round(Play(from), 1) };
            }
            case "/stop": StopPlayback(); return Ok("");
            case "/record":
            {
                double? from = body["from"] is JsonNode f ? Pos(f) : null;
                return Ok(StartRecording(from, body["track"]?.ToString(), body["seconds"]?.GetValue<double>(), body["bars"]?.GetValue<double>()));
            }
            case "/record/stop": return Ok(IsRecording ? StopRecording() : _lastRecMessage ?? "");
            case "/metronome": return Ok(SetMetronome(body["on"]?.GetValue<bool>() ?? !_settings.Metronome));
            case "/devices": return DevicesJson();
            case "/open":
            {
                string file = body["path"]?.ToString() ?? throw new DawException(Loc.T("err.missing", "path"));
                ProjectIO.Load(file);
                _afterApi = () => OpenProject(file);
                return Ok(Loc.T("msg.opening", Path.GetFileName(file).Split('.')[0]));
            }
            case "/save-as":
            {
                string file = Session.SaveAs(body["dir"]?.ToString() ?? Session.DefaultDir, body["name"]?.ToString() ?? throw new DawException(Loc.T("err.missing", "name")));
                _afterApi = () => OpenProject(file);
                return Ok(Loc.T("cli.created", file));
            }
            case "/rec-settings": return Ok(SetRecordSettings(body));
            case "/status":
                return new JsonObject
                {
                    ["ok"] = true, ["playing"] = _player.IsPlaying,
                    ["position"] = Session.Project.FormatPos(_player.IsPlaying ? _player.PositionBeat : _cursor),
                    ["beat"] = Math.Round(_player.IsPlaying ? _player.PositionBeat : _cursor, 2),
                    ["error"] = _player.LastError, ["view"] = _view, ["track"] = SelectedTrack?.Name,
                    ["recording"] = IsRecording, ["lastRecording"] = _lastRecMessage, ["metronome"] = _settings.Metronome,
                    ["language"] = Loc.Lang,
                };
            case "/select": return Ok(SelectTrack(body["track"]?.ToString() ?? ""));
            case "/view":
            {
                string v = body["view"]?.ToString() ?? _view;
                if (v is not ("arrange" or "roll" or "mixer" or "score")) throw new DawException(Loc.T("cli.viewKind"));
                if (body["track"] is JsonNode tr) _trackId = Session.Project.FindTrack(tr.ToString()).Id;
                SetView(v);
                if (body["at"] is JsonNode at) Reveal(Pos(at));
                return Ok(Loc.T(v == "arrange" ? "ui.viewArrange" : v == "mixer" ? "ui.viewMixer" : v == "score" ? "ui.viewScore" : "ui.viewRoll"));
            }
            case "/cursor":
                SetCursor(body["at"] is JsonNode a ? Pos(a) : throw new DawException(Loc.T("err.missing", "at")));
                return Ok(Loc.T("ui.position", Session.Project.FormatPos(_cursor)));
            case "/language":
            {
                string code = body["language"]?.ToString() ?? "";
                if (!Loc.IsSupported(code)) throw new DawException(Loc.T("cli.languageUnknown", code, string.Join(" ", Loc.Languages.Select(l => l.Code))));
                Loc.SetLanguage(code);
                return Ok(Loc.Languages.First(l => l.Code == code).Name);
            }
            case "/screenshot":
                SaveScreenshot(body["path"]?.ToString() ?? throw new DawException(Loc.T("err.missing", "path")));
                return Ok("");
            default:
                throw new DawException(Loc.T("err.unknownOp", path));
        }
    }

    double Pos(JsonNode n) => n is JsonValue v && v.TryGetValue(out double d) ? d : Session.Project.ParsePos(n.ToString());

    static JsonObject Ok(string message) => new() { ["ok"] = true, ["message"] = message };

    // ---- 画面の操作 ----

    void Try(Action a)
    {
        try { a(); StatusText.Text = ""; }
        catch (DawException e) { StatusText.Text = e.Message; }
    }

    bool Apply(JsonObject op)
    {
        try { Session.Apply(op, "user"); StatusText.Text = ""; return true; }
        catch (DawException e) { StatusText.Text = e.Message; return false; }
    }

    string? Ask(string titleKey, string promptKey, string initial) => InputDialog.Show(this, Loc.T(titleKey), Loc.T(promptKey), initial);

    void Play_Click(object sender, RoutedEventArgs e) => Play();
    void Stop_Click(object sender, RoutedEventArgs e) => StopPlayback();
    void Undo_Click(object sender, RoutedEventArgs e) => Try(() => Session.Undo());
    void Redo_Click(object sender, RoutedEventArgs e) => Try(() => Session.Redo());
    void ArrangeTab_Click(object sender, RoutedEventArgs e) => SetView("arrange");
    void RollTab_Click(object sender, RoutedEventArgs e) => SetView("roll");
    void MixerTab_Click(object sender, RoutedEventArgs e) => SetView("mixer");
    void ScoreTab_Click(object sender, RoutedEventArgs e) => SetView("score");

    Project CloneSong()
    {
        var c = ProjectIO.FromJson(ProjectIO.ToJson(Session.Project));
        c.BaseDir = Session.Project.BaseDir;
        return c;
    }

    void AddTrack_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AddTrackBtn };
        void Add(JsonObject op)
        {
            if (!Apply(op)) return;
            _trackId = Session.Project.Tracks.LastOrDefault()?.Id;
            RefreshAll();
        }
        Item(menu, Loc.T("ui.addInstrumentTrack"), () => Add(new JsonObject { ["op"] = "addTrack" }));
        Item(menu, Loc.T("ui.addAudioTrack"), () => Add(new JsonObject { ["op"] = "addTrack", ["instrument"] = "audio", ["name"] = Loc.T("track.audio", Session.Project.Tracks.Count(t => t.IsAudio) + 1) }));
        Item(menu, Loc.T("ui.importAudio"), ImportAudio);
        menu.IsOpen = true;
    }

    void ImportAudio()
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("ui.fileAudio") + "|*.wav;*.mp3;*.aiff;*.aif;*.flac" };
        if (dlg.ShowDialog(this) != true) return;
        var op = new JsonObject { ["op"] = "addAudio", ["file"] = dlg.FileName, ["start"] = _cursor };
        if (SelectedTrack is { IsAudio: true } t) { op["track"] = t.Id; op["replace"] = true; }
        if (Apply(op)) RefreshAll();
    }

    void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    void TempoBox_Commit(object sender, RoutedEventArgs e)
    {
        if (double.TryParse(TempoBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double bpm) && Math.Abs(bpm - Session.Project.Bpm) > 0.001)
            Apply(new JsonObject { ["op"] = "setTempo", ["bpm"] = bpm });
        TempoBox.Text = Loc.N(Session.Project.Bpm);
    }

    void TimeSigBox_Commit(object sender, RoutedEventArgs e)
    {
        var p = Session.Project;
        string[] a = TimeSigBox.Text.Split('/');
        if (a.Length == 2 && int.TryParse(a[0], out int num) && int.TryParse(a[1], out int den) && (num != p.TimeSig[0] || den != p.TimeSig[1]))
            Apply(new JsonObject { ["op"] = "setTimeSig", ["bar"] = 1, ["num"] = num, ["den"] = den });
        TimeSigBox.Text = $"{Session.Project.TimeSig[0]}/{Session.Project.TimeSig[1]}";
    }

    void KeyBox_Commit(object sender, RoutedEventArgs e)
    {
        if (KeyBox.Text.Trim() != Session.Project.Key) Apply(new JsonObject { ["op"] = "setKey", ["key"] = KeyBox.Text.Trim() });
        KeyBox.Text = Session.Project.Key;
    }

    void TrackCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || TrackCombo.SelectedIndex < 0) return;
        _trackId = Session.Project.Tracks[TrackCombo.SelectedIndex].Id;
        RefreshAll();
    }

    void InstrumentCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || InstrumentCombo.SelectedIndex < 0 || SelectedTrack is not { } t) return;
        string kind = Synth.AllKinds[InstrumentCombo.SelectedIndex];
        bool done = kind switch
        {
            "sample" when t.Source?.Kind != "sample" => PickSample(t),
            "sf2" when t.Source?.Kind != "sf2" => PickSoundFont(t),
            _ => Apply(new JsonObject { ["op"] = "setTrack", ["track"] = t.Id, ["instrument"] = kind }),
        };
        if (!done) RefreshAll();   // やめたときは一覧を元に戻す
    }

    bool PickSample(Track t)
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("ui.fileAudio") + "|*.wav;*.mp3;*.aif;*.aiff;*.flac;*.m4a" };
        if (dlg.ShowDialog(this) != true) return false;
        return Apply(new JsonObject { ["op"] = "setSample", ["track"] = t.Id, ["file"] = dlg.FileName });
    }

    bool PickSoundFont(Track t)
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("ui.fileSf2") + "|*.sf2" };
        if (Directory.Exists(Session.SoundFontDir)) dlg.InitialDirectory = Session.SoundFontDir;
        if (dlg.ShowDialog(this) != true) return false;
        try
        {
            var op = SoundDialogs.SoundFontPreset(this, t, dlg.FileName, Session.BaseDir);
            return op != null && Apply(op);
        }
        catch (DawException ex) { StatusText.Text = ex.Message; return false; }
    }

    void SoundBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTrack is not { } t) return;
        try
        {
            JsonObject? op = t.Instrument switch
            {
                "sf2" => SoundDialogs.SoundFontPreset(this, t, Session.FindSoundFont(t.Source?.File ?? ""), Session.BaseDir),
                "sample" => SoundDialogs.Sample(this, t, Session.BaseDir),
                "drums" => null,
                _ => SoundDialogs.Synth(this, t, Session.BaseDir),
            };
            if (op != null) Apply(op);
        }
        catch (DawException ex) { StatusText.Text = ex.Message; }
    }

    /// <summary>一覧に無い長さ（音の右端を好きな所までドラッグしたときなど）。一覧の最後に「1.25拍」のように出す</summary>
    double? _customLength;

    void RefreshLengthItems(int select)
    {
        var items = LengthKeys.Select(k => Loc.T(k)).ToList();
        if (_customLength is { } c) items.Add(Loc.T("len.beats", Math.Round(c, 2).ToString(System.Globalization.CultureInfo.CurrentCulture)));
        _refreshingLength = true;
        LengthCombo.ItemsSource = items;
        LengthCombo.SelectedIndex = Math.Min(select, items.Count - 1);
        _refreshingLength = false;
    }
    bool _refreshingLength;

    /// <summary>ピアノロールで音に触ったとき：その長さを「音の長さ」の欄に出す</summary>
    void Roll_LengthPicked(double len)
    {
        int i = Array.FindIndex(Lengths, l => Math.Abs(l - len) < 1e-6);
        if (i >= 0) { _customLength = null; RefreshLengthItems(i); LengthCombo_Changed(LengthCombo, null!); return; }
        _customLength = len;
        RefreshLengthItems(LengthKeys.Length);
    }

    void LengthCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (LengthCombo.SelectedIndex < 0 || _refreshingLength) return;
        if (LengthCombo.SelectedIndex >= Lengths.Length) { if (_customLength is { } c) Roll.NewNoteLength = c; return; }
        if (_customLength != null) { _customLength = null; RefreshLengthItems(LengthCombo.SelectedIndex); }
        Roll.NewNoteLength = Lengths[LengthCombo.SelectedIndex];
        // 置く位置が音の長さの区切りに合うように、マス目が粗すぎるときや3連とふつうが食い違うときはマス目を合わせる
        double len = Lengths[LengthCombo.SelectedIndex];
        bool triplet = LengthKeys[LengthCombo.SelectedIndex].EndsWith("Triplet");
        int gi = Math.Max(0, GridCombo.SelectedIndex);
        bool fits = GridKeys[gi].EndsWith("t") == triplet && IsMultiple(len, Grids[gi]);
        if (!fits) GridCombo.SelectedIndex = Array.IndexOf(GridKeys, triplet ? (IsMultiple(len, 1.0 / 3) ? "grid.8t" : "grid.16t") : (IsMultiple(len, 0.25) ? "grid.16" : "grid.32"));
    }

    static bool IsMultiple(double len, double grid) => Math.Abs(len / grid - Math.Round(len / grid)) < 1e-6;

    void GridCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (GridCombo.SelectedIndex < 0) return;
        Roll.Grid = Grids[GridCombo.SelectedIndex];
        Roll.InvalidateVisual();
    }

    void ScaleCheck_Click(object sender, RoutedEventArgs e)
    {
        Roll.ShowScale = ScaleCheck.IsChecked == true;
        Roll.InvalidateVisual();
    }

    void Quantize_Click(object sender, RoutedEventArgs e)
    {
        if (_trackId != null) Apply(new JsonObject { ["op"] = "quantize", ["track"] = _trackId, ["grid"] = Roll.Grid });
    }

    void ChordsToTrack_Click(object sender, RoutedEventArgs e)
    {
        if (_trackId == null) return;
        var menu = new ContextMenu { PlacementTarget = ChordsToTrackBtn };
        foreach (string style in Chords.Styles)
            Item(menu, Loc.T("style." + style), () => Apply(new JsonObject
            {
                ["op"] = "chordsToTrack", ["track"] = _trackId, ["style"] = style, ["replace"] = true,
            }));
        Open(menu);
    }

    void Zoom(double factor)
    {
        if (_view == "roll") Roll.Layout.PxPerBeat = Math.Clamp(Roll.Layout.PxPerBeat * factor, 8, 200);
        else Arrange.Layout.PxPerBeat = Math.Clamp(Arrange.Layout.PxPerBeat * factor, 2, 80);
        RefreshAll();
    }

    void MixerView_SizeChanged(object sender, SizeChangedEventArgs e) => _mixer.Fit(MixerView.ViewportHeight > 0 ? MixerView.ViewportHeight : e.NewSize.Height);

    void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(1 / 1.25);
    void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(1.25);

    void SetLanguage(string code)
    {
        _settings.Language = code;
        _settings.Save();
        Loc.SetLanguage(code);
    }

    void RollScroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        KeysScroll.ScrollToVerticalOffset(e.VerticalOffset);
        VelocityScroll.ScrollToHorizontalOffset(e.HorizontalOffset);
        if (Math.Abs(Roll.Layout.StickyTop - e.VerticalOffset) > 0.1)
        {
            Roll.Layout.StickyTop = e.VerticalOffset;
            Roll.InvalidateVisual();
            Keys.InvalidateVisual();
        }
    }

    void ArrangeScroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        HeadersScroll.ScrollToVerticalOffset(e.VerticalOffset);
        if (Math.Abs(Arrange.Layout.StickyTop - e.VerticalOffset) > 0.1)
        {
            Arrange.Layout.StickyTop = e.VerticalOffset;
            Arrange.InvalidateVisual();
            Headers.InvalidateVisual();
        }
    }

    // ---- 右クリックのメニューと、名前を入れる窓 ----

    static void Item(ContextMenu menu, string header, Action action)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => action();
        menu.Items.Add(mi);
    }

    void Open(ContextMenu menu)
    {
        menu.FlowDirection = FlowDirection;
        menu.IsOpen = true;
    }

    /// <summary>音のメニュー：奏法・スラー・ペダル。</summary>
    void ShowNoteMenu(PlacedNote n)
    {
        var menu = new ContextMenu();
        void Check(string header, bool on, Action act)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = on };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }
        // 選んでいる音をダブルクリックしたときは、選んだ音すべてに付ける
        var ids = Roll.Sel.Contains(n.Note.Id) ? Roll.SelNotes().Select(x => x.Id).ToList() : [n.Note.Id];
        void Style(JsonObject o) { o["op"] = "setNoteStyle"; o["ids"] = new JsonArray(ids.Select(x => (JsonNode)x!).ToArray()); Apply(o); }
        Check(Loc.T("ui.artNone"), n.Note.Art == null, () => Style(new JsonObject { ["art"] = "none" }));
        foreach (var art in Note.Arts)
            Check(Loc.T("ui." + art), n.Note.Art == art, () => Style(new JsonObject { ["art"] = art }));
        menu.Items.Add(new Separator());
        Check(Loc.T("ui.slur"), n.Note.Slur, () => Style(new JsonObject { ["slur"] = !n.Note.Slur }));
        menu.Items.Add(new Separator());
        string tid = n.Track.Id;
        Item(menu, Loc.T("ui.pedalDown"), () => Apply(new JsonObject { ["op"] = "pedal", ["track"] = tid, ["down"] = n.Start }));
        if (n.Track.Pedal?.Any(r => r.Start < n.End - 1e-9 && n.End <= r.End + 1e-9) == true)
            Item(menu, Loc.T("ui.pedalUp"), () => Apply(new JsonObject { ["op"] = "pedal", ["track"] = tid, ["up"] = n.End }));
        Item(menu, Loc.T("ui.pedalBars"), () => Apply(new JsonObject { ["op"] = "pedal", ["track"] = tid, ["bars"] = true }));
        if (n.Track.Pedal is { Count: > 0 })
            Item(menu, Loc.T("ui.pedalClear"), () => Apply(new JsonObject { ["op"] = "pedal", ["track"] = tid, ["clear"] = true }));
        Open(menu);
    }

    // ---- ピアノロールで選んだ音のコピー・貼り付け・移調など ----
    record CopiedNote(int Pitch, double Start, double Length, int Velocity, string? Art, bool Slur);
    static List<CopiedNote> _copied = [];

    /// <summary>ピアノロールのキー操作。処理したら true。</summary>
    bool RollKey(KeyEventArgs e)
    {
        var mod = Keyboard.Modifiers;
        if (SelectedTrack is not { IsAudio: false } t) return false;
        var sel = Roll.SelNotes();
        if (mod == ModifierKeys.Control)
            switch (e.Key)
            {
                case Key.A: Roll.SelectAll(); return true;
                case Key.C: CopyNotes(); return true;
                case Key.X: if (CopyNotes()) DeleteSelectedNotes(); return true;
                case Key.V: PasteNotes(); return true;
            }
        if (sel.Count == 0) return false;
        if (mod == ModifierKeys.None && e.Key == Key.Escape) { Roll.ClearSel(); return true; }
        if (mod == ModifierKeys.None && e.Key == Key.Delete) { DeleteSelectedNotes(); return true; }
        if (mod is ModifierKeys.None or ModifierKeys.Shift && e.Key is Key.Up or Key.Down)
        {
            int d = (e.Key == Key.Up ? 1 : -1) * (mod == ModifierKeys.Shift ? 12 : 1);
            Apply(SelOp(t, "transpose", d));
            return true;
        }
        if (mod == ModifierKeys.None && e.Key is Key.Left or Key.Right)
        {
            double minStart = t.Sources().Where(n => Roll.Sel.Contains(n.Note.Id)).Select(n => n.Start).DefaultIfEmpty(0).Min();
            double d = e.Key == Key.Right ? Roll.Grid : -Math.Min(Roll.Grid, minStart);
            if (d != 0) Apply(SelOp(t, "shift", d));
            return true;
        }
        return false;
    }

    JsonObject SelOp(Track t, string key, double value) => new()
    {
        ["op"] = "updateNotes", ["track"] = t.Id, [key] = value,
        ["ids"] = new JsonArray(Roll.SelNotes().Select(n => (JsonNode)n.Id!).ToArray()),
    };

    bool CopyNotes()
    {
        if (SelectedTrack is not { } t) return false;
        var src = t.Sources().Where(n => Roll.Sel.Contains(n.Note.Id)).ToList();
        if (src.Count == 0) return false;
        double first = src.Min(n => n.Start);
        _copied = [.. src.Select(n => new CopiedNote(n.Pitch, n.Start - first, n.Length, n.Velocity, n.Note.Art, n.Note.Slur))];
        StatusText.Text = Loc.T("msg.notesCopied", _copied.Count);
        return true;
    }

    void DeleteSelectedNotes()
    {
        if (SelectedTrack is not { } t || Roll.SelNotes() is not { Count: > 0 } sel) return;
        Apply(new JsonObject { ["op"] = "removeNotes", ["track"] = t.Id, ["ids"] = new JsonArray(sel.Select(n => (JsonNode)n.Id!).ToArray()) });
        Roll.ClearSel();
    }

    /// <summary>コピーした音を、カーソルの位置から貼り付けて、貼り付けた音を選ぶ。</summary>
    void PasteNotes()
    {
        if (_copied.Count == 0 || SelectedTrack is not { IsAudio: false } t) return;
        var before = t.Clips.SelectMany(c => c.Notes).Select(n => n.Id).ToHashSet();
        var arr = new JsonArray();
        foreach (var c in _copied)
        {
            var n = new JsonObject { ["pitch"] = c.Pitch, ["start"] = _cursor + c.Start, ["length"] = c.Length, ["velocity"] = c.Velocity };
            if (c.Art != null) n["art"] = c.Art;
            if (c.Slur) n["slur"] = true;
            arr.Add(n);
        }
        if (!Apply(new JsonObject { ["op"] = "addNotes", ["track"] = t.Id, ["notes"] = arr })) return;
        Roll.Sel.Clear();
        foreach (var n in t.Clips.SelectMany(c => c.Notes)) if (!before.Contains(n.Id)) Roll.Sel.Add(n.Id);
        Roll.InvalidateVisual();
    }

    /// <summary>カーソルの小節に空の小節を入れる（insert）・カーソルの小節から消して詰める。</summary>
    void InsertOrRemoveBars(bool insert)
    {
        int bar = Session.Project.BarAt(_cursor).Bar;
        string? s = InputDialog.Show(this, Loc.T(insert ? "menu.insertBars" : "menu.removeBars"),
            Loc.T(insert ? "ui.insertBarsPrompt" : "ui.removeBarsPrompt", bar), "1");
        if (s == null) return;
        if (!int.TryParse(s.Trim(), out int count) || count < 1) { ShowError(Loc.T("err.barCount")); return; }
        Apply(new JsonObject { ["op"] = insert ? "insertBars" : "removeBars", ["bar"] = bar, ["count"] = count });
    }

    /// <summary>カーソルのある小節からテンポを変える（空にすると、その小節のテンポの変わり目を消す）。</summary>
    void ChangeTempoAtCursor()
    {
        var p = Session.Project;
        var bar = p.BarAt(_cursor);
        string current = Loc.N(new TempoMap(p).BpmAt(bar.Start));
        string? s = InputDialog.Show(this, Loc.T("menu.tempoChange"), Loc.T("ui.tempoChangePrompt", bar.Bar), current);
        if (s == null) return;
        s = s.Trim();
        if (s.Length == 0)
        {
            if (bar.Bar > 1 && p.Tempos.Any(t => Math.Abs(t.Beat - bar.Start) < 1e-6)) Apply(new JsonObject { ["op"] = "removeTempo", ["at"] = bar.Start });
            return;
        }
        if (!double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double bpm)) { ShowError(Loc.T("err.tempoRange")); return; }
        Apply(new JsonObject { ["op"] = "setTempo", ["bpm"] = bpm, ["at"] = bar.Start });
    }

    /// <summary>カーソルのある小節から拍子を変える（空にすると、その小節の拍子の変わり目を消す）。</summary>
    void ChangeTimeSigAtCursor()
    {
        var p = Session.Project;
        var bar = p.BarAt(_cursor);
        string? s = InputDialog.Show(this, Loc.T("menu.timeSigChange"), Loc.T("ui.timeSigChangePrompt", bar.Bar), $"{bar.Num}/{bar.Den}");
        if (s == null) return;
        s = s.Trim();
        if (s.Length == 0)
        {
            if (p.TimeSigs.Any(t => t.Bar == bar.Bar)) Apply(new JsonObject { ["op"] = "removeTimeSig", ["bar"] = bar.Bar });
            return;
        }
        string[] a = s.Split('/');
        if (a.Length != 2 || !int.TryParse(a[0].Trim(), out int num) || !int.TryParse(a[1].Trim(), out int den)) { ShowError(Loc.T("err.timeSig", s)); return; }
        Apply(new JsonObject { ["op"] = "setTimeSig", ["bar"] = bar.Bar, ["num"] = num, ["den"] = den });
    }

    void DuplicateTrack(Track t)
    {
        if (!Apply(new JsonObject { ["op"] = "duplicateTrack", ["track"] = t.Id })) return;
        int i = Session.Project.Tracks.FindIndex(x => x.Id == t.Id);
        if (i >= 0 && i + 1 < Session.Project.Tracks.Count) { _trackId = Session.Project.Tracks[i + 1].Id; RefreshAll(); }
    }

    // ---- 編曲画面で選んだクリップのコピー・貼り付け ----
    record CopiedClip(int Row, double Offset, string Json);
    static List<CopiedClip> _copiedClips = [];

    /// <summary>編曲画面のキー操作。処理したら true。</summary>
    bool ArrangeKey(KeyEventArgs e)
    {
        var mod = Keyboard.Modifiers;
        if (mod == ModifierKeys.Control)
            switch (e.Key)
            {
                case Key.A: Arrange.SelectAll(); return true;
                case Key.C: CopyClips(); return true;
                case Key.X: if (CopyClips()) DeleteSelectedClips(); return true;
                case Key.V: PasteClips(); return true;
            }
        if (Arrange.Sel.Count == 0) return false;
        if (mod == ModifierKeys.None && e.Key == Key.Escape) { Arrange.ClearSel(); return true; }
        if (mod == ModifierKeys.None && e.Key == Key.Delete) { DeleteSelectedClips(); return true; }
        return false;
    }

    bool CopyClips()
    {
        var sel = Arrange.SelClips();
        if (sel.Count == 0) return false;
        int top = sel.Min(x => x.Row);
        double first = sel.Min(x => x.Clip.Start);
        _copiedClips = [.. sel.Select(x => new CopiedClip(x.Row - top, x.Clip.Start - first, System.Text.Json.JsonSerializer.Serialize(x.Clip, ProjectIO.Options)))];
        StatusText.Text = Loc.T("msg.clipsCopied", _copiedClips.Count);
        return true;
    }

    void DeleteSelectedClips()
    {
        var ids = Arrange.SelClips().Select(x => (JsonNode)x.Clip.Id).ToArray();
        if (ids.Length == 0) return;
        Apply(new JsonObject { ["op"] = "removeClips", ["clips"] = new JsonArray(ids) });
        Arrange.ClearSel();
    }

    /// <summary>コピーしたクリップを、カーソルの位置・選んでいるトラックから貼り付けて、貼り付けたものを選ぶ。</summary>
    void PasteClips()
    {
        if (_copiedClips.Count == 0) return;
        var p = Session.Project;
        var track = SelectedTrack ?? p.Tracks.FirstOrDefault();
        if (track == null) return;
        var before = p.Tracks.SelectMany(t => t.Clips).Select(c => c.Id).ToHashSet();
        var items = new JsonArray();
        foreach (var c in _copiedClips)
            items.Add(new JsonObject { ["row"] = c.Row, ["offset"] = c.Offset, ["clip"] = JsonNode.Parse(c.Json) });
        if (!Apply(new JsonObject { ["op"] = "pasteClips", ["track"] = track.Id, ["start"] = _cursor, ["items"] = items })) return;
        Arrange.Sel.Clear();
        foreach (var c in Session.Project.Tracks.SelectMany(t => t.Clips)) if (!before.Contains(c.Id)) Arrange.Sel.Add(c.Id);
        Arrange.InvalidateVisual();
    }

    /// <summary>カーソルのある小節から調を変える（空にすると、その小節の転調を消す）。</summary>
    void ChangeKeyAtCursor()
    {
        var p = Session.Project;
        var bar = p.BarAt(_cursor).Bar;
        string current = p.KeyChanges.FirstOrDefault(k => k.Bar == bar)?.Key ?? p.KeyAt(_cursor);
        string? key = InputDialog.Show(this, Loc.T("menu.keyChange"), Loc.T("ui.keyChangePrompt", bar), current);
        if (key == null) return;
        key = key.Trim();
        if (key.Length == 0)
        {
            if (p.KeyChanges.Any(k => k.Bar == bar)) Apply(new JsonObject { ["op"] = "removeKey", ["bar"] = bar });
            return;
        }
        Apply(new JsonObject { ["op"] = "setKey", ["key"] = key, ["bar"] = bar });
    }

    void AddMarkerAt(double beat)
    {
        string? name = Ask("ui.markerTitle", "ui.markerPrompt", Loc.T("ui.markerDefault", Session.Project.Markers.Count + 1));
        if (!string.IsNullOrEmpty(name)) Apply(new JsonObject { ["op"] = "addMarker", ["name"] = name, ["start"] = beat });
    }

    void ShowMarkerMenu(Marker m)
    {
        var menu = new ContextMenu();
        Item(menu, Loc.T("ui.rename"), () =>
        {
            string? name = Ask("ui.markerTitle", "ui.markerPrompt", m.Name);
            if (!string.IsNullOrEmpty(name)) Apply(new JsonObject { ["op"] = "setMarker", ["marker"] = m.Id, ["name"] = name });
        });
        Item(menu, Loc.T("ui.moveToCursor"), () => Apply(new JsonObject { ["op"] = "setMarker", ["marker"] = m.Id, ["start"] = _cursor }));
        Item(menu, Loc.T("ui.delete"), () => Apply(new JsonObject { ["op"] = "removeMarker", ["marker"] = m.Id }));
        Open(menu);
    }

    void EditChord(double beat, ChordEvent? ch)
    {
        string? name = Ask("ui.chordTitle", "ui.chordPrompt", ch?.Name ?? "");
        if (name == null) return;
        if (name.Length == 0)
        {
            if (ch != null) Apply(new JsonObject { ["op"] = "removeChord", ["at"] = ch.Start });
            return;
        }
        var op = new JsonObject { ["op"] = "setChord", ["chord"] = name, ["start"] = ch?.Start ?? beat };
        if (ch != null) op["length"] = ch.Length;
        Apply(op);
    }

    void ShowChordMenu(ChordEvent ch)
    {
        var menu = new ContextMenu();
        Item(menu, Loc.T("ui.edit"), () => EditChord(ch.Start, ch));
        Item(menu, Loc.T("ui.delete"), () => Apply(new JsonObject { ["op"] = "removeChord", ["at"] = ch.Start }));
        Open(menu);
    }

    void ShowClipMenu(Track t, Clip c, double beat)
    {
        var menu = new ContextMenu();
        if (!c.IsAudio) Item(menu, Loc.T("ui.openInRoll"), () => { _trackId = t.Id; SetView("roll"); Reveal(c.Start); });
        Item(menu, Loc.T("ui.duplicate"), () => Apply(new JsonObject { ["op"] = "duplicateClip", ["clip"] = c.Id }));
        if (beat > c.Start && beat < c.End)
            Item(menu, Loc.T("ui.splitHere", Session.Project.FormatPos(beat)), () => Apply(new JsonObject { ["op"] = "splitClip", ["clip"] = c.Id, ["at"] = beat }));
        if (c.IsAudio)
        {
            Item(menu, Loc.T("ui.clipGain"), () =>
            {
                string? v = Ask("ui.clipGainTitle", "ui.clipGainPrompt", Loc.N(c.Gain));
                if (v != null && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double g))
                    Apply(new JsonObject { ["op"] = "setClip", ["clip"] = c.Id, ["gain"] = g });
            });
            Item(menu, Loc.T("ui.clipFade"), () =>
            {
                string? v = Ask("ui.clipFadeTitle", "ui.clipFadePrompt", $"{Loc.N(c.FadeIn)} {Loc.N(c.FadeOut)}");
                var parts = v?.Split([' ', ',', '/'], StringSplitOptions.RemoveEmptyEntries) ?? [];
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                if (parts.Length == 2 && double.TryParse(parts[0], ci, out double fi) && double.TryParse(parts[1], ci, out double fo))
                    Apply(new JsonObject { ["op"] = "setClip", ["clip"] = c.Id, ["fadeIn"] = fi, ["fadeOut"] = fo });
                else if (v != null) StatusText.Text = Loc.T("err.fadeFormat");
            });
        }
        else if (c.Loop > 0)
            Item(menu, Loc.T("ui.loopOff"), () => Apply(new JsonObject { ["op"] = "setClip", ["clip"] = c.Id, ["loop"] = 0 }));
        else
            Item(menu, Loc.T("ui.loopTwice"), () => Apply(new JsonObject { ["op"] = "setClip", ["clip"] = c.Id, ["repeat"] = 2 }));
        Item(menu, Loc.T("ui.rename"), () =>
        {
            string? name = Ask("ui.clipTitle", "ui.clipPrompt", c.Name);
            if (name != null) Apply(new JsonObject { ["op"] = "setClip", ["clip"] = c.Id, ["name"] = name });
        });
        Item(menu, Loc.T("ui.delete"), () => Apply(new JsonObject { ["op"] = "removeClip", ["clip"] = c.Id }));
        Open(menu);
    }

    void ShowTrackMenu(Track t)
    {
        int i = Session.Project.Tracks.IndexOf(t) + 1;
        var menu = new ContextMenu();
        Item(menu, Loc.T("ui.rename"), () =>
        {
            string? name = Ask("ui.trackTitle", "ui.trackPrompt", t.Name);
            if (!string.IsNullOrEmpty(name) && name != t.Name) Apply(new JsonObject { ["op"] = "setTrack", ["track"] = t.Id, ["name"] = name });
        });
        Item(menu, Loc.T("ui.automation"), () => EditAutomation(t.Id));
        Item(menu, Loc.T("menu.duplicateTrack"), () => DuplicateTrack(t));
        if (i > 1) Item(menu, Loc.T("ui.moveUp"), () => Apply(new JsonObject { ["op"] = "moveTrack", ["track"] = t.Id, ["index"] = i - 1 }));
        if (i < Session.Project.Tracks.Count) Item(menu, Loc.T("ui.moveDown"), () => Apply(new JsonObject { ["op"] = "moveTrack", ["track"] = t.Id, ["index"] = i + 1 }));
        Item(menu, Loc.T("ui.deleteTrack"), () =>
        {
            if (MessageBox.Show(this, Loc.T("ui.deleteTrackConfirm", t.Name), Loc.T("app.name"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                Apply(new JsonObject { ["op"] = "removeTrack", ["track"] = t.Id });
        });
        Open(menu);
    }

    void EditAutomation(string ownerId)
    {
        try
        {
            if (AutomationDialog.Show(this, Session.Project, ownerId, _cursor) is { } op) Apply(op);
        }
        catch (DawException ex) { StatusText.Text = ex.Message; }
    }

    // ---- 書き出し ----

    void ExportWav_Click(object sender, RoutedEventArgs e) =>
        Export(Loc.T("ui.fileWav") + "|*.wav", ".wav", path => WavWriter.Write(path, Synth.Render(Session.Project)));

    void ExportMidi_Click(object sender, RoutedEventArgs e) =>
        Export(Loc.T("ui.fileMidi") + "|*.mid", ".mid", path => MidiWriter.Write(path, Session.Project));

    void ExportScore_Click(object sender, RoutedEventArgs e) =>
        Export(Loc.T("ui.fileMusicXml") + "|*.musicxml", ".musicxml", path => MusicXmlWriter.Write(path, Session.Project));

    /// <summary>楽譜を印刷する。「Microsoft Print to PDF」を選べば PDF になる。</summary>
    void PrintScore()
    {
        var dlg = new System.Windows.Controls.PrintDialog();
        if (dlg.ShowDialog() != true) return;
        var size = new Size(dlg.PrintableAreaWidth, dlg.PrintableAreaHeight);
        var pages = ScoreLayout.Pages(Score.Build(Session.Project), size, 48);
        dlg.PrintDocument(new ScorePaginator(pages, size), Session.Project.Title);
        StatusText.Text = Loc.T("msg.scorePrinted", pages.Count);
    }

    void Export(string filter, string ext, Action<string> write)
    {
        Directory.CreateDirectory(Session.ExportDir);
        var dlg = new SaveFileDialog { Filter = filter, FileName = Session.Project.Title + ext, InitialDirectory = Session.ExportDir };
        if (dlg.ShowDialog(this) != true) return;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            write(dlg.FileName);
            StatusText.Text = Loc.T("msg.exported", dlg.FileName);
        }
        catch (Exception ex) when (ex is IOException or DawException or UnauthorizedAccessException) { StatusText.Text = ex.Message; }
        finally { Mouse.OverrideCursor = null; }
    }

    /// <summary>ループの範囲だけを WAV か MP3 で書き出す。</summary>
    void ExportLoopRange(string ext)
    {
        if (Session.Project.Loop is not { } lp) { ShowError(Loc.T("err.noLoopRange")); return; }
        var p = Session.Project;
        string name = $"{p.Title} {p.FormatPos(lp.Start)}-{p.FormatPos(lp.End)}".Replace(':', '_');
        Directory.CreateDirectory(Session.ExportDir);
        var dlg = new SaveFileDialog
        {
            Filter = Loc.T(ext == ".mp3" ? "ui.fileMp3" : "ui.fileWav") + "|*" + ext, FileName = name + ext, InitialDirectory = Session.ExportDir,
        };
        if (dlg.ShowDialog(this) != true) return;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            AudioWriter.Write(dlg.FileName, Synth.RenderRange(p, lp.Start, lp.End));
            StatusText.Text = Loc.T("msg.exportedRange", p.FormatPos(lp.Start), p.FormatPos(lp.End), dlg.FileName);
        }
        catch (Exception ex) when (ex is IOException or DawException or UnauthorizedAccessException) { StatusText.Text = ex.Message; }
        finally { Mouse.OverrideCursor = null; }
    }

    void ExportMp3() =>
        Export(Loc.T("ui.fileMp3") + "|*.mp3", ".mp3", path => AudioWriter.Write(path, Synth.Render(Session.Project)));

    /// <summary>トラックごとに WAV で書き出す。書き出しのフォルダの中に「曲名 トラック」のフォルダを作る。</summary>
    void ExportStems()
    {
        string dir = Path.Combine(Session.ExportDir, Session.Project.Title + " " + Loc.T("dir.stems"));
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var files = StemExport.Write(Session.Project, dir, ".wav");
            StatusText.Text = Loc.T("msg.stemsExported", files.Count, dir);
        }
        catch (Exception ex) when (ex is IOException or DawException or UnauthorizedAccessException) { StatusText.Text = ex.Message; }
        finally { Mouse.OverrideCursor = null; }
    }

    void ImportMidi()
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("ui.fileMidi") + "|*.mid;*.midi;*.smf" };
        if (dlg.ShowDialog(this) != true) return;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            if (Apply(new JsonObject { ["op"] = "importMidi", ["file"] = dlg.FileName, ["at"] = Session.Project.BarAt(_cursor).Start }))
            {
                _trackId = Session.Project.Tracks.LastOrDefault()?.Id;
                RefreshAll();
            }
        }
        finally { Mouse.OverrideCursor = null; }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Keyboard.FocusedElement is TextBox) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (MenuShortcut(e)) { e.Handled = true; return; }
        if (_view == "roll" && RollKey(e)) { e.Handled = true; return; }
        if (_view == "arrange" && ArrangeKey(e)) { e.Handled = true; return; }
        if (KeyboardNote(e, true)) { e.Handled = true; return; }
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            // Shift + Space：止めた所にカーソルを残して止める。次の再生はそこから続く（2026-12-19 ゆか「ショートカットを増やしたらどうですか？」）
            if (_player.IsPlaying && !IsRecording) { double at = _player.PositionBeat; StopPlayback(); SetCursor(at); }
            else if (IsRecording) StopPlayback();
            else Play();
            e.Handled = true;
        }
        else if (e.Key == Key.Space) { if (_player.IsPlaying || IsRecording) StopPlayback(); else Play(); e.Handled = true; }
        else if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.None) { Rec_Click(this, e); e.Handled = true; }
        else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.None) { SetLoop(!_loopOn); e.Handled = true; }
        else if (ctrl && e.Key == Key.Z) { Try(() => Session.Undo()); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y) { Try(() => Session.Redo()); e.Handled = true; }
        else if (e.Key == Key.Home)
        {
            // 再生中なら曲の頭から再生し直す（2026-12-19 ゆか「Home で曲の頭に戻ります。戻りません」。再生中は位置が動かなかった）
            SetCursor(0); Reveal(0);
            if (_player.IsPlaying && !IsRecording) Play(0);
            e.Handled = true;
        }
    }
}
