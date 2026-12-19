using System.Windows;
using System.Windows.Controls;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>
/// メトロノームの設定：鳴らすかどうか、音の種類、音量。
/// 再生のときも鳴るので、録音の設定とは分ける（2026-12-19 ゆか「メトロノームの音は、録音の設定ですか？」）。
/// </summary>
public static class MetronomeDialog
{
    /// <summary>OK なら (鳴らすか, 音の種類, 音量) を返す。</summary>
    public static (bool On, string Sound, int Volume)? Show(Window owner, Settings cur)
    {
        var sounds = Player.MetroSounds;
        var on = new CheckBox { Content = Loc.T("ui.metronomeTip"), IsChecked = cur.Metronome, Margin = new Thickness(0, 0, 0, 12) };
        var snd = new ComboBox { ItemsSource = sounds.Select(x => Loc.T("ui.metro." + x)).ToArray(), SelectedIndex = Math.Max(0, Array.IndexOf(sounds, cur.MetroSound)),
                                 MinWidth = 160, Margin = new Thickness(0, 2, 8, 0) };
        var vol = new Slider { Minimum = 0, Maximum = 100, Value = Math.Clamp(cur.MetroVolume, 0, 100), Width = 180, IsSnapToTickEnabled = true, TickFrequency = 5, VerticalAlignment = VerticalAlignment.Center };
        var volText = new TextBlock { Text = ((int)vol.Value).ToString(), Width = 32, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        vol.ValueChanged += (_, _) => volText.Text = ((int)vol.Value).ToString();
        var tryBtn = new Button { Content = Loc.T("ui.metroTry"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 2, 0, 0) };
        tryBtn.Click += (_, _) => { try { Player.PreviewMetronome(sounds[Math.Max(0, snd.SelectedIndex)], (int)vol.Value); } catch (Exception) { } };

        var panel = new StackPanel { Margin = new Thickness(14), MinWidth = 300 };
        void Label(string key) => panel.Children.Add(new TextBlock { Text = Loc.T(key), FontWeight = FontWeights.SemiBold });
        panel.Children.Add(on);
        Label("ui.metroSound");
        var sndRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        sndRow.Children.Add(snd); sndRow.Children.Add(tryBtn);
        panel.Children.Add(sndRow);
        Label("ui.metroVolume");
        var volRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
        volRow.Children.Add(vol); volRow.Children.Add(volText);
        panel.Children.Add(volRow);
        var ok = new Button { Content = Loc.T("ui.ok"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3) };
        var cancel = new Button { Content = Loc.T("ui.cancel"), IsCancel = true, MinWidth = 80, Padding = new Thickness(8, 3, 8, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = Loc.T("menu.metroSettings").TrimEnd('…', '.'), Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            FontFamily = owner.FontFamily, FontSize = owner.FontSize,
            FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        return w.ShowDialog() == true ? (on.IsChecked == true, sounds[Math.Max(0, snd.SelectedIndex)], (int)vol.Value) : null;
    }
}
