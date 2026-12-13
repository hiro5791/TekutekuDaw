using System.Windows;
using System.Windows.Media;

namespace Tekuteku.Daw;

public class ArrangeLayout : TimelineLayout
{
    public double TrackH = 54;
    public int TrackCount = 1;
    public double Height => TopH + (TrackCount + 1) * TrackH;
    public double Y(int index) => TopH + index * TrackH;
    public int TrackAt(double y) => (int)Math.Floor((y - TopH) / TrackH);

    public ArrangeLayout() { PxPerBeat = 14; }
}

/// <summary>編曲画面の絵：トラックを縦に並べ、クリップを横に置く。</summary>
public static class ArrangePainter
{
    static readonly Brush RowAlt = Theme.B("#F8F9FB"), HeaderBg = Theme.B("#F3F4F6"), HeaderSel = Theme.B("#E0EAFF");
    static readonly Brush MuteOn = Theme.B("#F59E0B"), SoloOn = Theme.B("#22C55E"), BoxOff = Theme.B("#FFFFFF");
    static readonly Pen RowLine = Theme.P("#E5E7EB"), BoxEdge = Theme.P("#9CA3AF"), PreviewEdge = Theme.P("#111827", 2);

    static Brush Tint(Brush b, byte alpha)
    {
        var c = ((SolidColorBrush)b).Color;
        var r = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        r.Freeze();
        return r;
    }

    public static void Draw(DrawingContext dc, Project p, ArrangeLayout L, string? selClipId = null, Rect? preview = null)
    {
        L.TrackCount = p.Tracks.Count;
        double bottom = L.Height;
        dc.DrawRectangle(Theme.White, null, new Rect(L.LeftW, 0, L.Width - L.LeftW, bottom));
        for (int i = 0; i <= p.Tracks.Count; i++)
        {
            if (i % 2 == 1) dc.DrawRectangle(RowAlt, null, new Rect(L.LeftW, L.Y(i), L.Width - L.LeftW, L.TrackH));
            dc.DrawLine(RowLine, new Point(L.LeftW, L.Y(i + 1)), new Point(L.Width, L.Y(i + 1)));
        }
        TimelinePainter.DrawLines(dc, p, L, L.TopH, bottom);
        for (int ti = 0; ti < p.Tracks.Count; ti++)
        {
            var t = p.Tracks[ti];
            foreach (var c in t.Clips) DrawClip(dc, t, ti, c, L, c.Id == selClipId);
        }
        if (preview is Rect pr) dc.DrawRoundedRectangle(null, PreviewEdge, pr, 4, 4);
        TimelinePainter.DrawHeader(dc, p, L);
    }

    public static Rect ClipRect(ArrangeLayout L, int trackIndex, Clip c) =>
        new(L.X(c.Start) + 1, L.Y(trackIndex) + 3, Math.Max(4, c.Length * L.PxPerBeat - 2), L.TrackH - 6);

    static void DrawClip(DrawingContext dc, Track t, int ti, Clip c, ArrangeLayout L, bool selected)
    {
        var col = Theme.TrackBrush(ti);
        var r = ClipRect(L, ti, c);
        dc.DrawRoundedRectangle(Tint(col, 0x40), selected ? Theme.SelectedEdge : new Pen(col, 1.2), r, 4, 4);
        dc.PushClip(new RectangleGeometry(r));
        dc.DrawRectangle(Tint(col, 0xC0), null, new Rect(r.X, r.Y, r.Width, 15));
        string name = string.IsNullOrEmpty(c.Name) ? t.Name : c.Name;
        dc.DrawText(Theme.Ft(c.Loop > 0 ? "⟳ " + name : name, 10.5, Theme.TextLight, true), new Point(r.X + 4, r.Y));

        var notes = c.Expand().ToList();
        if (notes.Count > 0)
        {
            int lo = notes.Min(n => n.Note.Pitch), hi = notes.Max(n => n.Note.Pitch);
            double area = r.Height - 19, rowH = Math.Clamp(area / Math.Max(1, hi - lo + 1), 1.5, 5);
            double span = (hi - lo + 1) * rowH, y0 = r.Y + 17 + (area - span) / 2;
            var solid = Tint(col, 0xFF);
            var ghost = Tint(col, 0x80);
            foreach (var (n, rel, len, g) in notes)
            {
                double y = y0 + (hi - n.Pitch) * rowH;
                dc.DrawRectangle(g ? ghost : solid, null, new Rect(L.X(c.Start + rel), y, Math.Max(1.5, len * L.PxPerBeat - 1), Math.Max(1.5, rowH - 0.5)));
            }
        }
        if (c.Loop > 0)
            for (double b = c.Loop; b < c.Length - 1e-9; b += c.Loop)
                dc.DrawLine(Theme.Dash, new Point(L.X(c.Start + b), r.Y + 15), new Point(L.X(c.Start + b), r.Bottom));
        dc.Pop();
    }

