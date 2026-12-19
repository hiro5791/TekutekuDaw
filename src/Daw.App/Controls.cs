using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>
/// 時間軸のある画面（ピアノロール・編曲）の共通部分。上の帯（小節・マーカー・コード）のクリックを扱う。
/// 曲の変更はすべて Session.Apply を通す（Claude のコマンドと同じ道）。
/// </summary>
public abstract class TimelineControl : FrameworkElement
{
    public Session? Session;
    public string? SelChordId;
    public abstract TimelineLayout TL { get; }

    public event Action<double>? CursorRequested;
    public event Action<double>? MarkerAddRequested;
    public event Action<Marker>? MarkerMenuRequested;
    public event Action<double, ChordEvent?>? ChordEditRequested;
    public event Action<ChordEvent>? ChordMenuRequested;
    public event Action<string>? Error;
    /// <summary>上の帯をドラッグして、ループの範囲を決めたとき（小節の頭から小節の頭まで）</summary>
    public event Action<double, double>? LoopRequested;
    /// <summary>ループの範囲（拍）と、ループがオンか</summary>
    public double LoopStart, LoopEnd;
    public bool LoopOn;

    static readonly Brush LoopFill = Fz(new SolidColorBrush(Color.FromArgb(0x70, 0xF5, 0x9E, 0x0B)));
    static readonly Brush LoopFillOff = Fz(new SolidColorBrush(Color.FromArgb(0x38, 0x9C, 0xA3, 0xAF)));
    static readonly Brush LoopShade = Fz(new SolidColorBrush(Color.FromArgb(0x14, 0xF5, 0x9E, 0x0B)));
    static Brush Fz(Brush b) { b.Freeze(); return b; }
    double? _rulerFrom;
    Point _rulerPt;
    bool _rulerMoved;

    protected Project? P => Session?.Project;

    /// <summary>ループの範囲を、上の帯（オンなら下の方眼にも薄く）に描く。</summary>
    protected void DrawLoop(DrawingContext dc, double height)
    {
        double a = LoopStart, b = LoopEnd;
        if (_rulerFrom is { } f && _rulerMoved && P is { } p) (a, b) = RulerRange(p, f);
        else if (b <= a) return;
        var L = TL;
        double x = L.X(a), w = (b - a) * L.PxPerBeat;
        if (LoopOn || _rulerMoved) dc.DrawRectangle(LoopShade, null, new Rect(x, L.StickyTop + L.TopH, w, Math.Max(0, height - L.StickyTop - L.TopH)));
        dc.DrawRectangle(LoopOn || _rulerMoved ? LoopFill : LoopFillOff, null, new Rect(x, L.StickyTop + L.RulerH - 7, w, 6));
    }

    (double, double) RulerRange(Project p, double from)
    {
        double to = Math.Max(0, TL.BeatAt(Mouse.GetPosition(this).X));
        double a = Math.Min(from, to), b = Math.Max(from, to);
        double s = p.FloorBar(a), e = p.CeilBar(b);
        if (e <= s + 1e-9) e = p.CeilBar(s + 1e-6);
        return (s, e);
    }

    /// <summary>上の帯でドラッグ中なら処理して true。</summary>
    protected bool HeaderMove(MouseEventArgs e)
    {
        if (_rulerFrom == null) return false;
        if (!_rulerMoved && Math.Abs(e.GetPosition(this).X - _rulerPt.X) < 5) return true;
        _rulerMoved = true;
        InvalidateVisual();
        return true;
    }

    protected bool HeaderUp(MouseButtonEventArgs e)
    {
        if (_rulerFrom is not { } f || e.ChangedButton != MouseButton.Left) return false;
        _rulerFrom = null;
        ReleaseMouseCapture();
        if (_rulerMoved && P is { } p) { var (a, b) = RulerRange(p, f); LoopRequested?.Invoke(a, b); }
        else CursorRequested?.Invoke(Math.Round(f));
        _rulerMoved = false;
        InvalidateVisual();
        return true;
    }

    protected string? Apply(JsonObject op)
    {
        try { return Session!.Apply(op, "user"); }
        catch (DawException ex) { Error?.Invoke(ex.Message); return null; }
    }

