using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Tekuteku.Daw.App;

/// <summary>楽譜の画面。曲が変わるたびに組み立て直し、幅に合わせて段を折り返す（2026-12-19 ゆか「楽譜を表示する機能も足して下さい」）。</summary>
public class ScoreControl : FrameworkElement
{
    public ScoreLayout? Layout { get; private set; }
    Project? _project;
    double _width = 800;

    /// <summary>クリックした位置（拍）</summary>
    public event Action<double>? BeatClicked;

    public void Refresh(Project p, double width)
    {
        _project = p;
        _width = Math.Max(320, width);
        Layout = new ScoreLayout(Score.Build(p), _width);
        Width = Layout.Width;
        Height = Layout.Height;
        InvalidateVisual();
    }

    public void Resize(double width)
    {
        if (_project == null || Math.Abs(width - _width) < 4) return;
        Refresh(_project, width);
    }

    protected override void OnRender(DrawingContext dc) => Layout?.Draw(dc);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Layout?.BeatAt(e.GetPosition(this)) is { } beat) BeatClicked?.Invoke(beat);
    }
}

/// <summary>楽譜を紙に分けて印刷する。</summary>
public class ScorePaginator(List<DrawingVisual> pages, Size size) : DocumentPaginator
{
    public override DocumentPage GetPage(int pageNumber) => new(pages[pageNumber], size, new Rect(size), new Rect(size));
    public override bool IsPageCountValid => true;
    public override int PageCount => pages.Count;
    public override Size PageSize { get => size; set { } }
    public override IDocumentPaginatorSource? Source => null;
}
