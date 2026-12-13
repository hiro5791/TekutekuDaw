using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>最初の画面：新しいプロジェクト、開く、最近のプロジェクト。戻り値は開く曲のファイル（やめたら null）。</summary>
public static class StartWindow
{
    public static string? Show()
    {
        var recent = Settings.Load().RecentExisting();
        // 前の版で作った「最初の曲」も出す
        string old = Path.Combine(Session.DefaultDir, Loc.T("app.firstSong") + ".tkd.json");
        if (File.Exists(old) && !recent.Any(r => r.Equals(old, StringComparison.OrdinalIgnoreCase))) recent.Add(old);

        string? result = null;
        var w = new Window
        {
            Title = Loc.T("app.name"), Width = 720, Height = 460, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily("Yu Gothic UI, Segoe UI"), FontSize = 13, Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF8)),
            FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, ResizeMode = ResizeMode.CanResize, MinWidth = 520, MinHeight = 340,
        };
        try { w.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch (Exception) { }

        var root = new DockPanel { Margin = new Thickness(24) };
        var title = new TextBlock { Text = Loc.T("app.name"), FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 18) };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);

        var left = new StackPanel { Width = 220, Margin = new Thickness(0, 0, 24, 0) };
        DockPanel.SetDock(left, Dock.Left);
        Button Big(string key, string sub)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = Loc.T(key), FontSize = 15, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock { Text = Loc.T(sub), FontSize = 12, Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap });
            var b = new Button { Content = sp, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 10), Background = Brushes.White };
            left.Children.Add(b);
            return b;
        }
        var newBtn = Big("menu.newProject", "ui.startNewSub");
        var openBtn = Big("menu.open", "ui.startOpenSub");
        root.Children.Add(left);

        var right = new DockPanel();
        var rl = new TextBlock { Text = Loc.T("menu.recent"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(rl, Dock.Top);
        right.Children.Add(rl);
        var listBox = new ListBox { BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE0)) };
        foreach (var p in recent)
        {
            var sp = new StackPanel { Margin = new Thickness(4, 3, 4, 3), Tag = p };
            sp.Children.Add(new TextBlock { Text = Path.GetFileName(p).Split('.')[0], FontSize = 14 });
            sp.Children.Add(new TextBlock { Text = Path.GetDirectoryName(p), FontSize = 11, Foreground = Brushes.DimGray, TextTrimming = TextTrimming.CharacterEllipsis });
            listBox.Items.Add(sp);
        }
        if (recent.Count == 0) listBox.Items.Add(new TextBlock { Text = Loc.T("ui.noRecent"), Foreground = Brushes.DimGray, Margin = new Thickness(6) });
        else listBox.SelectedIndex = 0;
        right.Children.Add(listBox);
        root.Children.Add(right);
        w.Content = root;

        void OpenSelected()
        {
            if (listBox.SelectedItem is StackPanel { Tag: string p }) { result = p; w.Close(); }
        }
        listBox.MouseDoubleClick += (_, _) => OpenSelected();
        listBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) OpenSelected(); };
        newBtn.Click += (_, _) =>
        {
            if (ProjectDialog.Show(w, ProjectDialog.Mode.New, Loc.T("app.newSongName")) is not { } r) return;
            try { result = Session.CreateProject(r.Dir, r.Name, r.Bpm, withTrack: true).FilePath; w.Close(); }
            catch (Exception e) when (e is DawException or IOException) { MessageBox.Show(w, e.Message, Loc.T("app.name")); }
        };
        openBtn.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = Loc.T("ui.fileProject") + "|*.tkd.json", InitialDirectory = Directory.Exists(Session.DefaultDir) ? Session.DefaultDir : "" };
            if (dlg.ShowDialog(w) == true) { result = dlg.FileName; w.Close(); }
        };
        w.ShowDialog();
        return result;
    }
}