    /// <summary>上の帯でのクリックなら処理して true。</summary>
    protected bool HeaderDown(MouseButtonEventArgs e)
    {
        var p = P;
        if (p == null) return false;
        var pt = e.GetPosition(this);
        var L = TL;
        double beat = Math.Max(0, L.BeatAt(pt.X));
        if (L.InRuler(pt))
        {
            var m = TimelinePainter.MarkerAt(p, L, pt);
            if (e.ChangedButton == MouseButton.Right) { if (m != null) MarkerMenuRequested?.Invoke(m); }
            else if (e.ChangedButton == MouseButton.Left)
            {
                if (e.ClickCount == 2 && m == null) MarkerAddRequested?.Invoke(Math.Floor(beat));
                else if (m != null) CursorRequested?.Invoke(m.Start);
                else
                {
                    // 離したときにカーソルを動かす。横へドラッグすると、ループの範囲を決める
                    _rulerFrom = beat; _rulerPt = pt; _rulerMoved = false;
                    CaptureMouse();
                }
            }
            e.Handled = true;
            return true;
        }
        if (L.InChordLane(pt))
        {
            var ch = p.ChordAt(beat);
            if (e.ChangedButton == MouseButton.Right) { if (ch != null) ChordMenuRequested?.Invoke(ch); }
            else if (e.ChangedButton == MouseButton.Left)
            {
                // 1回のクリックはカーソルを動かすだけ。ダブルクリックでコードを入れる窓を出す
                if (e.ClickCount == 2) ChordEditRequested?.Invoke(ch?.Start ?? Math.Floor(beat), ch);
                else CursorRequested?.Invoke(ch?.Start ?? Math.Round(beat));
            }
            e.Handled = true;
            return true;
        }
        return false;
    }

    protected void RaiseError(string message) => Error?.Invoke(message);
}

/// <summary>左端の鍵盤（ドラムのときは楽器名）。ピアノロールの縦スクロールに合わせて動く。</summary>
public class KeysControl : FrameworkElement
{
    public RollLayout Layout = new();
    protected override Size MeasureOverride(Size availableSize) => new(0, Layout.Height);
    protected override void OnRender(DrawingContext dc) => PianoRollPainter.DrawKeys(dc, Layout, ActualWidth);
}

/// <summary>
/// ピアノロール。クリックで音を置く（そのまま右へドラッグすると長さも決まる）、ドラッグで移動、右端をドラッグで長さ、右クリックで削除。
/// 新しく置く音の長さは、最後に触った音（クリック・長さの変更・ドラッグで置いた音）の長さになる（Logic Pro・FL Studio と同じ）。
/// ドラムのトラックでは、マス目をクリックするたびに音を置く・消すを切り替える。
/// </summary>
public class PianoRollControl : TimelineControl
{
    public RollLayout Layout = new();
    public override TimelineLayout TL => Layout;
    public string? TrackId;
    public double NewNoteLength = 1, Grid = 0.25;
    public bool ShowScale = true;
    /// <summary>音に触って、新しく置く音の長さが変わったとき（MainWindow が「音の長さ」の欄を合わせる）</summary>
    public event Action<double>? LengthPicked;
    /// <summary>音をダブルクリックしたとき（奏法・スラー・ペダルのメニューを出す）</summary>
    public event Action<PlacedNote>? NoteMenuRequested;

