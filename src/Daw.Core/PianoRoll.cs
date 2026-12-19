using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Tekuteku.Daw;

/// <summary>色と文字。画面と画像の書き出しで同じものを使う。</summary>
public static class Theme
{
    public static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static Pen P(string hex, double w = 1)
    {
        var p = new Pen(B(hex), w);
        p.Freeze();
        return p;
    }

    static string _faceFont = "";
    static Typeface _face = null!, _bold = null!;
    /// <summary>描く文字（言語に合わせる：Loc.UiFont）</summary>
    public static Typeface Face { get { Fonts(); return _face; } }
    public static Typeface Bold { get { Fonts(); return _bold; } }
    static void Fonts()
    {
        if (_faceFont == Loc.UiFont) return;
        _faceFont = Loc.UiFont;
        _face = new Typeface(new FontFamily(_faceFont), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _bold = new Typeface(new FontFamily(_faceFont), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    }
    public static readonly Brush White = B("#FFFFFF"), Text = B("#333A44"), TextSub = B("#6B7280"), TextLight = B("#FFFFFF");
    public static readonly Brush UserNote = B("#3B82F6"), ClaudeNote = B("#F97316"), OtherNote = B("#C3C9D2");
    public static readonly Brush UserGhost = B("#A9C8FB"), ClaudeGhost = B("#FBC195");
    public static readonly Brush RowShade = B("#EEF1F5"), OutOfScale = B("#E6E9ED"), RootRow = B("#E3EEFF");
    public static readonly Brush RulerBg = B("#F7F8FA"), ChordLaneBg = B("#FBFAF6"), ChordFill = B("#EDE9FE"), MarkerFill = B("#FDE68A");
    public static readonly Brush ClipTint = B("#143B82F6"), Selected = B("#1F2937");
    public static readonly Brush KeyBlack = B("#2B3038");
    public static readonly Pen BeatLine = P("#E1E5EA"), SubLine = P("#F0F2F5"), BarLine = P("#9AA3AF"), OctaveLine = P("#C9CFD8");
    public static readonly Pen NoteEdge = P("#1F2937", 0.8), HeaderEdge = P("#C9CFD8"), ChordEdge = P("#A78BFA"), MarkerEdge = P("#D97706");
    public static readonly Pen KeyEdge = P("#B8C0CC");
    public static readonly Pen SlurPen = P("#111827", 1.4);
    public static readonly Brush PedalFill = B("#94A3B8");
    public static readonly Pen ClipStart = P("#3B82F6", 1.5), SelectedEdge = P("#111827", 2.5), Dash;
    static readonly Brush[] Palette = [B("#3B82F6"), B("#F97316"), B("#10B981"), B("#A855F7"), B("#EF4444"), B("#EAB308"), B("#06B6D4"), B("#EC4899")];

    static Theme()
    {
        var d = new Pen(B("#80FFFFFF"), 1) { DashStyle = DashStyles.Dash };
        d.Freeze();
        Dash = d;
    }

    public static Brush TrackBrush(int index) => Palette[index % Palette.Length];

    public static FormattedText Ft(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? Bold : Face, size, brush, 1.0);

    public static void SavePng(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    public static void Render(Action<DrawingContext> draw, double w, double h, string path)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(w) + 1, (int)Math.Ceiling(h) + 1, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        SavePng(bmp, path);
    }
}

/// <summary>横軸（時間）の割り付け。上に小節番号・マーカーの帯と、コードの帯がある。</summary>
public class TimelineLayout
{
    public double PxPerBeat = 40, RulerH = 36, ChordH = 22, Beats = 64, LeftW;
    /// <summary>見出しの帯を描く高さ（縦にスクロールしても上に残すため）。</summary>
    public double StickyTop;
    public double TopH => RulerH + ChordH;
    public double X(double beat) => LeftW + beat * PxPerBeat;
    public double BeatAt(double x) => (x - LeftW) / PxPerBeat;
    public double Width => X(Beats);
    public bool InRuler(Point pt) => pt.Y >= StickyTop && pt.Y < StickyTop + RulerH;
    public bool InChordLane(Point pt) => pt.Y >= StickyTop + RulerH && pt.Y < StickyTop + TopH;
}

public static class TimelinePainter
{
    /// <summary>小節線と拍の線（とグリッドの細い線）。</summary>
    public static void DrawLines(DrawingContext dc, Project p, TimelineLayout L, double top, double bottom, double grid = 0)
    {
        foreach (var bar in p.Bars(L.Beats))
        {
            if (bar.Start > L.Beats) break;
            double step = 4.0 / bar.Den;
            if (grid > 0 && grid * L.PxPerBeat >= 7)
                for (double g = grid; g < bar.Length - 1e-9; g += grid)
                    if (Math.Abs(g / step - Math.Round(g / step)) > 1e-6) Line(dc, Theme.SubLine, L.X(bar.Start + g), top, bottom);
            if (step * L.PxPerBeat >= 6)
                for (double b = step; b < bar.Length - 1e-9; b += step) Line(dc, Theme.BeatLine, L.X(bar.Start + b), top, bottom);
            Line(dc, Theme.BarLine, L.X(bar.Start), top, bottom);
        }
    }

    static void Line(DrawingContext dc, Pen pen, double x, double top, double bottom)
    {
        x = Math.Round(x) + 0.5;
        dc.DrawLine(pen, new Point(x, top), new Point(x, bottom));
    }

    /// <summary>上の帯：小節番号・拍子・テンポの変化・マーカー、その下にコード。</summary>
    public static void DrawHeader(DrawingContext dc, Project p, TimelineLayout L, string? selChordId = null)
    {
        double y = L.StickyTop, w = L.Width;
        dc.DrawRectangle(Theme.RulerBg, null, new Rect(L.LeftW, y, w - L.LeftW, L.RulerH));
        dc.DrawRectangle(Theme.ChordLaneBg, null, new Rect(L.LeftW, y + L.RulerH, w - L.LeftW, L.ChordH));

        int prevNum = 0, prevDen = 0;
        double lastLabel = -1e9;
        var labelEnd = new Dictionary<double, double>();   // 小節の頭の番号の右端（テンポの表示をその後ろに置く）
        foreach (var bar in p.Bars(L.Beats))
        {
            if (bar.Start > L.Beats) break;
            double x = Math.Round(L.X(bar.Start)) + 0.5;
            dc.DrawLine(Theme.BarLine, new Point(x, y), new Point(x, y + L.TopH));
            string label = bar.Bar.ToString(CultureInfo.InvariantCulture);
            if (bar.Num != prevNum || bar.Den != prevDen) label += $"  {bar.Num}/{bar.Den}";
            if (x - lastLabel >= 22 || bar.Num != prevNum || bar.Den != prevDen)
            {
                var ft = Theme.Ft(label, 11, Theme.Text);
                dc.DrawText(ft, new Point(x + 3, y + 2));
                labelEnd[bar.Start] = x + 3 + ft.Width;
                lastLabel = x;
            }
            prevNum = bar.Num; prevDen = bar.Den;
        }
        foreach (var t in p.Tempos)
        {
            double tx = labelEnd.TryGetValue(t.Beat, out double e) ? e + 8 : L.X(t.Beat) + 3;
            dc.DrawText(Theme.Ft("♩=" + Loc.N(t.Bpm), 10, Theme.TextSub), new Point(tx, y + 3));
        }
        foreach (var k in p.KeyChanges)
        {
            double kb;
            try { kb = p.BarStart(k.Bar); } catch (DawException) { continue; }
            if (kb > L.Beats) continue;
            double kx = labelEnd.TryGetValue(kb, out double e2) ? e2 + 8 : L.X(kb) + 3;
            if (p.Tempos.Any(t => Math.Abs(t.Beat - kb) < 1e-9)) kx += 48;
            dc.DrawText(Theme.Ft(Loc.T("ui.keyAt", k.Key), 10, Theme.Text, true), new Point(kx, y + 3));
        }
        foreach (var m in p.Markers)
        {
            var ft = Theme.Ft(m.Name, 11, Theme.Text, true);
            var r = new Rect(L.X(m.Start), y + 18, ft.Width + 8, 17);
            dc.DrawRoundedRectangle(Theme.MarkerFill, Theme.MarkerEdge, r, 2, 2);
            dc.DrawText(ft, new Point(r.X + 4, r.Y + 1));
        }
        foreach (var ch in p.Chords)
        {
            var r = new Rect(L.X(ch.Start) + 1, y + L.RulerH + 2, Math.Max(4, ch.Length * L.PxPerBeat - 2), L.ChordH - 4);
            dc.DrawRoundedRectangle(Theme.ChordFill, ch.Id == selChordId ? Theme.SelectedEdge : Theme.ChordEdge, r, 3, 3);
            dc.PushClip(new RectangleGeometry(r));
            dc.DrawText(Theme.Ft(ch.Name, 12, Theme.Text, true), new Point(r.X + 4, r.Y));
            dc.Pop();
        }
        dc.DrawLine(Theme.HeaderEdge, new Point(L.LeftW, y + L.RulerH), new Point(w, y + L.RulerH));
        dc.DrawLine(Theme.HeaderEdge, new Point(L.LeftW, y + L.TopH), new Point(w, y + L.TopH));
    }

    /// <summary>マーカーの札の範囲（クリックの判定用）。</summary>
    public static Marker? MarkerAt(Project p, TimelineLayout L, Point pt)
    {
        if (pt.Y < L.StickyTop + 18 || pt.Y > L.StickyTop + L.RulerH) return null;
        foreach (var m in Enumerable.Reverse(p.Markers))
        {
            double w = Theme.Ft(m.Name, 11, Theme.Text, true).Width + 8;
            if (pt.X >= L.X(m.Start) && pt.X <= L.X(m.Start) + w) return m;
        }
        return null;
    }
}

public class RollLayout : TimelineLayout
{
    public double RowH = 14;
    /// <summary>上から順に並べる音の高さ。</summary>
    public int[] Rows = Range(24, 108);
    public bool Drum;
    public double Height => TopH + Rows.Length * RowH;
    public int RowOf(int pitch) => Array.IndexOf(Rows, pitch);
    public double Y(int pitch) => TopH + RowOf(pitch) * RowH;
    public int PitchAt(double y)
    {
        int i = (int)Math.Floor((y - TopH) / RowH);
        return i >= 0 && i < Rows.Length ? Rows[i] : -1;
    }

    public static int[] Range(int lo, int hi) => [.. Enumerable.Range(lo, hi - lo + 1).Reverse()];

    /// <summary>ドラムの行：決まった並びに、トラックで使っているほかの音を足す。</summary>
    public static int[] DrumRows(Track? t)
    {
        var rows = Drums.Kit.Select(k => k.Pitch).ToList();
        if (t != null)
            foreach (int p in t.Placed().Select(n => n.Pitch).Distinct().OrderByDescending(x => x))
                if (!rows.Contains(p)) rows.Insert(0, p);
        return [.. rows];
    }
}

/// <summary>ピアノロールの絵。画面と PNG の書き出しで同じものを使う。</summary>
public static class PianoRollPainter
{
    /// <summary>
    /// マス目と音を描く。sel があればそのトラックを主役にして「誰が置いたか」で色分けし、
    /// ほかのトラックは灰色にする。sel が無ければトラックごとに色を変える。
    /// </summary>
    public static void Draw(DrawingContext dc, Project p, Track? sel, RollLayout L, bool showScale = true, double grid = 0, string? selChordId = null)
    {
        double gridW = L.Beats * L.PxPerBeat, top = L.TopH, bottom = L.Height;
        dc.DrawRectangle(Theme.White, null, new Rect(L.LeftW, 0, gridW, L.Height));
        // 調の音の色分けは、転調があれば調の区間ごとに
        foreach (var (segS, segE, key) in p.KeySegments(L.Beats))
        {
            bool[]? scale = null;
            int root = -1;
            if (showScale && !L.Drum)
                try { scale = Scales.Members(key); root = Scales.Parse(key).Root; } catch (DawException) { }
            double x0 = L.X(segS), w = (segE - segS) * L.PxPerBeat;
            for (int i = 0; i < L.Rows.Length; i++)
            {
                int pitch = L.Rows[i];
                double y = top + i * L.RowH;
                Brush? bg = L.Drum ? (i % 2 == 1 ? Theme.RowShade : null)
                    : scale != null ? (pitch % 12 == root ? Theme.RootRow : scale[pitch % 12] ? null : Theme.OutOfScale)
                    : Pitch.IsBlack(pitch) ? Theme.RowShade : null;
                if (bg != null) dc.DrawRectangle(bg, null, new Rect(x0, y, w, L.RowH));
            }
        }
        for (int i = 0; i < L.Rows.Length; i++)
        {
            int pitch = L.Rows[i];
            double y = top + i * L.RowH;
            if (!L.Drum && pitch % 12 == 0) dc.DrawLine(Theme.OctaveLine, new Point(L.LeftW, y + L.RowH), new Point(L.LeftW + gridW, y + L.RowH));
        }
        if (sel != null)
            foreach (var c in sel.Clips)
            {
                dc.DrawRectangle(Theme.ClipTint, null, new Rect(L.X(c.Start), top, c.Length * L.PxPerBeat, bottom - top));
                dc.DrawLine(Theme.ClipStart, new Point(L.X(c.Start), top), new Point(L.X(c.Start), bottom));
            }
        TimelinePainter.DrawLines(dc, p, L, top, bottom, grid);

        if (sel != null && !L.Drum)
            foreach (var t in p.Tracks)
                if (t != sel && !t.IsDrums) DrawNotes(dc, t, L, _ => Theme.OtherNote, false);
        for (int ti = 0; ti < p.Tracks.Count; ti++)
        {
            var t = p.Tracks[ti];
            if (sel == null) { var br = Theme.TrackBrush(ti); DrawNotes(dc, t, L, _ => br, true); }
            else if (t == sel)
            {
                DrawNotes(dc, t, L, n => n.Note.By == "claude" ? (n.Ghost ? Theme.ClaudeGhost : Theme.ClaudeNote) : (n.Ghost ? Theme.UserGhost : Theme.UserNote), !L.Drum);
                if (!L.Drum) DrawStyles(dc, t, L);
            }
        }

        TimelinePainter.DrawHeader(dc, p, L, selChordId);
        if (sel?.Pedal is { Count: > 0 } ped && !L.Drum)
        {
            // ペダル：時間の帯のすぐ下に、踏んでいる区間を細い帯で
            double py = L.StickyTop + L.TopH + 1;
            foreach (var r in ped)
            {
                var rr = new Rect(L.X(r.Start) + 1, py, Math.Max(2, (r.End - r.Start) * L.PxPerBeat - 2), 5);
                dc.DrawRectangle(Theme.PedalFill, null, rr);
                if (rr.Width >= 30) dc.DrawText(Theme.Ft("Ped.", 9, Theme.TextSub), new Point(rr.X + 2, py + 5));
            }
        }
        if (L.LeftW > 0)
        {
            double sticky = L.StickyTop;
            L.StickyTop = 0;
            DrawKeys(dc, L, L.LeftW);
            L.StickyTop = sticky;
        }
    }

    static void DrawNotes(DrawingContext dc, Track t, RollLayout L, Func<PlacedNote, Brush> brush, bool label)
    {
        foreach (var n in t.Placed())
        {
            if (L.RowOf(n.Pitch) < 0) continue;
            var r = new Rect(L.X(n.Start) + 0.5, L.Y(n.Pitch) + 0.5, Math.Max(3, n.Length * L.PxPerBeat - 1), L.RowH - 1);
            dc.DrawRoundedRectangle(brush(n), n.Ghost ? null : Theme.NoteEdge, r, 2, 2);
            if (label && r.Width >= 26 && L.RowH >= 12)
                dc.DrawText(Theme.Ft(Pitch.Name(n.Pitch), 9.5, Theme.TextLight), new Point(r.X + 3, r.Y));
        }
    }

    /// <summary>奏法の印（音の右端）とスラー（次の音への弧）。</summary>
    static void DrawStyles(DrawingContext dc, Track t, RollLayout L)
    {
        var list = t.Placed().OrderBy(n => n.Start).ToList();
        foreach (var n in list)
        {
            if (L.RowOf(n.Pitch) < 0) continue;
            double x = L.X(n.End), y = L.Y(n.Pitch);
            if (n.Note.Art is { } art)
            {
                string mark = art switch { "staccato" => "•", "accent" => ">", _ => "–" };
                var ft = Theme.Ft(mark, 10, Theme.Text, true);
                dc.DrawText(ft, new Point(x - ft.Width - 3, y + (L.RowH - ft.Height) / 2));
            }
            // スラーの行き先：次に鳴らし始める音のうち、高さのいちばん近い音
            var nextStart = list.Where(m => m.Start > n.Start + 1e-9).Select(m => m.Start).DefaultIfEmpty(-1).Min();
            if (n.Note.Slur && nextStart >= 0 && list.Where(m => Math.Abs(m.Start - nextStart) < 1e-9).OrderBy(m => Math.Abs(m.Pitch - n.Pitch)).First() is var nx && L.RowOf(nx.Pitch) >= 0)
            {
                var a = new Point(L.X(n.Start) + Math.Min(8, n.Length * L.PxPerBeat / 2), y);
                var b = new Point(L.X(nx.Start) + Math.Min(8, nx.Length * L.PxPerBeat / 2), L.Y(nx.Pitch));
                double lift = Math.Clamp(Math.Abs(b.X - a.X) * 0.25, 6, 22);
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(a, false, false);
                    c.BezierTo(new Point(a.X + (b.X - a.X) / 3, Math.Min(a.Y, b.Y) - lift), new Point(a.X + 2 * (b.X - a.X) / 3, Math.Min(a.Y, b.Y) - lift), b, true, false);
                }
                dc.DrawGeometry(null, Theme.SlurPen, g);
            }
        }
    }

    /// <summary>左端の鍵盤（音の名前つき）。ドラムのときは楽器の名前。</summary>
    public static void DrawKeys(DrawingContext dc, RollLayout L, double width)
    {
        if (L.Drum)
        {
            for (int i = 0; i < L.Rows.Length; i++)
            {
                double y = L.TopH + i * L.RowH;
                dc.DrawRectangle(Theme.White, Theme.BeatLine, new Rect(0, y, width, L.RowH));
                dc.DrawText(Theme.Ft(Drums.Name(L.Rows[i]), 11, Theme.Text), new Point(5, y + (L.RowH - 15) / 2));
            }
        }
        else DrawPianoKeys(dc, L, width);
        dc.DrawRectangle(Theme.RulerBg, Theme.HeaderEdge, new Rect(0, L.StickyTop, width, L.TopH));
    }

    /// <summary>
    /// ピアノの鍵盤の形で描く。黒鍵は白鍵より短く、白鍵は隣の黒鍵の後ろまで伸びる
    /// （ミとファ、シとドのあいだだけは白鍵どうしが直接となり合う）。音の行の位置は変えない。
    /// </summary>
    static void DrawPianoKeys(DrawingContext dc, RollLayout L, double width)
    {
        int n = L.Rows.Length;
        double top = L.TopH, h = L.RowH, blackW = Math.Round(width * 0.62);
        bool Black(int i) => i >= 0 && i < n && Pitch.IsBlack(L.Rows[i]);
        dc.DrawRectangle(Theme.White, null, new Rect(0, top, width, n * h));
        // 白鍵どうしの境目：黒鍵をはさむところは黒鍵の真ん中、はさまないところは行の境目
        for (int i = 0; i < n; i++)
        {
            if (Black(i)) continue;
            double y = top + (i + 1) * h + (Black(i + 1) ? h / 2 : 0);
            if (i + 1 < n) dc.DrawLine(Theme.KeyEdge, new Point(0, y), new Point(width, y));
        }
        for (int i = 0; i < n; i++)
        {
            int pitch = L.Rows[i];
            double y = top + i * h;
            if (Black(i))
            {
                dc.DrawRoundedRectangle(Theme.KeyBlack, null, new Rect(0, y + 0.5, blackW, h - 1), 2, 2);
                if (h >= 12 && blackW >= 30)
                    dc.DrawText(Theme.Ft(Pitch.Name(pitch), 9, Theme.TextLight), new Point(4, y));
            }
            else if (h >= 12)
            {
                // 白鍵の名前は黒鍵に隠れない右寄りに書く（ドだけ少し大きく）
                var ft = Theme.Ft(Pitch.Name(pitch), pitch % 12 == 0 ? 10.5 : 9, pitch % 12 == 0 ? Theme.Text : Theme.TextSub);
                dc.DrawText(ft, new Point(Math.Max(blackW + 2, width - ft.Width - 4), y + (h - ft.Height) / 2));
            }
        }
        dc.DrawLine(Theme.KeyEdge, new Point(width - 0.5, top), new Point(width - 0.5, top + n * h));
    }

    /// <summary>ピアノロールを PNG に書き出す。音のある範囲だけを切り出す。STA スレッドで呼ぶこと。</summary>
    public static void ExportPng(Project p, Track? sel, string path)
    {
        var L = new RollLayout();
        bool drum = sel?.IsDrums == true;
        var notes = (sel != null ? sel.Placed() : p.Tracks.Where(t => !t.IsDrums).SelectMany(t => t.Placed())).ToList();
        if (drum) { L.Drum = true; L.Rows = RollLayout.DrumRows(sel); L.RowH = 20; L.LeftW = 96; }
        else
        {
            int lo = notes.Count > 0 ? notes.Min(n => n.Pitch) - 3 : 57;
            int hi = notes.Count > 0 ? notes.Max(n => n.Pitch) + 3 : 76;
            L.Rows = RollLayout.Range(Math.Max(0, lo), Math.Min(127, hi));
            L.RowH = 16; L.LeftW = 52;
        }
        double end = Math.Max(p.NotesEnd, p.LengthBeats);
        L.Beats = Math.Max(p.BarAt(0).Length * 2, p.CeilBar(Math.Max(end, 1e-6)));
        L.PxPerBeat = Math.Clamp(1600 / L.Beats, 12, 60);
        Theme.Render(dc => Draw(dc, p, sel, L), L.Width, L.Height, path);
    }
}
