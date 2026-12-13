using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>左端の鍵盤。ピアノロールの縦スクロールに合わせて動く。</summary>
public class KeysControl : FrameworkElement
{
    public RollLayout Layout = new();
    protected override Size MeasureOverride(Size availableSize) => new(56, Layout.Height);
    protected override void OnRender(DrawingContext dc) => PianoRollPainter.DrawKeys(dc, Layout, 56);
}

/// <summary>
/// ピアノロール。クリックで音を置く、ドラッグで移動、右端をドラッグで長さ、右クリックで削除。
/// 変更はすべて Session.Apply を通す（Claude のコマンドと同じ道）。
/// </summary>
public class PianoRollControl : FrameworkElement
{
    const double Grid = 0.25;   // 移動・長さの刻み（16分音符）

    public Session? Session;
    public string? TrackId;
    public double NewNoteLength = 1;
    public RollLayout Layout = new();
    public event Action<string>? Error;

    Note? _drag;
    bool _resize, _moved;
    double _grab, _origStart, _origLength;
    int _origPitch;

    Track? Selected => Session?.Project.Tracks.FirstOrDefault(t => t.Id == TrackId);

    public void Refresh()
    {
        if (Session != null)
            Layout.Beats = Math.Max(64, Math.Ceiling(Session.Project.LengthBeats / 4) * 4 + 16);
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(Layout.Width, Layout.Height);

    protected override void OnRender(DrawingContext dc)
    {
        if (Session == null) return;
        PianoRollPainter.Draw(dc, Session.Project, Selected, Layout);
    }

    Note? Hit(Point pt)
    {
        var t = Selected;
        if (t == null) return null;
        double beat = Layout.BeatAt(pt.X);
        int pitch = Layout.PitchAt(pt.Y);
        return t.Notes.LastOrDefault(n => n.Pitch == pitch && beat >= n.Start && beat < n.End);
    }

    void Apply(JsonObject op)
    {
        try { Session!.Apply(op, "user"); }
        catch (DawException e) { Error?.Invoke(e.Message); }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var t = Selected;
        if (t == null || Session == null) return;
        var pt = e.GetPosition(this);
        double beat = Layout.BeatAt(pt.X);
        var n = Hit(pt);
        if (n != null)
        {
            _drag = n; _moved = false;
            _resize = pt.X > Layout.X(n.End) - 7;
            _grab = beat - n.Start;
            _origStart = n.Start; _origLength = n.Length; _origPitch = n.Pitch;
            CaptureMouse();
            return;
        }
        int pitch = Layout.PitchAt(pt.Y);
        if (beat < 0 || pitch < Layout.PitchLo || pitch > Layout.PitchHi) return;
        double snap = Math.Min(NewNoteLength, 1);
        Player.Preview(t.Instrument, pitch);
        Apply(new JsonObject
        {
            ["op"] = "addNotes", ["track"] = t.Id,
            ["notes"] = new JsonArray(new JsonObject { ["pitch"] = pitch, ["start"] = Math.Floor(beat / snap) * snap, ["length"] = NewNoteLength }),
        });
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pt = e.GetPosition(this);
        if (_drag == null)
        {
            var h = Hit(pt);
            Cursor = h == null ? Cursors.Arrow : pt.X > Layout.X(h.End) - 7 ? Cursors.SizeWE : Cursors.SizeAll;
            return;
        }
        double beat = Layout.BeatAt(pt.X);
        if (_resize)
            _drag.Length = Math.Max(Grid, Math.Round((beat - _drag.Start) / Grid) * Grid);
        else
        {
            _drag.Start = Math.Max(0, Math.Round((beat - _grab) / Grid) * Grid);
            int pitch = Math.Clamp(Layout.PitchAt(pt.Y), Layout.PitchLo, Layout.PitchHi);
            if (pitch != _drag.Pitch && Selected is { } t) Player.Preview(t.Instrument, pitch);
            _drag.Pitch = pitch;
        }
        _moved = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag == null) return;
        var n = _drag;
        _drag = null;
        ReleaseMouseCapture();
        double start = n.Start, length = n.Length;
        int pitch = n.Pitch;
        // いったん元に戻してから、1つの操作として記録する
        n.Start = _origStart; n.Length = _origLength; n.Pitch = _origPitch;
        if (_moved && (start != _origStart || length != _origLength || pitch != _origPitch) && Selected is { } t)
            Apply(new JsonObject { ["op"] = "updateNote", ["track"] = t.Id, ["id"] = n.Id, ["pitch"] = pitch, ["start"] = start, ["length"] = length });
        else InvalidateVisual();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        var n = Hit(e.GetPosition(this));
        if (n != null && Selected is { } t)
            Apply(new JsonObject { ["op"] = "removeNotes", ["track"] = t.Id, ["ids"] = new JsonArray(n.Id) });
    }
}