    /// <summary>選んでいる音（Note.Id）。Ctrl+クリック・Ctrl+ドラッグで囲む・Ctrl+A で選ぶ。</summary>
    public readonly HashSet<string> Sel = [];
    static readonly Pen SelPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)), 2));
    static readonly Brush BandFill = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x3B, 0x82, 0xF6)));
    static readonly Pen BandPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), 1));
    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    PlacedNote? _drag;
    bool _creating, _band, _group;
    Point _bandA, _bandB;
    Point _downPt;
    bool _resize, _moved;
    double _grab, _newAbs, _newLen;
    int _newPitch;

    Track? Selected => P?.Tracks.FirstOrDefault(t => t.Id == TrackId);

    /// <summary>選んでいる音のうち、いまのトラックに残っているもの。</summary>
    public List<Note> SelNotes() => Selected is { } t
        ? t.Clips.SelectMany(c => c.Notes).Where(n => Sel.Contains(n.Id)).ToList() : [];

    public void SelectAll()
    {
        Sel.Clear();
        if (Selected is { } t && !t.IsAudio) foreach (var n in t.Clips.SelectMany(c => c.Notes)) Sel.Add(n.Id);
        InvalidateVisual();
    }

    public void ClearSel() { if (Sel.Count == 0) return; Sel.Clear(); InvalidateVisual(); }

    public void Refresh()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(Layout.Width, Layout.Height);

    protected override void OnRender(DrawingContext dc)
    {
        if (P == null) return;
        PianoRollPainter.Draw(dc, P, Selected, Layout, ShowScale, Grid, SelChordId);
        if (_creating)
        {
            var r = new Rect(Layout.X(_newAbs), Layout.Y(_newPitch), Math.Max(3, _newLen * Layout.PxPerBeat), Layout.RowH);
            dc.DrawRoundedRectangle(Theme.UserGhost, Theme.SelectedEdge, r, 2, 2);
        }
        var t = Selected;
        if (t != null && Sel.Count > 0)
            foreach (var n in t.Placed())
                if (Sel.Contains(n.Note.Id) && Layout.RowOf(n.Pitch) >= 0)
                    dc.DrawRoundedRectangle(null, SelPen, new Rect(Layout.X(n.Start) - 1, Layout.Y(n.Pitch) - 1, Math.Max(3, n.Length * Layout.PxPerBeat) + 2, Layout.RowH + 2), 3, 3);
        if (_drag is { } d0 && _moved)
        {
            if (_group && t != null)
            {
                // まとめて動かすとき：選んだ音を、つかんだ音と同じだけずらして影を描く
                double db = _newAbs - d0.Start; int dp = _newPitch - d0.Pitch;
                foreach (var n in t.Placed())
                    if (Sel.Contains(n.Note.Id) && Layout.RowOf(n.Pitch + dp) >= 0)
                        dc.DrawRoundedRectangle(null, Theme.SelectedEdge, new Rect(Layout.X(n.Start + db), Layout.Y(n.Pitch + dp), Math.Max(3, n.Length * Layout.PxPerBeat), Layout.RowH), 2, 2);
            }
            else
            {
                var r = new Rect(Layout.X(_newAbs), Layout.Y(_newPitch), Math.Max(3, _newLen * Layout.PxPerBeat), Layout.RowH);
                dc.DrawRoundedRectangle(null, Theme.SelectedEdge, r, 2, 2);
            }
        }
        if (_band) dc.DrawRectangle(BandFill, BandPen, new Rect(_bandA, _bandB));
        DrawLoop(dc, Layout.Height);
    }

    PlacedNote? Hit(Point pt)
    {
        var t = Selected;
        if (t == null) return null;
        double beat = Layout.BeatAt(pt.X);
        int pitch = Layout.PitchAt(pt.Y);
        foreach (var n in t.Placed().Reverse())
            if (n.Pitch == pitch && beat >= n.Start && beat < n.End) return n;
        return null;
    }

    double Floor(double beat) => Math.Floor(beat / Grid + 1e-9) * Grid;
    double Round(double v) => Math.Round(v / Grid) * Grid;

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (HeaderDown(e)) return;
        var t = Selected;
        if (t == null) return;
        var pt = e.GetPosition(this);
        double beat = Layout.BeatAt(pt.X);
        int pitch = Layout.PitchAt(pt.Y);
        if (pitch < 0 || beat < 0) return;
        var hit = Hit(pt);
        if (e.ChangedButton == MouseButton.Right)
        {
            if (hit is { } r) { Apply(new JsonObject { ["op"] = "removeNotes", ["track"] = t.Id, ["ids"] = new JsonArray(r.Note.Id) }); return; }
            // 空いた所から右ボタンでドラッグすると、囲んだ音を選ぶ（2026-12-19 ゆか「ドラッグで範囲を選んで選択も出来た方がいい」）。
            // Ctrl を押していなければ、前に選んでいた音は外す
            if (Layout.Drum) return;
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Sel.Clear();
            _band = true; _bandA = _bandB = pt;
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        if (hit is { } dbl && e.ClickCount == 2 && !Layout.Drum)
        {
            _drag = null;
            ReleaseMouseCapture();
            NoteMenuRequested?.Invoke(dbl);
            return;
        }
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl && !Layout.Drum)
        {
            // Ctrl+クリックで選ぶ・外す。空いた所から Ctrl+ドラッグで囲んで選ぶ
            if (hit is { } c) { if (!Sel.Remove(c.Note.Id)) Sel.Add(c.Note.Id); InvalidateVisual(); return; }
            _band = true; _bandA = _bandB = pt;
            CaptureMouse();
            return;
        }
        if (hit == null && Sel.Count > 0 && !Layout.Drum)
        {
            // 選んでいるときに空いた所をクリックすると、選ぶのをやめる（音は置かない）
            ClearSel();
            return;
        }
        if (hit is { } h)
        {
            if (Layout.Drum)
            {
                Apply(new JsonObject { ["op"] = "removeNotes", ["track"] = t.Id, ["ids"] = new JsonArray(h.Note.Id) });
                return;
            }
            _drag = h; _moved = false;
            _resize = pt.X > Layout.X(h.End) - 7;
            _group = !_resize && Sel.Count > 1 && Sel.Contains(h.Note.Id);
            _grab = beat - h.Start;
            _newAbs = h.Start; _newLen = h.Length; _newPitch = h.Pitch;
            PickLength(h.Length);   // 触った音の長さを、次に置く音の長さにする
            CaptureMouse();
            return;
        }
        if (Layout.Drum)
        {
            Player.Preview(t, P?.BaseDir, pitch);
            Apply(new JsonObject
            {
                ["op"] = "addNotes", ["track"] = t.Id,
                ["notes"] = new JsonArray(new JsonObject { ["pitch"] = pitch, ["start"] = Floor(beat), ["length"] = Grid }),
            });
            return;
        }
        // 離したときに置く。そのまま右へドラッグすると、その長さになる
        _creating = true; _moved = false; _downPt = pt;
        _newAbs = Floor(beat); _newLen = NewNoteLength; _newPitch = pitch;
        CaptureMouse();
        InvalidateVisual();
    }

    void PickLength(double len)
    {
        if (Layout.Drum || len <= 0 || Math.Abs(len - NewNoteLength) < 1e-9) return;
        NewNoteLength = len;
        LengthPicked?.Invoke(len);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (HeaderMove(e)) return;
        var pt = e.GetPosition(this);
        if (_band) { _bandB = pt; InvalidateVisual(); return; }
        if (_creating)
        {
            if (!_moved && Math.Abs(pt.X - _downPt.X) < 4) return;   // 少し動いただけならクリックのまま
            _moved = true;
            _newLen = Math.Max(Grid, Round(Layout.BeatAt(pt.X) - _newAbs));
            InvalidateVisual();
            return;
        }
        if (_drag is not { } d)
        {
            var h = Hit(pt);
            Cursor = h == null || Layout.Drum ? Cursors.Arrow : pt.X > Layout.X(h.Value.End) - 7 ? Cursors.SizeWE : Cursors.SizeAll;
            return;
        }
        double beat = Layout.BeatAt(pt.X);
        if (_resize) _newLen = Math.Max(Grid, Round(beat - d.Start));
        else
        {
            _newAbs = Math.Max(0, Round(beat - _grab));
            int pitch = Layout.PitchAt(pt.Y);
            if (pitch >= 0 && pitch != _newPitch && Selected is { } t) Player.Preview(t, P?.BaseDir, pitch);
            if (pitch >= 0) _newPitch = pitch;
        }
        _moved = true;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (HeaderUp(e)) return;
        if (_band && e.ChangedButton is MouseButton.Left or MouseButton.Right)
        {
            _band = false;
            ReleaseMouseCapture();
            var r = new Rect(_bandA, _bandB);
            if (Selected is { } bt)
                foreach (var n in bt.Placed())
                    if (Layout.RowOf(n.Pitch) >= 0 && r.IntersectsWith(new Rect(Layout.X(n.Start), Layout.Y(n.Pitch), Math.Max(3, n.Length * Layout.PxPerBeat), Layout.RowH)))
                        Sel.Add(n.Note.Id);
            InvalidateVisual();
            return;
        }
        if (e.ChangedButton == MouseButton.Left && _creating)
        {
            _creating = false;
            ReleaseMouseCapture();
            if (Selected is { } t)
            {
                Apply(new JsonObject
                {
                    ["op"] = "addNotes", ["track"] = t.Id,
                    ["notes"] = new JsonArray(new JsonObject { ["pitch"] = _newPitch, ["start"] = _newAbs, ["length"] = _newLen }),
                });
                if (_moved) PickLength(_newLen);
                // 鳴らすのは離したとき（長さを決めてから聞こえるように。2026-12-14 ゆか「ドラッグしたとき、音が先になってしまう」）
                // 置いた長さのぶん鳴らす（長すぎるときは3秒まで）
                Player.Preview(t, P?.BaseDir, _newPitch, Math.Clamp(_newLen * 60 / (P?.Bpm is > 0 and var bpm ? bpm : 120), 0.15, 3));
            }
            InvalidateVisual();
            return;
        }
        if (e.ChangedButton != MouseButton.Left || _drag is not { } d) return;
        _drag = null;
        ReleaseMouseCapture();
        bool changed = Math.Abs(_newAbs - d.Start) > 1e-9 || Math.Abs(_newLen - d.Length) > 1e-9 || _newPitch != d.Pitch;
        if (_moved && changed && _resize) PickLength(_newLen);
        if (_moved && changed && _group && Selected is { } gt)
        {
            // 選んだ音をまとめて同じだけ動かす（曲の頭より前には出さない）
            double minStart = gt.Sources().Where(n => Sel.Contains(n.Note.Id)).Select(n => n.Start).DefaultIfEmpty(0).Min();
            double db = Math.Max(_newAbs - d.Start, -minStart);
            int dp = _newPitch - d.Pitch;
            var o = new JsonObject { ["op"] = "updateNotes", ["track"] = gt.Id, ["ids"] = new JsonArray(Sel.Select(x => (JsonNode)x!).ToArray()) };
            if (Math.Abs(db) > 1e-9) o["shift"] = db;
            if (dp != 0) o["transpose"] = dp;
            _group = false;
            if (o.Count > 3) Apply(o); else InvalidateVisual();
            return;
        }
        _group = false;
        if (_moved && changed)
        {
            double repOffset = d.Start - (d.Clip.Start + d.Note.Start);   // ループの繰り返しをつかんだときのずれ
            Apply(new JsonObject
            {
                ["op"] = "updateNote", ["id"] = d.Note.Id, ["pitch"] = _newPitch,
                ["start"] = _newAbs - repOffset, ["length"] = _newLen,
            });
        }
        else InvalidateVisual();
    }
}

