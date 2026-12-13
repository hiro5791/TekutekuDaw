using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>新しいプロジェクト・別名で保存の窓：名前、置く場所、（新しいときは）テンポ。</summary>
public static class ProjectDialog
{
    public enum Mode { New, SaveAs }
    public record Result(string Name, string Dir, double Bpm);

    public static Result? Show(Window? owner, Mode mode, string suggested)
    {
        string dir = Session.DefaultDir;
        string name = suggested;
        for (int k = 2; Directory.Exists(Path.Combine(dir, name)); k++) name = $"{suggested} {k}";

        var nameBox = new TextBox { Text = name, Width = 320, Margin = new Thickness(0, 2, 0, 10), Padding = new Thickness(3) };
        var dirText = new TextBlock { Text = dir, TextWrapping = TextWrapping.Wrap, Width = 320, Foreground = Brushes.DimGray, Margin = new Thickness(0, 2, 0, 4) };
        var change = new Button { Content = Loc.T("ui.changeFolder"), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
        var bpmBox = new TextBox { Text = "120", Width = 60, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 10), Padding = new Thickness(3) };
        var err = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Width = 320 };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Width = 320, FontSize = 12, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 6) };
        void UpdateNote() => note.Text = Loc.T("ui.projectWhere", Path.Combine(dir, nameBox.Text.Trim()));
        nameBox.TextChanged += (_, _) => UpdateNote();
        UpdateNote();

        var panel = new StackPanel { Margin = new Thickness(16) };
        void Label(string key) => panel.Children.Add(new TextBlock { Text = Loc.T(key), FontWeight = FontWeights.SemiBold });
        Label("ui.projectName"); panel.Children.Add(nameBox);
        Label("ui.projectFolder"); panel.Children.Add(dirText); panel.Children.Add(change);
        if (mode == Mode.New) { Label("ui.tempo"); panel.Children.Add(bpmBox); }
        panel.Children.Add(note);
        panel.Children.Add(err);
        var ok = new Button { Content = Loc.T(mode == Mode.New ? "ui.create" : "ui.save"), IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3) };
        var cancel = new Button { Content = Loc.T("ui.cancel"), IsCancel = true, MinWidth = 80, Padding = new Thickness(8, 3, 8, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        var w = new Window
        {
            Title = Loc.T(mode == Mode.New ? "menu.newProject" : "menu.saveAs").TrimEnd('…', '.'), Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = owner == null,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            FontFamily = new FontFamily("Yu Gothic UI, Segoe UI"), FontSize = 13,
            FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        if (owner != null) w.Owner = owner;
        change.Click += (_, _) =>
        {
            var f = new OpenFolderDialog { InitialDirectory = Directory.Exists(dir) ? dir : "" };
            if (f.ShowDialog(w) == true) { dir = f.FolderName; dirText.Text = dir; UpdateNote(); }
        };
        Result? result = null;
        ok.Click += (_, _) =>
        {
            string n = nameBox.Text.Trim();
            if (n.Length == 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { err.Text = Loc.T("err.projectName", n); return; }
            string target = Path.Combine(dir, n);
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) { err.Text = Loc.T("err.exists", target); return; }
            double bpm = 120;
            if (mode == Mode.New && (!double.TryParse(bpmBox.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out bpm) || bpm < 20 || bpm > 400))
            { err.Text = Loc.T("err.tempoRange"); return; }
            result = new Result(n, dir, bpm);
            w.DialogResult = true;
        };
        nameBox.Loaded += (_, _) => { nameBox.Focus(); nameBox.SelectAll(); };
        return w.ShowDialog() == true ? result : null;
    }
}
