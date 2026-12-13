using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Tekuteku.Daw;

public class RollLayout
{
    public double PxPerBeat = 40, RowH = 14, KeysW = 0, HeaderH = 0, Beats = 64;
    public int PitchLo = 24, PitchHi = 108;   // 両端を含む
    public double Width => KeysW + Beats * PxPerBeat;
    public double Height => HeaderH + (PitchHi - PitchLo + 1) * RowH;
    public double X(double beat) => KeysW + beat * PxPerBeat;
    public double Y(int pitch) => HeaderH + (PitchHi - pitch) * RowH;
    public double BeatAt(double x) => (x - KeysW) / PxPerBeat;
    public int PitchAt(double y) => PitchHi - (int)Math.Floor((y - HeaderH) / RowH);
}

/// <summary>ピアノロールの絵。画面と PNG の書き出しで同じものを使う。</summary>
public static class PianoRollPainter
{
    static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    static Pen P(string hex, double w = 1)
    {
        var p = new Pen(B(hex), w);
        p.Freeze();
        return p;
    }

    static readonly Typeface Face = new("Yu Gothic UI");
    static readonly Brush White = B("#FFFFFF"), BlackRow = B("#EEF1F5"), Text = B("#333A44"), TextLight = B("#FFFFFF");
    static readonly Brush UserNote = B("#3B82F6"), ClaudeNote = B("#F97316"), OtherNote = B("#C3C9D2");
    static readonly Pen BeatLine = P("#E1E5EA"), BarLine = P("#9AA3AF"), OctaveLine = P("#C9CFD8"), NoteEdge = P("#1F2937", 0.8);
    static readonly Brush[] Palette = [B("#3B82F6"), B("#F97316"), B("#10B981"), B("#A855F7"), B("#EF4444"), B("#EAB308"), B("#06B6D4"), B("#EC4899")];

    public static Brush TrackBrush(int index) => Palette[index % Palette.Length];

    static FormattedText Ft(string s, double size, Brush brush) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush, 1.0);

    /// <summary>
    /// マス目と音を描く。sel があればそのトラックを主役にして「誰が置いたか」で色分けし、
    /// ほかのトラックは灰色にする。sel が無ければトラックごとに色を変える。
    /// </summary>
    public static void Draw(DrawingContext dc, Project p, Track? sel, RollLayout L)
    {
        double gridW = L.Beats * L.PxPerBeat;
        dc.DrawRectangle(White, null, new Rect(0, 0, L.Width, L.Height));
        for (int pitch = L.PitchLo; pitch <= L.PitchHi; pitch++)
        {
            double y = L.Y(pitch);
            if (Pitch.IsBlack(pitch)) dc.DrawRectangle(BlackRow, null, new Rect(L.KeysW, y, gridW, L.RowH));
            if (pitch % 12 == 0) dc.DrawLine(OctaveLine, new Point(L.KeysW, y + L.RowH), new Point(L.KeysW + gridW, y + L.RowH));
        }
        int perBar = Math.Max(1, p.TimeSig[0]);
        for (int b = 0; b <= (int)L.Beats; b++)
        {
            double x = Math.Round(L.X(b)) + 0.5;
            dc.DrawLine(b % perBar == 0 ? BarLine : BeatLine, new Point(x, L.HeaderH), new Point(x, L.Height));
            if (L.HeaderH > 0 && b % perBar == 0 && b < L.Beats)
                dc.DrawText(Ft((b / perBar + 1).ToString(), 11, Text), new Point(x + 3, L.HeaderH - 15));
        }

        for (int ti = 0; ti < p.Tracks.Count; ti++)
        {
            var t = p.Tracks[ti];
            if (sel != null && t != sel) DrawNotes(dc, t, L, _ => OtherNote, false);
        }
        for (int ti = 0; ti < p.Tracks.Count; ti++)
        {
            var t = p.Tracks[ti];
            if (sel == null) { var br = TrackBrush(ti); DrawNotes(dc, t, L, _ => br, true); }
            else if (t == sel) DrawNotes(dc, t, L, n => n.By == "claude" ? ClaudeNote : UserNote, true);
        }

        if (L.HeaderH >= 30 && sel == null)
        {
            double x = L.KeysW + 4;
            for (int ti = 0; ti < p.Tracks.Count; ti++)
            {
                var ft = Ft("■ " + p.Tracks[ti].Name, 12, TrackBrush(ti));
                dc.DrawText(ft, new Point(x, 1));
                x += ft.Width + 14;
            }
        }
        if (L.KeysW > 0) DrawKeys(dc, L, L.KeysW);
    }

    static void DrawNotes(DrawingContext dc, Track t, RollLayout L, Func<Note, Brush> brush, bool label)
    {
        foreach (var n in t.Notes)
        {
            if (n.Pitch < L.PitchLo || n.Pitch > L.PitchHi) continue;
            var r = new Rect(L.X(n.Start) + 0.5, L.Y(n.Pitch) + 0.5, Math.Max(3, n.Length * L.PxPerBeat - 1), L.RowH - 1);
            dc.DrawRoundedRectangle(brush(n), label ? NoteEdge : null, r, 2, 2);
            if (label && r.Width >= 26 && L.RowH >= 12)
                dc.DrawText(Ft(Pitch.Name(n.Pitch), 9.5, TextLight), new Point(r.X + 3, r.Y));
        }
    }

    /// <summary>左端の鍵盤（音の名前つき）。</summary>
    public static void DrawKeys(DrawingContext dc, RollLayout L, double width)
    {
        for (int pitch = L.PitchLo; pitch <= L.PitchHi; pitch++)
        {
            double y = L.Y(pitch);
            bool black = Pitch.IsBlack(pitch);
            dc.DrawRectangle(black ? Text : White, BeatLine, new Rect(0, y, width, L.RowH));
            if (L.RowH >= 12 && (!black || width >= 50))
                dc.DrawText(Ft(Pitch.Name(pitch), pitch % 12 == 0 ? 10.5 : 9, black ? TextLight : Text), new Point(4, y));
        }
    }

    /// <summary>ピアノロールを PNG に書き出す。音のある範囲だけを切り出す。STA スレッドで呼ぶこと。</summary>
    public static void ExportPng(Project p, Track? sel, string path)
    {
        var notes = (sel != null ? sel.Notes : p.Tracks.SelectMany(t => t.Notes)).ToList();
        int lo = notes.Count > 0 ? notes.Min(n => n.Pitch) - 3 : 57;
        int hi = notes.Count > 0 ? notes.Max(n => n.Pitch) + 3 : 76;
        int perBar = Math.Max(1, p.TimeSig[0]);
        double beats = Math.Max(perBar * 2, Math.Ceiling(p.LengthBeats / perBar) * perBar);
        var L = new RollLayout
        {
            PitchLo = Math.Max(0, lo), PitchHi = Math.Min(127, hi), Beats = beats,
            KeysW = 52, HeaderH = 34, RowH = 16, PxPerBeat = Math.Clamp(1600 / beats, 12, 60),
        };
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) Draw(dc, p, sel, L);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(L.Width) + 1, (int)Math.Ceiling(L.Height) + 1, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        SavePng(bmp, path);
    }

    public static void SavePng(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