/// <summary>音の強さの欄。縦棒をドラッグして強さを変える。</summary>
public class VelocityControl : FrameworkElement
{
    public Session? Session;
    public RollLayout Layout = new();
    public string? TrackId;
    public event Action<string>? Error;
    Dictionary<string, int>? _edit;

    Track? Selected => Session?.Project.Tracks.FirstOrDefault(t => t.Id == TrackId);

    protected override Size MeasureOverride(Size availableSize) =>
        new(Layout.Width, double.IsInfinity(availableSize.Height) ? 64 : availableSize.Height);

    double Usable => Math.Max(10, ActualHeight - 8);

    protected override void OnRender(DrawingContext dc)
    {
        var p = Session?.Project;
        if (p == null) return;
        dc.DrawRectangle(Theme.RulerBg, null, new Rect(0, 0, Layout.Width, ActualHeight));
        TimelinePainter.DrawLines(dc, p, Layout, 0, ActualHeight);
        var t = Selected;
        if (t == null) return;
        foreach (var n in t.Sources())
        {
            int vel = _edit != null && _edit.TryGetValue(n.Note.Id, out int v) ? v : n.Velocity;
            double h = Usable * vel / 127, x = Layout.X(n.Start), y = ActualHeight - 3 - h;
            var br = n.Note.By == "claude" ? Theme.ClaudeNote : Theme.UserNote;
            dc.DrawRectangle(br, null, new Rect(x, y, 2.5, h));
            dc.DrawEllipse(br, null, new Point(x + 1.25, y), 3.5, 3.5);
        }
    }

