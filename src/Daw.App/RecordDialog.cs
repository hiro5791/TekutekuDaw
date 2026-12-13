using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>録音の設定：マイク、MIDI キーボード、カウント、メトロノーム、ずれの補正。</summary>
public static class RecordDialog
{
    public static Settings? Show(Window owner, Settings cur)
    {
        var mics = Devices.AudioInputs();
        var midis = Devices.MidiInputs();
        var none = Loc.T("ui.noDevice");
        ComboBox Combo(List<string> list, string? sel)
        {
            var c = new ComboBox { ItemsSource = list.Count == 0 ? [none] : list, MinWidth = 280, Margin = new Thickness(0, 2, 0, 10) };
            c.SelectedIndex = list.Count == 0 ? 0 : Math.Max(0, Devices.Pick(list, sel));
            c.IsEnabled = list.Count > 0;
            return c;
        }
        var mic = Combo(mics, cur.AudioInput);
        var midi = Combo(midis, cur.MidiInput);
        var count = new ComboBox { ItemsSource = new[] { Loc.T("ui.countNone"), Loc.T("ui.countBars", 1), Loc.T("ui.countBars", 2) }, SelectedIndex = Math.Clamp(cur.CountIn, 0, 2), Margin = new Thickness(0, 2, 0, 10), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 140 };
        var metro = new CheckBox { Content = Loc.T("ui.metronomeTip"), IsChecked = cur.Metronome, Margin = new Thickness(0, 0, 0, 10) };
        var lat = new TextBox { Text = cur.LatencyMs.ToString(), Width = 70, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 2) };
        var err = new TextBlock { Foreground = Brushes.Firebrick };

        var panel = new StackPanel { Margin = new Thickness(14), MaxWidth = 360 };
        void Label(string key) => panel.Children.Add(new TextBlock { Text = Loc.T(key), FontWeight = FontWeights.SemiBold });
        Label("ui.mic"); panel.Children.Add(mic);
        Label("ui.midiKeyboard"); panel.Children.Add(midi);
        Label("ui.countIn"); panel.Children.Add(count);
        panel.Children.Add(metro);
        Label("ui.latency"); panel.Children.Add(lat);
        panel.Children.Add(new TextBlock { Text = Loc.T("ui.latencyHelp"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brushes.DimGray });
        panel.Children.Add(err);
        var ok = new Button { Content = Loc.T("ui.ok"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3) };
        var cancel = new Button { Content = Loc.T("ui.cancel"), IsCancel = true, MinWidth = 80, Padding = new Thickness(8, 3, 8, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = Loc.T("ui.recSettingsTitle"), Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            FontFamily = owner.FontFamily, FontSize = owner.FontSize,
            FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        Settings? result = null;
        ok.Click += (_, _) =>
        {
            if (!int.TryParse(lat.Text.Trim(), out int ms) || ms < -500 || ms > 1000) { err.Text = Loc.T("err.latency"); return; }
            result = new Settings
            {
                Language = cur.Language, ShowHistory = cur.ShowHistory,
                AudioInput = mics.Count > 0 ? mics[mic.SelectedIndex] : cur.AudioInput,
                MidiInput = midis.Count > 0 ? midis[midi.SelectedIndex] : cur.MidiInput,
                CountIn = count.SelectedIndex, Metronome = metro.IsChecked == true, LatencyMs = ms,
            };
            w.DialogResult = true;
        };
        return w.ShowDialog() == true ? result : null;
    }
}
