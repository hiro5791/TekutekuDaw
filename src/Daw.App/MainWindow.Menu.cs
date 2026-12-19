using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>メニューと、プロジェクトを作る・開く・別名で保存する。</summary>
public partial class MainWindow
{
    // ---- メニュー ----

    void BuildMenu()
    {
        MainMenu.Items.Clear();
        MenuItem Top(string key)
        {
            var m = new MenuItem { Header = Loc.T(key) };
            MainMenu.Items.Add(m);
            return m;
        }
        MenuItem Add(ItemsControl parent, string key, Action act, string? gesture = null, bool? check = null, bool enabled = true)
        {
            var m = new MenuItem { Header = Loc.T(key), InputGestureText = gesture ?? "", IsEnabled = enabled };
            if (check is bool c) { m.IsCheckable = true; m.IsChecked = c; }
            m.Click += (_, _) => Run(act);
            parent.Items.Add(m);
            return m;
        }
        void Sep(ItemsControl parent) => parent.Items.Add(new Separator());

        var file = Top("menu.file");
        Add(file, "menu.newProject", NewProject, "Ctrl+N");
        Add(file, "menu.open", OpenDialog, "Ctrl+O");
        var recent = new MenuItem { Header = Loc.T("menu.recent") };
        var list = Settings.Load().RecentExisting().Where(p => !p.Equals(Session.FilePath, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var p in list)
        {
            var m = new MenuItem { Header = Path.GetFileName(p).Split('.')[0], ToolTip = p };
            m.Click += (_, _) => OpenProject(p);
            recent.Items.Add(m);
        }
        recent.IsEnabled = list.Count > 0;
        file.Items.Add(recent);
        Add(file, "menu.saveAs", SaveAsDialog, "Ctrl+Shift+S");
        Add(file, "menu.openFolder", () => Process.Start("explorer.exe", $"\"{Session.BaseDir}\""));
        Sep(file);
        Add(file, "ui.importAudio", ImportAudio);
        Add(file, "menu.importMidi", ImportMidi);
        Sep(file);
        Add(file, "menu.exportWav", () => ExportWav_Click(this, new RoutedEventArgs()), "Ctrl+E");
        Add(file, "menu.exportMp3", ExportMp3);
        Add(file, "menu.exportStems", ExportStems);
        Add(file, "menu.exportLoopWav", () => ExportLoopRange(".wav"), enabled: Session.Project.Loop != null);
        Add(file, "menu.exportLoopMp3", () => ExportLoopRange(".mp3"), enabled: Session.Project.Loop != null);
        Add(file, "menu.exportMidi", () => ExportMidi_Click(this, new RoutedEventArgs()));
        Add(file, "menu.exportScore", () => ExportScore_Click(this, new RoutedEventArgs()));
        Add(file, "menu.printScore", PrintScore, "Ctrl+P");
        Sep(file);
        Add(file, "menu.exit", Close, "Alt+F4");

        var edit = Top("menu.edit");
        Add(edit, "ui.undo", () => Session.Undo(), "Ctrl+Z", enabled: Session.CanUndo);
        Add(edit, "ui.redo", () => Session.Redo(), "Ctrl+Y", enabled: Session.CanRedo);
        Sep(edit);
        // ピアノロールでは音、編曲画面ではクリップを選ぶ・写す。両方作っておき、開くたびにいまの画面のほうだけを出す
        bool roll = _view == "roll" && SelectedTrack is { IsAudio: false };
        var forRoll = new List<MenuItem>
        {
            Add(edit, "menu.selectAll", () => { SetView("roll"); Roll.SelectAll(); }, "Ctrl+A", enabled: roll),
            Add(edit, "menu.cut", () => { if (CopyNotes()) DeleteSelectedNotes(); }, "Ctrl+X", enabled: roll),
            Add(edit, "menu.copy", () => CopyNotes(), "Ctrl+C", enabled: roll),
            Add(edit, "menu.paste", PasteNotes, "Ctrl+V", enabled: roll),
        };
        var forArrange = new List<MenuItem>
        {
            Add(edit, "menu.selectAllClips", Arrange.SelectAll, "Ctrl+A"),
            Add(edit, "menu.cut", () => { if (CopyClips()) DeleteSelectedClips(); }, "Ctrl+X"),
            Add(edit, "menu.copy", () => CopyClips(), "Ctrl+C"),
            Add(edit, "menu.paste", PasteClips, "Ctrl+V"),
        };
        void ShowEditItems()
        {
            bool arr = _view == "arrange", r = _view == "roll" && SelectedTrack is { IsAudio: false };
            foreach (var m in forRoll) { m.Visibility = arr ? Visibility.Collapsed : Visibility.Visible; m.IsEnabled = r; }
            foreach (var m in forArrange) m.Visibility = arr ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowEditItems();
        edit.SubmenuOpened += (_, e) => { if (e.OriginalSource == edit) ShowEditItems(); };
        Sep(edit);
        Add(edit, "menu.insertBars", () => InsertOrRemoveBars(true));
        Add(edit, "menu.removeBars", () => InsertOrRemoveBars(false));
        Add(edit, "ui.quantize", () => Quantize_Click(this, new RoutedEventArgs()));
        Add(edit, "ui.chordsToTrack", () => ChordsToTrack_Click(this, new RoutedEventArgs()));
        Add(edit, "menu.tempoChange", ChangeTempoAtCursor);
        Add(edit, "menu.timeSigChange", ChangeTimeSigAtCursor);
        Add(edit, "menu.keyChange", ChangeKeyAtCursor);

        var track = Top("menu.track");
        Add(track, "ui.addInstrumentTrack", () => AddTrackOp(new JsonObject { ["op"] = "addTrack" }), "Ctrl+T");
        Add(track, "ui.addAudioTrack", () => AddTrackOp(new JsonObject { ["op"] = "addTrack", ["instrument"] = "audio", ["name"] = Loc.T("track.audio", Session.Project.Tracks.Count(t => t.IsAudio) + 1) }));
        Sep(track);
        var sel = SelectedTrack;
        Add(track, "menu.soundEdit", () => SoundBtn_Click(this, new RoutedEventArgs()), enabled: sel != null && !sel.IsAudio && sel.Instrument != "drums");
        Add(track, "ui.automation", () => { if (SelectedTrack is { } t) EditAutomation(t.Id); }, enabled: sel != null);
        Add(track, "ui.pedalBars", () => { if (SelectedTrack is { } t) Apply(new JsonObject { ["op"] = "pedal", ["track"] = t.Id, ["bars"] = true }); }, enabled: sel != null && !sel.IsAudio && !sel.IsDrums);
        Add(track, "ui.pedalClear", () => { if (SelectedTrack is { } t) Apply(new JsonObject { ["op"] = "pedal", ["track"] = t.Id, ["clear"] = true }); }, enabled: sel?.Pedal is { Count: > 0 });
        Add(track, "menu.duplicateTrack", () => { if (SelectedTrack is { } t) DuplicateTrack(t); }, "Ctrl+D", enabled: sel != null);
        Add(track, "menu.renameTrack", () => { if (SelectedTrack is { } t) RenameTrack(t); }, enabled: sel != null);
        Add(track, "ui.deleteTrack", () => { if (SelectedTrack is { } t) DeleteTrack(t); }, enabled: sel != null);

        var play = Top("menu.play");
        Add(play, "ui.play", () => { if (!_player.IsPlaying) Play(); }, "Space");
        Add(play, "ui.stop", StopPlayback);
        Add(play, "ui.loopTip", () => SetLoop(!_loopOn), "L", check: _loopOn);
        Sep(play);
        Add(play, "ui.metronomeTip", () => SetMetronome(!_settings.Metronome), check: _settings.Metronome);
        Add(play, "menu.metroSettings", ShowMetronomeSettings);

        var rec = Top("menu.record");
        Add(rec, "menu.recordStart", () => Rec_Click(this, new RoutedEventArgs()), "R");
        Add(rec, "ui.metronomeTip", () => SetMetronome(!_settings.Metronome), check: _settings.Metronome);
        Add(rec, "ui.keysTip", () => { KeysBtn.IsChecked = KeysBtn.IsChecked != true; Keys_Click(this, new RoutedEventArgs()); }, check: KeysBtn.IsChecked == true);
        Sep(rec);
        Add(rec, "ui.recSettings", () => RecSettings_Click(this, new RoutedEventArgs()));

        var view = Top("menu.view");
        Add(view, "ui.viewArrange", () => SetView("arrange"), "Ctrl+1", check: _view == "arrange");
        Add(view, "ui.viewRoll", () => SetView("roll"), "Ctrl+2", check: _view == "roll");
        Add(view, "ui.viewMixer", () => SetView("mixer"), "Ctrl+3", check: _view == "mixer");
        Add(view, "ui.viewScore", () => SetView("score"), "Ctrl+4", check: _view == "score");
        Sep(view);
        Add(view, "ui.zoomIn", () => Zoom(1.25), "Ctrl++");
        Add(view, "ui.zoomOut", () => Zoom(1 / 1.25), "Ctrl+-");
        Sep(view);
        Add(view, "menu.showHistory", ToggleHistory, check: _settings.ShowHistory);

        var set = Top("menu.settings");
        var lang = new MenuItem { Header = Loc.T("ui.language") };
        foreach (var l in Loc.Languages)
        {
            var m = new MenuItem { Header = l.Name, IsCheckable = true, IsChecked = l.Code == Loc.Lang };
            m.Click += (_, _) => SetLanguage(l.Code);
            lang.Items.Add(m);
        }
        set.Items.Add(lang);
        Add(set, "menu.metroSettings", ShowMetronomeSettings);
        Add(set, "ui.recSettings", () => RecSettings_Click(this, new RoutedEventArgs()));

        var help = Top("menu.help");
        string? manual = FindManual();
        Add(help, "menu.manual", () => Process.Start(new ProcessStartInfo(manual!) { UseShellExecute = true }), "F1", enabled: manual != null);
        Add(help, "menu.support", ShowSupportDialog, enabled: SupportLinks.Available.Count > 0);
        Add(help, "menu.about", () => MessageBox.Show(this, Loc.T("menu.aboutText", typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? ""), Loc.T("app.name")));
    }

    /// <summary>
    /// 開発を支援する：寄付を受け付けるサービスを並べ、押したサービスのページをブラウザで開く（HexEditor にならう）。
    /// アプリはページを開くだけで、支払いの情報は扱わない。開けなければ URL をクリップボードに写して知らせる。
    /// </summary>
    void ShowSupportDialog()
    {
        var body = new StackPanel { Margin = new Thickness(20), MaxWidth = 460 };
        body.Children.Add(new TextBlock { Text = Loc.T("support.body"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var dialog = new Window
        {
            Title = Loc.T("support.title"),
            Content = body,
            Owner = this,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        Uri? chosen = null;
        foreach (var link in SupportLinks.Available)
        {
            var b = new Button { Content = link.Name, MinWidth = 240, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 6), ToolTip = link.Url.AbsoluteUri };
            b.Click += (_, _) => { chosen = link.Url; dialog.Close(); };
            body.Children.Add(b);
        }
        var close = new Button { Content = Loc.T("support.close"), IsCancel = true, MinWidth = 90, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => dialog.Close();
        body.Children.Add(close);
        dialog.ShowDialog();
        if (chosen is null) return;
        try { Process.Start(new ProcessStartInfo(chosen.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Clipboard.SetText(chosen.AbsoluteUri);
            StatusText.Text = Loc.T("support.urlCopied");
        }
    }

    /// <summary>いまの状態（選んでいるトラック、元に戻せるか）に合わせて作り直す。開いている途中は触らない。</summary>
    void RefreshMenu()
    {
        if (MainMenu.Items.OfType<MenuItem>().Any(m => m.IsSubmenuOpen)) return;
        BuildMenu();
    }

    void Run(Action act)
    {
        try { act(); }
        catch (DawException e) { StatusText.Text = e.Message; }
        catch (IOException e) { StatusText.Text = e.Message; }
    }

    void AddTrackOp(JsonObject op)
    {
        if (!Apply(op)) return;
        _trackId = Session.Project.Tracks.LastOrDefault()?.Id;
        RefreshAll();
    }

    void RenameTrack(Track t)
    {
        string? name = Ask("ui.trackTitle", "ui.trackPrompt", t.Name);
        if (!string.IsNullOrEmpty(name) && name != t.Name) Apply(new JsonObject { ["op"] = "setTrack", ["track"] = t.Id, ["name"] = name });
    }

    void DeleteTrack(Track t)
    {
        if (MessageBox.Show(this, Loc.T("ui.deleteTrackConfirm", t.Name), Loc.T("app.name"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            Apply(new JsonObject { ["op"] = "removeTrack", ["track"] = t.Id });
    }

    void ToggleHistory()
    {
        _settings.ShowHistory = !_settings.ShowHistory;
        _settings.Save();
        SidePanel.Visibility = _settings.ShowHistory ? Visibility.Visible : Visibility.Collapsed;
        BuildMenu();
    }

    /// <summary>
    /// マニュアル：配布版はアプリの隣の manual\言語\index.html（その言語が無ければ英語）。
    /// 開発中はリポジトリの docs\manual\言語\README.md を探す。
    /// </summary>
    static string? FindManual()
    {
        string[] langs = [Loc.Lang, "en"];
        foreach (string lang in langs)
        {
            string html = Path.Combine(AppContext.BaseDirectory, "manual", lang, "index.html");
            if (File.Exists(html)) return html;
        }
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            foreach (string lang in langs)
            {
                string f = Path.Combine(d.FullName, "docs", "manual", lang, "README.md");
                if (File.Exists(f)) return f;
            }
        return null;
    }

    /// <summary>メニューのショートカット。処理したら true。</summary>
    bool MenuShortcut(KeyEventArgs e)
    {
        var mod = Keyboard.Modifiers;
        if (mod == ModifierKeys.Control)
            switch (e.Key)
            {
                case Key.N: Run(NewProject); return true;
                case Key.O: Run(OpenDialog); return true;
                case Key.S: StatusText.Text = Loc.T("msg.autoSaved"); return true;
                case Key.E: ExportWav_Click(this, e); return true;
                case Key.T: Run(() => AddTrackOp(new JsonObject { ["op"] = "addTrack" })); return true;
                case Key.D: if (SelectedTrack is { } dt) Run(() => DuplicateTrack(dt)); return true;
                case Key.D1: SetView("arrange"); return true;
                case Key.D2: SetView("roll"); return true;
                case Key.D3: SetView("mixer"); return true;
                case Key.D4: SetView("score"); return true;
                case Key.P: Run(PrintScore); return true;
                case Key.OemPlus or Key.Add: Zoom(1.25); return true;
                case Key.OemMinus or Key.Subtract: Zoom(1 / 1.25); return true;
            }
        if (mod == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S) { Run(SaveAsDialog); return true; }
        if (mod == ModifierKeys.None && e.Key == Key.F1 && FindManual() is { } f) { Process.Start(new ProcessStartInfo(f) { UseShellExecute = true }); return true; }
        return false;
    }

    // ---- プロジェクト ----

    void NewProject()
    {
        if (ProjectDialog.Show(this, ProjectDialog.Mode.New, Loc.T("app.newSongName")) is not { } r) return;
        var s = Session.CreateProject(r.Dir, r.Name, r.Bpm, withTrack: true);
        OpenProject(s.FilePath);
    }

    void OpenDialog()
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("ui.fileProject") + "|" + Session.FileFilter, InitialDirectory = Directory.Exists(Session.DefaultDir) ? Session.DefaultDir : "" };
        if (dlg.ShowDialog(this) == true) OpenProject(dlg.FileName);
    }

    void SaveAsDialog()
    {
        if (ProjectDialog.Show(this, ProjectDialog.Mode.SaveAs, Session.Name + " " + Loc.T("app.copySuffix")) is not { } r) return;
        OpenProject(Session.SaveAs(r.Dir, r.Name));
    }

    /// <summary>別のプロジェクトを開く（この窓を閉じて、新しい窓で開く）。</summary>
    public void OpenProject(string path)
    {
        path = Path.GetFullPath(path);
        if (path.Equals(Session.FilePath, StringComparison.OrdinalIgnoreCase)) { BringToFront(this); return; }
        try { ProjectIO.Load(path); }   // 開けるか先に確かめる
        catch (Exception e) when (e is IOException or JsonException or DawException or UnauthorizedAccessException)
        {
            StatusText.Text = Loc.T("err.openFailed", path, e.Message);
            return;
        }
        if (IsRecording) StopRecording();
        _player.Stop();
        _api.Stop();
        _midi.Close();
        var w = new MainWindow(path);
        Application.Current.MainWindow = w;
        w.Show();
        Close();
        BringToFront(w);
    }

    /// <summary>エクスプローラーで曲をダブルクリックしたときなど、外から開いたときに窓を前に出す。</summary>
    static void BringToFront(Window w)
    {
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }
}