    void Paint(Point pt)
    {
        var t = Selected;
        if (t == null) return;
        int vel = (int)Math.Clamp(Math.Round((ActualHeight - 3 - pt.Y) / Usable * 127), 1, 127);
        foreach (var n in t.Sources())
            if (Math.Abs(Layout.X(n.Start) - pt.X) <= 5) (_edit ??= [])[n.Note.Id] = vel;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _edit = [];
        CaptureMouse();
        Paint(e.GetPosition(this));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_edit != null && e.LeftButton == MouseButtonState.Pressed) Paint(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        var edit = _edit;
        _edit = null;
        if (edit is { Count: > 0 } && Session != null)
        {
            var map = new JsonObject();
            foreach (var (id, v) in edit) map[id] = v;
            try { Session.Apply(new JsonObject { ["op"] = "setVelocities", ["velocities"] = map }, "user"); }
            catch (DawException ex) { Error?.Invoke(ex.Message); }
        }
        InvalidateVisual();
    }
}

/// <summary>
/// 編曲画面。クリップをドラッグで移動（Ctrl を押しながらで複製、Shift で拍単位）、右端で長さ、
/// ダブルクリックでピアノロールを開く。空いた所をダブルクリックで1小節のクリップを作る。
/// </summary>
public class ArrangeControl : TimelineControl
{
    public ArrangeLayout Layout = new();
    public override TimelineLayout TL => Layout;
    /// <summary>最後にクリックしたクリップ（右クリックのメニューなどで使う）</summary>
    public string? SelClipId;
    /// <summary>選んでいるクリップ（Ctrl+クリック・空いた所からのドラッグで囲む・Ctrl+A。2026-12-19 ゆか「A の4つを足して」）</summary>
    public readonly HashSet<string> Sel = [];

