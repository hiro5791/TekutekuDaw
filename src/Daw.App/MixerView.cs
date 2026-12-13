using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>
/// ミキサー画面。トラック・バス・マスターを縦の帯（チャンネル）で並べる。
/// 変更はすべて操作（JSON）にして Apply に渡すので、コマンドと同じ履歴に残る。
/// </summary>
public sealed class MixerView(StackPanel root, Window owner)
{
    public Func<JsonObject, bool> Apply = _ => false;
    public Action<string> SelectTrack = _ => { };
    public Action<string> EditAutomation = _ => { };
    /// <summary>曲を変えずに試しに鳴らす（エフェクトの窓で値を動かしているあいだ）</summary>
    public Action<Project?> Preview = _ => { };

    const double StripW = 126, FaderH = 170, OtherH = 360;
    readonly List<Grid> _faders = [];
    double _faderH = FaderH;

    /// <summary>窓の高さに合わせてフェーダーを伸ばす（下に空きを作らない）。</summary>
    public void Fit(double viewportHeight)
    {
        _faderH = Math.Clamp(viewportHeight - OtherH, FaderH, 480);
        foreach (var g in _faders) g.Height = _faderH;
    }
    static readonly Brush StripBg = new SolidColorBrush(Color.FromRgb(0xF7, 0xF8, 0xFA));
    static readonly Brush BusBg = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF7));
    static readonly Brush MasterBg = new SolidColorBrush(Color.FromRgb(0xE8, 0xEC, 0xF1));
    static readonly Brush Line = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE0));
    static readonly Brush Gray = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
    static readonly Brush FxBg = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
    static readonly Brush FxOff = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));
    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
    static readonly Brush Yellow = new SolidColorBrush(Color.FromRgb(0xEA, 0xB3, 0x08));
    static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));

    readonly Dictionary<string, (Rectangle L, Rectangle R)> _meters = [];
    readonly Dictionary<string, (double L, double R)> _shown = [];
    Project _p = null!;
    bool _building;

    public void Build(Project p, string? selectedTrack)
    {
        _p = p;
        _building = true;
        root.Children.Clear();
        _meters.Clear();
        _faders.Clear();
        for (int i = 0; i < p.Tracks.Count; i++)
        {
            var t = p.Tracks[i];
            root.Children.Add(Strip(t.Id, t.Name, Synth.TrackSoundName(t), Theme.TrackBrush(i), t.Id == selectedTrack ? new SolidColorBrush(Color.FromRgb(0xE0, 0xEA, 0xFF)) : StripBg,
                t.Effects, new JsonObject { ["track"] = t.Id }, t.Volume, t.Pan, t.Mute, t.Solo,
                v => Apply(new JsonObject { ["op"] = "setTrack", ["track"] = t.Id, ["volume"] = v }),
                v => Apply(new JsonObject { ["op"] = "setTrack", ["track"] = t.Id, ["pan"] = v }),
                m => Apply(new JsonObject { ["op"] = "setTrack", ["track"] = t.Id, ["mute"] = m }),
                s => Apply(new JsonObject { ["op"] = "setTrack", ["track"] = t.Id, ["solo"] = s }),
                Sends(t), () => SelectTrack(t.Id), null));
        }
        root.Children.Add(new Border { Width = 10 });
        foreach (var b in p.Buses)
            root.Children.Add(Strip(b.Id, b.Name, Loc.T("mix.bus"), Gray, BusBg, b.Effects, new JsonObject { ["bus"] = b.Id }, b.Volume, b.Pan, b.Mute, null,
                v => Apply(new JsonObject { ["op"] = "setBus", ["bus"] = b.Id, ["volume"] = v }),
                v => Apply(new JsonObject { ["op"] = "setBus", ["bus"] = b.Id, ["pan"] = v }),
                m => Apply(new JsonObject { ["op"] = "setBus", ["bus"] = b.Id, ["mute"] = m }),
                null, null, null, BusMenu(b)));
        var addBus = new Button { Content = Loc.T("ui.addBus"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 8, 6, 0), ToolTip = Loc.T("ui.addBusTip") };
        addBus.Click += (_, _) =>
        {
            var m = new ContextMenu();
            Item(m, Loc.T("ui.busEmpty"), () => Apply(new JsonObject { ["op"] = "addBus" }));
            foreach (string ty in new[] { "reverb", "delay", "chorus" })
                Item(m, Loc.T("fx." + ty), () => Apply(new JsonObject { ["op"] = "addBus", ["name"] = UniqueBusName(Loc.T("fx." + ty)), ["type"] = ty }));
            m.PlacementTarget = addBus; m.IsOpen = true;
        };
        root.Children.Add(addBus);
        root.Children.Add(Strip("master", Loc.T("mix.master"), "", Brushes.Black, MasterBg, p.Master.Effects, new JsonObject { ["master"] = true }, p.Master.Volume, null, null, null,
            v => Apply(new JsonObject { ["op"] = "setMaster", ["volume"] = v }), null, null, null, null, null, null));
        _building = false;
    }

    string UniqueBusName(string baseName)
    {
        string n = baseName;
        for (int i = 2; _p.Buses.Any(b => b.Name == n); i++) n = $"{baseName} {i}";
        return n;
    }

    ContextMenu BusMenu(Bus b)
    {
        var m = new ContextMenu();
        Item(m, Loc.T("ui.rename"), () =>
        {
            if (InputDialog.Show(owner, Loc.T("ui.rename"), Loc.T("ui.busName"), b.Name) is { Length: > 0 } n && n != b.Name)
                Apply(new JsonObject { ["op"] = "setBus", ["bus"] = b.Id, ["name"] = n });
        });
        Item(m, Loc.T("ui.removeBus"), () => Apply(new JsonObject { ["op"] = "removeBus", ["bus"] = b.Id }));
        return m;
    }

    List<(string Name, double Level, Action<double> Set)> Sends(Track t) =>
        _p.Buses.Select(b => (b.Name, t.Sends.GetValueOrDefault(b.Id),
            (Action<double>)(v => Apply(new JsonObject { ["op"] = "setSend", ["track"] = t.Id, ["bus"] = b.Id, ["level"] = v })))).ToList();

    static void Item(ContextMenu m, string text, Action a)
    {
        var mi = new MenuItem { Header = text };
        mi.Click += (_, _) => a();
        m.Items.Add(mi);
    }

    UIElement Strip(string id, string name, string sub, Brush color, Brush bg, List<Effect> fx, JsonObject target,
        double volume, double? pan, bool? mute, bool? solo,
        Action<double> setVol, Action<double>? setPan, Action<bool>? setMute, Action<bool>? setSolo,
        List<(string Name, double Level, Action<double> Set)>? sends, Action? select, ContextMenu? menu)
    {
        // 上（名前・エフェクト・センド）と下（パン・フェーダー・ボタン）に分け、フェーダーの高さを全部の帯でそろえる
        var sp = new StackPanel();
        var bottom = new StackPanel();
        // 名前
        var head = new StackPanel { Margin = new Thickness(6, 4, 6, 4), Cursor = select != null ? Cursors.Hand : null };
        head.Children.Add(new Border { Height = 4, Background = color, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 4) });
        head.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = name });
        head.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Gray, TextTrimming = TextTrimming.CharacterEllipsis, Height = 16 });
        if (select != null) head.MouseLeftButtonDown += (_, _) => select();
        menu ??= new ContextMenu();
        Item(menu, Loc.T("ui.automation"), () => EditAutomation(id));
        head.ContextMenu = menu;
        if (_p.Automations.Any(a => a.Owner == id && a.Points.Count > 0))
            head.Children.Add(new TextBlock { Text = Loc.T("ui.autoMark"), FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x3A, 0xED)), ToolTip = Loc.T("ui.autoMarkTip") });
        head.Background = Brushes.Transparent;
        sp.Children.Add(head);

        // エフェクト
        var fxPanel = new StackPanel { Margin = new Thickness(6, 0, 6, 0), MinHeight = 112 };
        for (int i = 0; i < fx.Count; i++) fxPanel.Children.Add(FxRow(fx[i], i, fx.Count));
        var add = new Button { Content = Loc.T("ui.addEffect"), FontSize = 11, Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(0, 2, 0, 0) };
        add.Click += (_, _) =>
        {
            var m = new ContextMenu();
            foreach (var ft in FxTypes.All)
                Item(m, Loc.T("fx." + ft.Name), () => { var o = (JsonObject)target.DeepClone(); o["op"] = "addEffect"; o["type"] = ft.Name; Apply(o); });
            m.PlacementTarget = add; m.IsOpen = true;
        };
        fxPanel.Children.Add(add);
        sp.Children.Add(fxPanel);

        // センド
        if (sends != null)
        {
            var sPanel = new StackPanel { Margin = new Thickness(6, 4, 6, 0) };
            foreach (var (bn, lvl, set) in sends)
            {
                var label = new TextBlock { FontSize = 11, Foreground = Gray, TextTrimming = TextTrimming.CharacterEllipsis };
                var s = new Slider { Minimum = 0, Maximum = 1, Value = lvl, Height = 20, ToolTip = Loc.T("ui.sendTip", bn) };
                void Show() => label.Text = $"→ {bn}  {(s.Value <= 0.001 ? "-" : Loc.N(Math.Round(s.Value, 2)))}";
                Show();
                Hook(s, set, 0, Show);
                sPanel.Children.Add(label);
                sPanel.Children.Add(s);
            }
            sp.Children.Add(sPanel);
        }

        // パン
        if (pan is { } pv && setPan != null)
        {
            var label = new TextBlock { FontSize = 11, Foreground = Gray, Margin = new Thickness(6, 6, 6, 0) };
            var s = new Slider { Minimum = -1, Maximum = 1, Value = pv, Margin = new Thickness(6, 0, 6, 0), ToolTip = Loc.T("ui.panTip") };
            void Show() => label.Text = Loc.T("mix.pan") + " " + (Math.Abs(s.Value) < 0.005 ? Loc.T("mix.center") : (s.Value < 0 ? "L" : "R") + Math.Round(Math.Abs(s.Value) * 100));
            Show();
            Hook(s, setPan, 0, Show);
            bottom.Children.Add(label);
            bottom.Children.Add(s);
        }
        else bottom.Children.Add(new Border { Height = 40 });   // パンの無いマスターも、フェーダーの位置をそろえる

        // フェーダーとメーター
        var grid = new Grid { Height = _faderH, Margin = new Thickness(6, 8, 6, 0), HorizontalAlignment = HorizontalAlignment.Center };
        _faders.Add(grid);
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        var fader = new Slider { Orientation = Orientation.Vertical, Minimum = 0, Maximum = 1.5, Value = volume, ToolTip = Loc.T("ui.faderTip") };
        var db = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        void ShowDb() => db.Text = fader.Value <= 0.0005 ? "-∞ dB" : $"{20 * Math.Log10(fader.Value):+0.0;-0.0;0.0} dB";
        ShowDb();
        Hook(fader, setVol, id == "master" ? 1.0 : 0.8, ShowDb);
        grid.Children.Add(fader);
        var meter = new Grid { Width = 14, Margin = new Thickness(6, 4, 0, 4), Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37)) };
        meter.ColumnDefinitions.Add(new ColumnDefinition());
        meter.ColumnDefinitions.Add(new ColumnDefinition());
        var ml = new Rectangle { VerticalAlignment = VerticalAlignment.Bottom, Height = 0, Fill = Green, Margin = new Thickness(1, 0, 0, 1) };
        var mr = new Rectangle { VerticalAlignment = VerticalAlignment.Bottom, Height = 0, Fill = Green, Margin = new Thickness(1, 0, 1, 1) };
        Grid.SetColumn(mr, 1);
        meter.Children.Add(ml); meter.Children.Add(mr);
        Grid.SetColumn(meter, 1);
        grid.Children.Add(meter);
        _meters[id] = (ml, mr);
        bottom.Children.Add(grid);
        bottom.Children.Add(db);

        // ミュート・ソロ
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 8), MinHeight = 30 };
        if (mute is { } mv && setMute != null)
        {
            var m = new ToggleButton { Content = "M", IsChecked = mv, Width = 30, Padding = new Thickness(0, 2, 0, 2), Margin = new Thickness(2), ToolTip = Loc.T("ui.muteTip") };
            m.Click += (_, _) => setMute(m.IsChecked == true);
            btns.Children.Add(m);
        }
        if (solo is { } so && setSolo != null)
        {
            var s = new ToggleButton { Content = "S", IsChecked = so, Width = 30, Padding = new Thickness(0, 2, 0, 2), Margin = new Thickness(2), ToolTip = Loc.T("ui.soloTip") };
            s.Click += (_, _) => setSolo(s.IsChecked == true);
            btns.Children.Add(s);
        }
        bottom.Children.Add(btns);

        var dock = new DockPanel { Width = StripW, LastChildFill = true };
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(sp);
        return new Border { Child = dock, Background = bg, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 0) };
    }

    /// <summary>つまみを離したとき（キーやクリックで動かしたときはすぐ）に1回だけ変更を送る。ダブルクリックで既定に戻す。</summary>
    void Hook(Slider s, Action<double> commit, double reset, Action show)
    {
        bool dragging = false;
        double start = s.Value;
        s.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => { dragging = true; start = s.Value; }));
        s.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            dragging = false;
            if (Math.Abs(s.Value - start) > 1e-6) commit(Math.Round(s.Value, 3));
        }));
        s.ValueChanged += (_, _) =>
        {
            show();
            if (!dragging && !_building) commit(Math.Round(s.Value, 3));
        };
        s.MouseDoubleClick += (_, e) => { s.Value = reset; e.Handled = true; };
    }

    UIElement FxRow(Effect e, int index, int count)
    {
        var ft = FxTypes.Find(e.Type);
        var text = new TextBlock
        {
            Text = Loc.T("fx." + e.Type), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = e.Bypass ? Gray : Brushes.Black, TextDecorations = e.Bypass ? TextDecorations.Strikethrough : null,
        };
        var b = new Border
        {
            Child = text, Background = e.Bypass ? FxOff : FxBg, BorderBrush = Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand,
            ToolTip = Loc.T("ui.fxTip"),
        };
        b.MouseLeftButtonUp += (_, _) => { if (ft != null) Edit(e, ft); };
        var m = new ContextMenu();
        Item(m, Loc.T(e.Bypass ? "ui.fxOn" : "ui.fxOff"), () => Apply(new JsonObject { ["op"] = "setEffect", ["effect"] = e.Id, ["bypass"] = !e.Bypass }));
        if (index > 0) Item(m, Loc.T("ui.fxUp"), () => Apply(new JsonObject { ["op"] = "moveEffect", ["effect"] = e.Id, ["index"] = index }));
        if (index < count - 1) Item(m, Loc.T("ui.fxDown"), () => Apply(new JsonObject { ["op"] = "moveEffect", ["effect"] = e.Id, ["index"] = index + 2 }));
        Item(m, Loc.T("ui.fxRemove"), () => Apply(new JsonObject { ["op"] = "removeEffect", ["effect"] = e.Id }));
        b.ContextMenu = m;
        return b;
    }

    /// <summary>エフェクトの値を変える窓。動かすと（再生中なら）その場で聞ける。OK で1回の変更として残す。</summary>
    void Edit(Effect e, FxType ft)
    {
        var work = new Dictionary<string, double>(e.Params);
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        int row = 0;
        var resets = new List<Action>();

        void TryIt()
        {
            var clone = ProjectIO.FromJson(ProjectIO.ToJson(_p));
            clone.BaseDir = _p.BaseDir;
            var (_, fx, _) = clone.FindEffect(e.Id);
            fx.Params = new Dictionary<string, double>(work);
            fx.Bypass = false;
            this.Preview(clone);
        }

        foreach (var prm in ft.Params)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = Loc.T("fxp." + prm.Name), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 10, 3) };
            Grid.SetRow(label, row); grid.Children.Add(label);
            double cur = work.TryGetValue(prm.Name, out var v) ? v : prm.Default;
            void Store(double x) { if (Math.Abs(x - prm.Default) < 1e-9) work.Remove(prm.Name); else work[prm.Name] = x; }
            if (prm.Choices != null)
            {
                var c = new ComboBox { ItemsSource = prm.Choices.Select(x => Loc.T("fxc." + x)).ToList(), SelectedIndex = (int)Math.Round(cur), Margin = new Thickness(0, 3, 0, 3) };
                c.SelectionChanged += (_, _) => { Store(c.SelectedIndex); TryIt(); };
                resets.Add(() => c.SelectedIndex = (int)prm.Default);
                Grid.SetRow(c, row); Grid.SetColumn(c, 1); grid.Children.Add(c);
            }
            else
            {
                double To(double x) => prm.Log ? Math.Log(x / prm.Min) / Math.Log(prm.Max / prm.Min) : (x - prm.Min) / (prm.Max - prm.Min);
                double From(double x) => prm.Log ? prm.Min * Math.Pow(prm.Max / prm.Min, x) : prm.Min + (prm.Max - prm.Min) * x;
                double Nice(double x) => Math.Round(x, Math.Abs(x) >= 100 ? 0 : Math.Abs(x) >= 10 ? 1 : 2);
                var s = new Slider { Minimum = 0, Maximum = 1, Value = To(cur), Margin = new Thickness(0, 4, 0, 4) };
                var val = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Foreground = Gray };
                void Show() => val.Text = FxTypes.Format(prm, Nice(From(s.Value)));
                Show();
                bool drag = false;
                s.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => drag = true));
                s.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => { drag = false; Store(Nice(From(s.Value))); TryIt(); }));
                s.ValueChanged += (_, _) => { Show(); if (!drag) { Store(Nice(From(s.Value))); TryIt(); } };
                s.MouseDoubleClick += (_, _) => s.Value = To(prm.Default);
                resets.Add(() => s.Value = To(prm.Default));
                Grid.SetRow(s, row); Grid.SetColumn(s, 1); grid.Children.Add(s);
                Grid.SetRow(val, row); Grid.SetColumn(val, 2); grid.Children.Add(val);
            }
            row++;
        }

        Button Btn(string t, bool def = false, bool cancel = false) => new()
        {
            Content = t, IsDefault = def, IsCancel = cancel, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3),
        };
        var reset = Btn(Loc.T("ui.fxReset"));
        reset.Click += (_, _) => { foreach (var r in resets) r(); };
        var ok = Btn(Loc.T("ui.ok"), def: true);
        var cancel = Btn(Loc.T("ui.cancel"), cancel: true);
        var buttons = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(ok); right.Children.Add(cancel);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        buttons.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { reset } });
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = Loc.T("ui.fxListenHint"), Foreground = Gray, FontSize = 12, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap, MaxWidth = 380 });
        panel.Children.Add(grid);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = Loc.T("fx." + e.Type), Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            FontFamily = owner.FontFamily, FontSize = owner.FontSize,
            FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        bool okd = w.ShowDialog() == true;
        Preview(null);   // 試しの音をやめて、曲そのものの音に戻す
        if (!okd) return;
        var prmObj = new JsonObject();
        foreach (var prm in ft.Params)
        {
            bool had = e.Params.TryGetValue(prm.Name, out var a), has = work.TryGetValue(prm.Name, out var b);
            if (had != has || (has && Math.Abs(a - b) > 1e-9)) prmObj[prm.Name] = has ? b : null;
        }
        if (prmObj.Count > 0) Apply(new JsonObject { ["op"] = "setEffect", ["effect"] = e.Id, ["params"] = prmObj });
    }

    /// <summary>再生中のメーターを動かす（区切りごとのピークを dB の目盛りにする）。</summary>
    public void UpdateMeters(Dictionary<string, (float[] L, float[] R)>? meters, int block)
    {
        foreach (var (id, (l, r)) in _meters)
        {
            double vl = 0, vr = 0;
            if (meters != null && block >= 0 && meters.TryGetValue(id, out var m))
            {
                // 30ミリ秒ごとに呼ばれるので、近くの3区切りの最大を見る
                for (int k = Math.Max(0, block - 2); k <= block && k < m.L.Length; k++) { vl = Math.Max(vl, m.L[k]); vr = Math.Max(vr, m.R[k]); }
            }
            var (pl, pr) = _shown.GetValueOrDefault(id);
            vl = Math.Max(Scale(vl), pl - 0.03); vr = Math.Max(Scale(vr), pr - 0.03);
            _shown[id] = (vl, vr);
            Set(l, vl); Set(r, vr);
        }
    }

    static double Scale(double peak) => peak <= 1e-4 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 60) / 66, 0, 1);   // -60〜+6 dB

    static void Set(Rectangle rc, double v)
    {
        double h = Math.Max(0, ((rc.Parent as FrameworkElement)?.ActualHeight ?? FaderH) - 10) * v;
        rc.Height = h;
        rc.Fill = v > 60 / 66.0 ? Red : v > 48 / 66.0 ? Yellow : Green;   // 0 dB・-12 dB で色を変える
    }
}
