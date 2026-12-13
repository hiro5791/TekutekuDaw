using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>
/// 音色を調整する窓。どれも曲を直接は変えず、OK のときに Session.Apply に渡す操作（JSON）を返す。
/// コマンド（daw sound・daw soundfont・daw sample）と同じ操作になる。
/// </summary>
public static class SoundDialogs
{
    static Window MakeWindow(Window owner, string title, UIElement content) => new()
    {
        Title = title, Owner = owner, Content = content, SizeToContent = SizeToContent.WidthAndHeight,
        ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        FontFamily = owner.FontFamily, FontSize = owner.FontSize,
        FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
    };

    static Button Btn(string text, bool isDefault = false, bool isCancel = false) => new()
    {
        Content = text, IsDefault = isDefault, IsCancel = isCancel, MinWidth = 80,
        Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3),
    };

    static Track Clone(Track t) => JsonSerializer.Deserialize<Track>(JsonSerializer.Serialize(t, ProjectIO.Options), ProjectIO.Options)!;

    // ---- 内蔵シンセ ----

    public static JsonObject? Synth(Window owner, Track track, string? baseDir)
    {
        var preset = Presets.Map.TryGetValue(track.Instrument, out var pr) ? pr : Presets.Map["lead"];
        var cur = preset.With(track.Sound);
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        int row = 0;

        void AddRow(string label, UIElement ctl, UIElement? value = null)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 2) };
            Grid.SetRow(tb, row); grid.Children.Add(tb);
            Grid.SetRow(ctl, row); Grid.SetColumn(ctl, 1); grid.Children.Add(ctl);
            if (value != null) { Grid.SetRow(value, row); Grid.SetColumn(value, 2); grid.Children.Add(value); }
            row++;
        }

        ComboBox WaveCombo(string? sel)
        {
            var c = new ComboBox { ItemsSource = Params.Waves.Select(w => Loc.T("wave." + w)).ToList(), Margin = new Thickness(0, 2, 0, 2) };
            c.SelectedIndex = Math.Max(0, Array.IndexOf(Params.Waves, sel ?? "saw"));
            return c;
        }

        var wave1 = WaveCombo(cur.Wave);
        var wave2 = WaveCombo(cur.Wave2);
        AddRow(Loc.T("param.wave"), wave1);
        AddRow(Loc.T("param.wave2"), wave2);

        double ToSlider(ParamInfo p, double v) => p.Log
            ? 1000 * Math.Log(Math.Max(p.Min, v) / p.Min) / Math.Log(p.Max / p.Min)
            : 1000 * (v - p.Min) / (p.Max - p.Min);
        double FromSlider(ParamInfo p, double x) => p.Log
            ? p.Min * Math.Pow(p.Max / p.Min, x / 1000)
            : p.Min + (p.Max - p.Min) * x / 1000;
        static double Nice(double v) => v == 0 ? 0 : Math.Round(v, Math.Max(0, 2 - (int)Math.Floor(Math.Log10(Math.Abs(v)))));

        var sliders = new Dictionary<ParamInfo, Slider>();
        foreach (var p in Params.All)
        {
            var s = new Slider { Minimum = 0, Maximum = 1000, Value = ToSlider(p, p.Get(cur) ?? p.Min), Margin = new Thickness(0, 3, 0, 3) };
            var val = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Foreground = Brushes.DimGray };
            void Show() => val.Text = Loc.N(Nice(FromSlider(p, s.Value)));
            s.ValueChanged += (_, _) => Show();
            Show();
            sliders[p] = s;
            AddRow(Loc.T("param." + p.Name), s, val);
        }

        SoundParams Collect()
        {
            var sp = new SoundParams();
            string w1 = Params.Waves[Math.Max(0, wave1.SelectedIndex)], w2 = Params.Waves[Math.Max(0, wave2.SelectedIndex)];
            if (w1 != preset.Wave) sp.Wave = w1;
            if (w2 != preset.Wave2) sp.Wave2 = w2;
            foreach (var (p, s) in sliders)
            {
                double v = Nice(FromSlider(p, s.Value));
                double pv = p.Get(preset) ?? 0;
                if (Math.Abs(v - pv) > Math.Max(1e-6, Math.Abs(pv) * 0.01)) p.Set(sp, v);
            }
            return sp;
        }

        var preview = Btn(Loc.T("ui.preview"));
        preview.Click += (_, _) =>
        {
            var t = Clone(track);
            t.Sound = Collect();
            Player.Preview(t, baseDir, 60, 0.8);
        };
        var reset = Btn(Loc.T("ui.resetPreset"));
        reset.Click += (_, _) =>
        {
            wave1.SelectedIndex = Array.IndexOf(Params.Waves, preset.Wave ?? "saw");
            wave2.SelectedIndex = Array.IndexOf(Params.Waves, preset.Wave2 ?? "sine");
            foreach (var (p, s) in sliders) s.Value = ToSlider(p, p.Get(preset) ?? p.Min);
        };
        var ok = Btn(Loc.T("ui.ok"), isDefault: true);
        var cancel = Btn(Loc.T("ui.cancel"), isCancel: true);
        var buttons = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(ok); right.Children.Add(cancel);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(preview); left.Children.Add(reset);
        buttons.Children.Add(left);

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = Loc.T("ui.soundFor", track.Name, global::Tekuteku.Daw.Synth.DisplayName(track.Instrument)), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(grid);
        panel.Children.Add(buttons);
        var w = MakeWindow(owner, Loc.T("ui.soundTitle"), panel);
        ok.Click += (_, _) => w.DialogResult = true;
        if (w.ShowDialog() != true) return null;

        var next = Collect();
        string before = JsonSerializer.Serialize(track.Sound ?? new SoundParams(), ProjectIO.Options);
        if (JsonSerializer.Serialize(next, ProjectIO.Options) == before) return null;
        var prm = new JsonObject();
        foreach (var p in Params.All)
            if (p.Get(next) is { } v) prm[p.Name] = v;
        var op = new JsonObject { ["op"] = "setSound", ["track"] = track.Id, ["reset"] = true };
        if (next.Wave != null) op["wave"] = next.Wave;
        if (next.Wave2 != null) op["wave2"] = next.Wave2;
        if (prm.Count > 0) op["params"] = prm;
        return op;
    }

    // ---- SoundFont の音色を選ぶ ----

    public static JsonObject? SoundFontPreset(Window owner, Track track, string sfPath, string? baseDir)
    {
        var sf = SoundFont.Load(sfPath);
        var search = new TextBox { Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(3) };
        var list = new ListBox { Height = 360, Width = 380 };
        void Fill()
        {
            string q = search.Text.Trim();
            list.ItemsSource = sf.Presets.Where(p => q.Length == 0 || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Select(p => new ListBoxItem { Content = $"{p.Bank,3}:{p.Preset,-3}  {p.Name}", Tag = p, FontFamily = new FontFamily("Consolas, Yu Gothic UI") }).ToList();
        }
        Fill();
        search.TextChanged += (_, _) => Fill();
        foreach (ListBoxItem it in list.Items)
            if (it.Tag is Sf2Preset p && track.Source?.Kind == "sf2" && p.Bank == track.Source.Bank && p.Preset == track.Source.Preset)
            { list.SelectedItem = it; list.ScrollIntoView(it); }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: Sf2Preset p }) return;
            var t = Clone(track);
            t.Instrument = "sf2";
            t.Source = new SoundSource { Kind = "sf2", File = sfPath, Bank = p.Bank, Preset = p.Preset };
            Player.Preview(t, baseDir, p.Bank == 128 ? 38 : 60, 0.6);
        };
        var ok = Btn(Loc.T("ui.ok"), isDefault: true);
        var cancel = Btn(Loc.T("ui.cancel"), isCancel: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = Loc.T("ui.sf2Pick", System.IO.Path.GetFileName(sfPath)), Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(search);
        panel.Children.Add(list);
        panel.Children.Add(buttons);
        var w = MakeWindow(owner, Loc.T("ui.sf2Title"), panel);
        ok.Click += (_, _) => w.DialogResult = true;
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem != null) w.DialogResult = true; };
        w.Loaded += (_, _) => search.Focus();
        if (w.ShowDialog() != true || list.SelectedItem is not ListBoxItem { Tag: Sf2Preset sel }) return null;
        return new JsonObject { ["op"] = "setSoundFont", ["track"] = track.Id, ["file"] = sfPath, ["bank"] = sel.Bank, ["preset"] = sel.Preset };
    }

    // ---- サンプラー（1つのファイル）の設定 ----

    public static JsonObject? Sample(Window owner, Track track, string? baseDir)
    {
        var zones = track.Source?.Zones;
        if (zones == null || zones.Count == 0) return null;
        if (zones.Count > 1)
        {
            MessageBox.Show(owner, Loc.T("ui.sampleKitInfo"), Loc.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        var z = zones[0];
        var root = new TextBox { Text = Pitch.Name(z.Root), Width = 80, Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Left };
        var oneShot = new CheckBox { Content = Loc.T("ui.sampleOneShot"), IsChecked = z.OneShot, Margin = new Thickness(0, 8, 0, 0) };
        var loop = new CheckBox { Content = Loc.T("ui.sampleLoop"), IsChecked = z.Loop, Margin = new Thickness(0, 6, 0, 0) };
        var drums = new CheckBox { Content = Loc.T("ui.sampleDrums"), IsChecked = track.Source?.Drums == true, Margin = new Thickness(0, 6, 0, 0) };
        var ok = Btn(Loc.T("ui.ok"), isDefault: true);
        var cancel = Btn(Loc.T("ui.cancel"), isCancel: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14), MinWidth = 320 };
        panel.Children.Add(new TextBlock { Text = System.IO.Path.GetFileName(z.File), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(new TextBlock { Text = Loc.T("ui.sampleRoot"), Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(root);
        panel.Children.Add(oneShot);
        panel.Children.Add(loop);
        panel.Children.Add(drums);
        panel.Children.Add(buttons);
        var w = MakeWindow(owner, Loc.T("ui.sampleTitle"), panel);
        ok.Click += (_, _) => w.DialogResult = true;
        if (w.ShowDialog() != true) return null;
        return new JsonObject
        {
            ["op"] = "setSample", ["track"] = track.Id, ["file"] = global::Tekuteku.Daw.Synth.Resolve(baseDir, z.File),
            ["root"] = root.Text.Trim(), ["oneShot"] = oneShot.IsChecked == true, ["loop"] = loop.IsChecked == true,
            ["drums"] = drums.IsChecked == true,
        };
    }
}