    public event Action<Track, Clip>? ClipOpenRequested;
    public event Action<Track, Clip, double>? ClipMenuRequested;
    public event Action<Track?, Clip?>? ClipSelected;

    static readonly Brush BandFill = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x3B, 0x82, 0xF6)));
    static readonly Pen BandPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)), 1));
    static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    Clip? _drag;
    bool _resize, _moved, _copy, _band;
    double _grab, _newStart, _newLen;
    int _newTrack, _fromTrack;
    Point _bandA, _bandB;

    public void Refresh()
    {
        if (P != null)
        {
            Layout.TrackCount = P.Tracks.Count;
            var all = P.Tracks.SelectMany(t => t.Clips).Select(c => c.Id).ToHashSet();
            Sel.RemoveWhere(id => !all.Contains(id));
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>選んでいるクリップ（トラックの上から順、同じトラックでは時間の順）</summary>
    public List<(int Row, Track Track, Clip Clip)> SelClips()
    {
        var list = new List<(int, Track, Clip)>();
        if (P == null) return list;
        for (int i = 0; i < P.Tracks.Count; i++)
            foreach (var c in P.Tracks[i].Clips)
                if (Sel.Contains(c.Id)) list.Add((i, P.Tracks[i], c));
        return list;
    }

    public void SelectAll()
    {
        if (P == null) return;
        Sel.Clear();
        foreach (var c in P.Tracks.SelectMany(t => t.Clips)) Sel.Add(c.Id);
        InvalidateVisual();
    }

    public void ClearSel() { Sel.Clear(); SelClipId = null; InvalidateVisual(); }

    protected override Size MeasureOverride(Size availableSize) => new(Layout.Width, Layout.Height);

    bool Group => _drag != null && !_resize && Sel.Count > 1 && Sel.Contains(_drag.Id);

    protected override void OnRender(DrawingContext dc)
    {
        if (P == null) return;
        Rect? preview = null;
        List<Rect>? previews = null;
        if (_drag != null && _moved)
        {
            if (Group)
            {
                double shift = _newStart - _drag.Start;
                int ts = _newTrack - _fromTrack;
                previews = [.. SelClips().Select(x => new Rect(Layout.X(x.Clip.Start + shift) + 1, Layout.Y(x.Row + ts) + 3,
                                                               Math.Max(4, x.Clip.Length * Layout.PxPerBeat - 2), Layout.TrackH - 6))];
            }
            else preview = new Rect(Layout.X(_newStart) + 1, Layout.Y(_newTrack) + 3, Math.Max(4, _newLen * Layout.PxPerBeat - 2), Layout.TrackH - 6);
        }
        ArrangePainter.Draw(dc, P, Layout, SelClipId, preview, Sel, previews);
        if (_band) dc.DrawRectangle(BandFill, BandPen, new Rect(_bandA, _bandB));
        DrawLoop(dc, Layout.Height);
    }

    (Track Track, int Index, Clip Clip)? Hit(Point pt)
    {
        var p = P!;
        int i = Layout.TrackAt(pt.Y);
        if (i < 0 || i >= p.Tracks.Count) return null;
        double beat = Layout.BeatAt(pt.X);
        var c = p.Tracks[i].Clips.LastOrDefault(c => beat >= c.Start && beat < c.End);
        return c == null ? null : (p.Tracks[i], i, c);
    }

    double Snap(double beat, bool fine)
    {
        if (fine) return Math.Round(beat);
        var b = P!.BarAt(Math.Max(0, beat));
        return beat - b.Start < b.Length / 2 ? b.Start : b.End;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (P == null || HeaderDown(e)) return;
        var p = P;
        var pt = e.GetPosition(this);
        double beat = Math.Max(0, Layout.BeatAt(pt.X));
        var hit = Hit(pt);
        if (e.ChangedButton == MouseButton.Right)
        {
            if (hit is { } r)
            {
                SelClipId = r.Clip.Id;
                if (!Sel.Contains(r.Clip.Id)) { Sel.Clear(); Sel.Add(r.Clip.Id); }
                ClipSelected?.Invoke(r.Track, r.Clip);
                InvalidateVisual();
                ClipMenuRequested?.Invoke(r.Track, r.Clip, Math.Round(beat));
            }
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        if (hit is { } h)
        {
            SelClipId = h.Clip.Id;
            _copy = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            // 選んでいないクリップを、Ctrl なしで押したら、それだけを選ぶ
            if (!_copy && !Sel.Contains(h.Clip.Id)) { Sel.Clear(); Sel.Add(h.Clip.Id); }
            ClipSelected?.Invoke(h.Track, h.Clip);
            if (e.ClickCount == 2) { ClipOpenRequested?.Invoke(h.Track, h.Clip); return; }
            _drag = h.Clip; _moved = false;
            _resize = pt.X > Layout.X(h.Clip.End) - 7;
            _grab = beat - h.Clip.Start;
            _newStart = h.Clip.Start; _newLen = h.Clip.Length; _newTrack = _fromTrack = h.Index;
            CaptureMouse();
            InvalidateVisual();
            return;
        }
        SelClipId = null;
        Sel.Clear();
        int ti = Layout.TrackAt(pt.Y);
        ClipSelected?.Invoke(ti >= 0 && ti < p.Tracks.Count ? p.Tracks[ti] : null, null);
        if (e.ClickCount == 2 && ti >= 0 && ti < p.Tracks.Count && !p.Tracks[ti].IsAudio)
        {
            var bar = p.BarAt(beat);
            Apply(new JsonObject { ["op"] = "addClip", ["track"] = p.Tracks[ti].Id, ["start"] = bar.Start, ["length"] = bar.Length });
            InvalidateVisual();
            return;
        }
        // 空いた所からドラッグすると、囲んだクリップを選ぶ
        _band = true; _bandA = _bandB = pt;
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (HeaderMove(e)) return;
        var pt = e.GetPosition(this);
        if (_band) { _bandB = pt; InvalidateVisual(); return; }
        if (_drag == null)
        {
            var h = P == null ? null : Hit(pt);
            Cursor = h == null ? Cursors.Arrow : pt.X > Layout.X(h.Value.Clip.End) - 7 ? Cursors.SizeWE : Cursors.SizeAll;
            return;
        }
        bool fine = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        double beat = Layout.BeatAt(pt.X);
        if (_resize) _newLen = Math.Max(fine ? 1 : P!.BarAt(_drag.Start).Length / 4, Snap(beat, fine) - _drag.Start);
        else
        {
            _newStart = Math.Max(0, Snap(beat - _grab, fine));
            _newTrack = Math.Clamp(Layout.TrackAt(pt.Y), 0, Math.Max(0, P!.Tracks.Count - 1));
            if (Group)
            {
                // まとめて動かすときは、いちばん前のクリップが曲の頭より前へ出ないように、上下は全部がトラックに収まるようにする
                var sel = SelClips();
                double minStart = sel.Min(x => x.Clip.Start);
                _newStart = Math.Max(_newStart, _drag.Start - minStart);
                int minRow = sel.Min(x => x.Row), maxRow = sel.Max(x => x.Row);
                _newTrack = Math.Clamp(_newTrack, _fromTrack - minRow, _fromTrack + (P.Tracks.Count - 1 - maxRow));
            }
        }
        _moved = true;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (HeaderUp(e)) return;
        if (e.ChangedButton != MouseButton.Left) return;
        if (_band)
        {
            _band = false;
            ReleaseMouseCapture();
            var r = new Rect(_bandA, _bandB);
            if (r.Width > 3 || r.Height > 3)
            {
                for (int i = 0; i < P!.Tracks.Count; i++)
                    foreach (var c in P.Tracks[i].Clips)
                        if (ArrangePainter.ClipRect(Layout, i, c).IntersectsWith(r)) Sel.Add(c.Id);
                SelClipId = Sel.Count > 0 ? SelClips()[0].Clip.Id : null;
            }
            InvalidateVisual();
            return;
        }
        if (_drag == null) return;
        var c0 = _drag;
        bool group = Group;
        _drag = null;
        ReleaseMouseCapture();
        var p = P!;
        if (_moved)
        {
            string trackId = p.Tracks[_newTrack].Id;
            if (group)
            {
                double shift = _newStart - c0.Start;
                int ts = _newTrack - _fromTrack;
                if (Math.Abs(shift) > 1e-9 || ts != 0)
                    Apply(new JsonObject
                    {
                        ["op"] = "moveClips", ["shift"] = shift, ["trackShift"] = ts, ["copy"] = _copy,
                        ["clips"] = new JsonArray([.. Sel.Select(id => (JsonNode)id)]),
                    });
            }
            else if (_resize && Math.Abs(_newLen - c0.Length) > 1e-9)
                Apply(new JsonObject { ["op"] = "resizeClip", ["clip"] = c0.Id, ["length"] = _newLen });
            else if (!_resize && (Math.Abs(_newStart - c0.Start) > 1e-9 || p.FindClip(c0.Id).Track.Id != trackId))
                Apply(new JsonObject { ["op"] = _copy ? "duplicateClip" : "moveClip", ["clip"] = c0.Id, ["start"] = _newStart, ["track"] = trackId });
        }
        else if (_copy)
        {
            // Ctrl+クリック：選ぶ・外すを切り替える
            if (!Sel.Remove(c0.Id)) Sel.Add(c0.Id);
        }
        else if (Sel.Count > 1) { Sel.Clear(); Sel.Add(c0.Id); }
        InvalidateVisual();
    }
}

/// <summary>編曲画面の左の欄：トラック名・音色・ミュート（M）・ソロ（S）。</summary>
public class TrackHeaderControl : FrameworkElement
{
    public Session? Session;
    public ArrangeLayout Layout = new();
    public string? SelTrackId;
    public event Action<Track>? TrackSelected;
    public event Action<Track>? TrackMenuRequested;
    public event Action<string>? Error;

    protected override Size MeasureOverride(Size availableSize) => new(0, Layout.Height);

    protected override void OnRender(DrawingContext dc)
    {
        if (Session != null) ArrangePainter.DrawTrackHeaders(dc, Session.Project, Layout, ActualWidth, SelTrackId);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        var p = Session?.Project;
        if (p == null) return;
        var pt = e.GetPosition(this);
        if (pt.Y < Layout.StickyTop + Layout.TopH) return;
        int i = Layout.TrackAt(pt.Y);
        if (i < 0 || i >= p.Tracks.Count) return;
        var t = p.Tracks[i];
        if (e.ChangedButton == MouseButton.Right) { TrackMenuRequested?.Invoke(t); return; }
        if (e.ChangedButton != MouseButton.Left) return;
        string? key = ArrangePainter.MuteRect(Layout, i, ActualWidth).Contains(pt) ? "mute"
            : ArrangePainter.SoloRect(Layout, i, ActualWidth).Contains(pt) ? "solo" : null;
        if (key != null)
        {
            bool now = key == "mute" ? t.Mute : t.Solo;
            try { Session!.Apply(new JsonObject { ["op"] = "setTrack", ["track"] = t.Id, [key] = !now }, "user"); }
            catch (DawException ex) { Error?.Invoke(ex.Message); }
            return;
        }
        TrackSelected?.Invoke(t);
    }
}

/// <summary>1行の文字を入れてもらう小さな窓。</summary>
public static class InputDialog
{
    public static string? Show(Window owner, string title, string prompt, string initial)
    {
        var box = new TextBox { Text = initial, MinWidth = 280, Margin = new Thickness(0, 6, 0, 10), Padding = new Thickness(3) };
        var ok = new Button { Content = Loc.T("ui.ok"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 3, 8, 3) };
        var cancel = new Button { Content = Loc.T("ui.cancel"), IsCancel = true, MinWidth = 80, Padding = new Thickness(8, 3, 8, 3) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        var w = new Window
        {
            Title = title, Owner = owner, Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            FontFamily = owner.FontFamily, FontSize = owner.FontSize,
            FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }
}