    // ---- 左のトラック名の欄 ----

    public static Rect MuteRect(ArrangeLayout L, int i, double width) => new(width - 52, L.Y(i) + L.TrackH - 24, 20, 18);
    public static Rect SoloRect(ArrangeLayout L, int i, double width) => new(width - 28, L.Y(i) + L.TrackH - 24, 20, 18);

    public static void DrawTrackHeaders(DrawingContext dc, Project p, ArrangeLayout L, double width, string? selTrackId)
    {
        L.TrackCount = p.Tracks.Count;
        dc.DrawRectangle(HeaderBg, null, new Rect(0, 0, width, L.Height));
        for (int i = 0; i < p.Tracks.Count; i++)
        {
            var t = p.Tracks[i];
            double y = L.Y(i);
            if (t.Id == selTrackId) dc.DrawRectangle(HeaderSel, null, new Rect(0, y, width, L.TrackH));
            dc.DrawRectangle(Theme.TrackBrush(i), null, new Rect(0, y + 3, 5, L.TrackH - 6));
            dc.PushClip(new RectangleGeometry(new Rect(0, y, width - 56, L.TrackH)));
            dc.DrawText(Theme.Ft(t.Name, 12.5, Theme.Text, true), new Point(11, y + 6));
            dc.Pop();
            dc.DrawText(Theme.Ft(Synth.DisplayName(t.Instrument), 11, Theme.TextSub), new Point(11, y + 28));
            Box(dc, MuteRect(L, i, width), "M", t.Mute ? MuteOn : BoxOff, t.Mute);
            Box(dc, SoloRect(L, i, width), "S", t.Solo ? SoloOn : BoxOff, t.Solo);
            dc.DrawLine(RowLine, new Point(0, y + L.TrackH), new Point(width, y + L.TrackH));
        }
        dc.DrawRectangle(Theme.RulerBg, Theme.HeaderEdge, new Rect(0, L.StickyTop, width, L.TopH));
    }

    static void Box(DrawingContext dc, Rect r, string s, Brush fill, bool on)
    {
        dc.DrawRoundedRectangle(fill, BoxEdge, r, 3, 3);
        var ft = Theme.Ft(s, 11, on ? Theme.TextLight : Theme.Text, true);
        dc.DrawText(ft, new Point(r.X + (r.Width - ft.Width) / 2, r.Y + (r.Height - ft.Height) / 2));
    }

    /// <summary>編曲画面を PNG に書き出す。STA スレッドで呼ぶこと。</summary>
    public static void ExportPng(Project p, string path)
    {
        const double headerW = 150;
        var L = new ArrangeLayout { LeftW = headerW, TrackCount = p.Tracks.Count };
        double end = Math.Max(p.LengthBeats, p.NotesEnd);
        L.Beats = Math.Max(p.BarAt(0).Length * 4, p.CeilBar(Math.Max(end, 1e-6)) + p.BarAt(end).Length);
        L.PxPerBeat = Math.Clamp(1500 / L.Beats, 4, 30);
        Theme.Render(dc =>
        {
            Draw(dc, p, L);
            var H = new ArrangeLayout { TrackCount = p.Tracks.Count, PxPerBeat = L.PxPerBeat };
            DrawTrackHeaders(dc, p, H, headerW, null);
        }, L.Width, L.Height, path);
    }
}
