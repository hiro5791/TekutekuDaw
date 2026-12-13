using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>
/// オートメーションを書く窓。項目を選び、「小節:拍 = 値」を1行に1つずつ書く。
/// OK で setAutomation（daw automation と同じ操作）を返す。
/// </summary>
public static class AutomationDialog
{
    public static JsonObject? Show(Window owner, Project p, string ownerId, double cursor)
    {
        var items = p.AutoParams(ownerId);
        if (items.Count == 0) return null;
        bool Has(string prm) => p.Automations.Any(a => a.Owner == ownerId && a.Param == prm && a.Points.Count > 0);
        string Text(string prm) => string.Join("\n", p.Automations.FirstOrDefault(a => a.Owner == ownerId && a.Param == prm)?.Points
            .Select(x => $"{p.FormatPos(x.Beat)} = {Loc.N(x.Value)}") ?? []);

        var combo = new ComboBox { ItemsSource = items.Select(x => (Has(x.Param) ? "● " : "") + x.Label).ToList(), Margin = new Thickness(0, 4, 0, 8), MinWidth = 320 };
        combo.SelectedIndex = Math.Max(0, items.FindIndex(x => Has(x.Param)));
        var range = new TextBlock { Foreground = Brushes.DimGray, FontSize = 12 };
        var box = new TextBox
        {
            AcceptsReturn = true, Height = 180, Width = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas, Yu Gothic UI"), Margin = new Thickness(0, 4, 0, 6), Padding = new Thickness(3),
        };
        var add = new Button { Content = Loc.T("ui.autoAddHere"), Padding = new Thickness(8, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Left };
        int shown = -1;
        var edited = new Dictionary<int, string>();
        void Show()
        {
            if (shown >= 0) edited[shown] = box.Text;
            shown = combo.SelectedIndex;
            var it = items[shown];
            range.Text = Loc.T("ui.autoRange", Loc.N(it.Min), Loc.N(it.Max), Loc.N(Math.Round(it.Current, 3)));
            box.Text = edited.TryGetValue(shown, out var t) ? t : Text(it.Param);
        }
        combo.SelectionChanged += (_, _) => Show();
        add.Click += (_, _) =>
        {
            var it = items[combo.SelectedIndex];
            string line = $"{p.FormatPos(cursor)} = {Loc.N(Math.Round(it.Current, 3))}";
            box.Text = box.Text.TrimEnd() + (box.Text.Trim().Length > 0 ? "\n" : "") + line;
        };
        Show();

        var ok = new Button { Content = Loc.T("ui.ok"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3) };
        var clear = new Button { Content = Loc.T("ui.autoClear"), MinWidth = 80, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3) };
        var cancel = new Button { Content = Loc.T("ui.cancel"), IsCancel = true, MinWidth = 80, Padding = new Thickness(8, 3, 8, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(clear); buttons.Children.Add(cancel);
        var err = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = Loc.T("ui.autoFor", p.OwnerName(ownerId)), FontWeight = FontWeights.SemiBold });
        panel.Children.Add(combo);
        panel.Children.Add(new TextBlock { Text = Loc.T("ui.autoHelp"), TextWrapping = TextWrapping.Wrap, MaxWidth = 320, FontSize = 12 });
        panel.Children.Add(range);
        panel.Children.Add(box);
        panel.Children.Add(add);
        panel.Children.Add(err);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = Loc.T("ui.autoTitle"), Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            FontFamily = owner.FontFamily, FontSize = owner.FontSize,
            FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };

        JsonObject? result = null;
        JsonObject Op(JsonArray pts)
        {
            var o = new JsonObject { ["op"] = "setAutomation", ["param"] = items[combo.SelectedIndex].Param, ["points"] = pts };
            if (ownerId == "master") o["master"] = true;
            else if (p.Buses.Any(b => b.Id == ownerId)) o["bus"] = ownerId;
            else o["track"] = ownerId;
            return o;
        }
        ok.Click += (_, _) =>
        {
            try
            {
                var pts = new JsonArray();
                foreach (string raw in box.Text.Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.Length == 0) continue;
                    var kv = line.Split('=', 2);
                    if (kv.Length != 2 || !double.TryParse(kv[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
                        throw new DawException(Loc.T("err.autoPoint", line));
                    pts.Add(new JsonObject { ["at"] = p.ParsePos(kv[0].Trim()), ["value"] = v });
                }
                result = Op(pts);
                w.DialogResult = true;
            }
            catch (DawException ex) { err.Text = ex.Message; }
        };
        clear.Click += (_, _) => { result = Op([]); w.DialogResult = true; };
        return w.ShowDialog() == true ? result : null;
    }
}
