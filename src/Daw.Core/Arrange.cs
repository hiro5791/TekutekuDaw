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

    static readonly Brush AutoDot = Freeze(new SolidColorBrush(Color.FromRgb(0x7C, 0x3A, 0xED)));
    static readonly Pen AutoPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xC0, 0x7C, 0x3A, 0xED))), 1.6));
    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public static void Draw(DrawingContext dc, Project p, ArrangeLayout L, string? selClipId = null, Rect? preview = null,
                            ICollection<string>? sel = null, IEnumerable<Rect>? previews = null)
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
            foreach (var c in t.Clips) DrawClip(dc, t, ti, c, L, c.Id == selClipId || sel?.Contains(c.Id) == true, p);
        }
        // オートメーション：トラックの行の上に、値の変化を線で重ねる（行の高さを最小〜最大に当てる）
        for (int ti = 0; ti < p.Tracks.Count; ti++)
        {
            var t = p.Tracks[ti];
            var autos = p.Automations.Where(a => a.Owner == t.Id && a.Points.Count > 0).ToList();
            if (autos.Count == 0) continue;
            var infos = p.AutoParams(t.Id);
            double top = L.Y(ti) + 6, h = L.TrackH - 12;
            foreach (var a in autos)
            {
                var info = infos.FirstOrDefault(x => x.Param == a.Param);
                if (info == null) continue;
                double Yv(double v) => top + h * (1 - (v - info.Min) / Math.Max(1e-9, info.Max - info.Min));
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(L.LeftW, Yv(a.Points[0].Value)), false, false);
                    foreach (var pt in a.Points) ctx.LineTo(new Point(L.X(pt.Beat), Yv(pt.Value)), true, false);
                    ctx.LineTo(new Point(L.Width, Yv(a.Points[^1].Value)), true, false);
                }
                dc.DrawGeometry(null, AutoPen, g);
                foreach (var pt in a.Points) dc.DrawEllipse(AutoDot, null, new Point(L.X(pt.Beat), Yv(pt.Value)), 3, 3);
                var ft = new FormattedText(info.Label, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Theme.Face, 10, AutoDot, 1.0);
                // クリップの名前と重ならないよう、線が上のほうにあるときは線の下に書く
                double y0 = Yv(a.Points[0].Value);
                dc.DrawText(ft, new Point(L.X(a.Points[0].Beat) + 5, y0 - 13 < top + 14 ? y0 + 2 : y0 - 13));
            }
        }
        if (preview is Rect pr) dc.DrawRoundedRectangle(null, PreviewEdge, pr, 4, 4);
        if (previews != null) foreach (var r in previews) dc.DrawRoundedRectangle(null, PreviewEdge, r, 4, 4);
        TimelinePainter.DrawHeader(dc, p, L);
    }

    public static Rect ClipRect(ArrangeLayout L, int trackIndex, Clip c) =>
        new(L.X(c.Start) + 1, L.Y(trackIndex) + 3, Math.Max(4, c.Length * L.PxPerBeat - 2), L.TrackH - 6);

    static void DrawClip(DrawingContext dc, Track t, int ti, Clip c, ArrangeLayout L, bool selected, Project p)
    {
        var col = Theme.TrackBrush(ti);
        var r = ClipRect(L, ti, c);
        dc.DrawRoundedRectangle(Tint(col, 0x40), selected ? Theme.SelectedEdge : new Pen(col, 1.2), r, 4, 4);
        dc.PushClip(new RectangleGeometry(r));
        dc.DrawRectangle(Tint(col, 0xC0), null, new Rect(r.X, r.Y, r.Width, 15));
        string name = string.IsNullOrEmpty(c.Name) ? t.Name : c.Name;
        dc.DrawText(Theme.Ft(c.Loop > 0 ? "⟳ " + name : name, 10.5, Theme.TextLight, true), new Point(r.X + 4, r.Y));

        if (c.IsAudio) DrawWave(dc, c, r, L, p, Tint(col, 0xFF));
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

    /// <summary>音声のクリップの波形。</summary>
    static void DrawWave(DrawingContext dc, Clip c, Rect r, ArrangeLayout L, Project p, Brush brush)
    {
        AudioCache.Audio au;
        try { au = AudioCache.Load(Synth.Resolve(p.BaseDir, c.Audio!)); }
        catch (DawException) { dc.DrawText(Theme.Ft(Loc.T("ui.audioMissing"), 10, Brushes.Firebrick, false), new Point(r.X + 4, r.Y + 18)); return; }
        var pk = AudioCache.Peaks(au);
        var tm = new TempoMap(p);
        double s0 = tm.Seconds(c.Start), g = Math.Pow(10, c.Gain / 20);
        double mid = r.Y + 16 + (r.Height - 17) / 2, half = (r.Height - 19) / 2;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            int Idx(double x) => (int)((tm.Seconds(Math.Max(0, L.BeatAt(x))) - s0 + c.Offset) * au.Rate / AudioCache.PeakStep);
            int i0 = Idx(r.X);
            for (double x = r.X; x < r.Right; x += 1)
            {
                int i1 = Idx(x + 1);
                float v = 0;
                for (int i = Math.Max(0, i0); i <= Math.Min(pk.Length - 1, i1); i++) v = Math.Max(v, pk[i]);
                i0 = i1;
                double h = Math.Max(0.5, Math.Min(1, Math.Sqrt(v * g)) * half);
                ctx.BeginFigure(new Point(x, mid - h), false, false);
                ctx.LineTo(new Point(x, mid + h), true, false);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, new Pen(brush, 1), geo);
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
            dc.DrawText(Theme.Ft(Synth.TrackSoundName(t), 11, Theme.TextSub), new Point(11, y + 28));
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
