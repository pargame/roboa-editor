using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 문서의 쪽을 세로로 이어 붙인 화면. 쪽 사이에는 구분선 하나만 둔다. 쪽마다 배율 1에서 한 쪽이 화면에 다 들어오는 크기로 놓고,
/// 확대와 스크롤은 이 화면을 얹은 쪽(ViewerPane.Zoom)이 한다.
/// 보고 있는 쪽을 먼저 그린 뒤 가까운 쪽부터 앞뒤로 미리 그려 두고, 그림이 차지하는 메모리가 정한 만큼을 넘지 않게 먼 쪽은 버린다.
/// 아직 그리지 못한 쪽은 흰 종이로 보인다.
/// </summary>
internal sealed class PageStrip : Canvas
{
    private const double DividerHeight = 2;
    // 보고 있지 않은 쪽까지 미리 그려 둘 때 그림 전체가 쓸 메모리.
    private const double ImageBudget = 128 * 1024 * 1024;
    // 그림의 긴 변이 넘지 않을 픽셀. 넘으면 그만큼까지만 또렷하게 그린다.
    private const double MaxRenderSide = 8000;

    public static readonly DependencyProperty DividerProperty = DependencyProperty.Register(
        nameof(Divider), typeof(Brush), typeof(PageStrip), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly record struct Drawing(Image Image, double Scale);

    private readonly Dictionary<int, Drawing> _drawn = [];
    // 그리지 못한 쪽. 배율이나 화면 크기가 바뀌면 다시 해 본다.
    private readonly HashSet<int> _failed = [];
    private IReadOnlyList<Size> _sizes = [];
    private Rect[] _pages = [];
    // 배율 1일 때 쪽을 그릴 배율(모니터 배율 포함)과, 지금 또렷하게 보일 확대 배율.
    private double[] _scales = [];
    private double _zoom = 1;
    private double _viewTop;
    private double _viewBottom;
    // 문서를 새로 얹을 때마다 하나씩 는다. 앞 문서를 그리던 일은 이것이 달라지면 그만둔다.
    private int _version;
    private bool _drawing;
    private TaskCompletionSource? _centerDrawn;

    public Brush? Divider
    {
        get => (Brush?)GetValue(DividerProperty);
        set => SetValue(DividerProperty, value);
    }

    public IDocument? Document { get; private set; }

    public event Action<Exception>? Failed;

    /// <summary>쪽들의 자리를 잡았는지. 그 전에는 자리를 물을 수 없다.</summary>
    public bool Arranged => _pages.Length > 0;

    /// <summary>보고 있는 쪽 가운데 아직 그리는 중인 것이 있는지.</summary>
    public bool DrawingView => _drawing && Wanted().Any(page => page.Visible && !Done(page.Page, page.Scale));

    public Rect Page(int index) => _pages[index];

    /// <summary>쪽들을 얹는다. 자리는 Arrange로 잡는다.</summary>
    public void Load(IDocument document, IReadOnlyList<Size> sizes)
    {
        Clear();
        Document = document;
        _sizes = sizes;
    }

    public void Clear()
    {
        _version++;
        _drawing = false;
        Document = null;
        _sizes = [];
        _pages = [];
        _scales = [];
        _drawn.Clear();
        _failed.Clear();
        _zoom = 1;
        Children.Clear();
        Width = Height = 0;
        FinishWaiting();
        InvalidateVisual();
    }

    /// <summary>쪽마다 room에 다 들어오는 크기로 자리를 잡는다. 그려 둔 그림은 다시 그릴 때까지 늘리거나 줄여서 보인다.</summary>
    public void Arrange(Size room, double dpi)
    {
        double Snap(double length) => Math.Round(length * dpi) / dpi;
        var fits = _sizes.Select(size => Math.Max(0.05, Math.Min(room.Width / size.Width, room.Height / size.Height))).ToArray();
        var width = _sizes.Select((size, i) => Snap(size.Width * fits[i])).DefaultIfEmpty(0).Max();
        var top = 0.0;
        _pages = new Rect[_sizes.Count];
        for (var i = 0; i < _pages.Length; i++)
        {
            var page = new Size(Snap(_sizes[i].Width * fits[i]), Snap(_sizes[i].Height * fits[i]));
            _pages[i] = new Rect(new Point(Snap((width - page.Width) / 2), top), page);
            top = Snap(_pages[i].Bottom + DividerHeight);
        }
        _scales = fits.Select(fit => fit * dpi).ToArray();
        Width = width;
        Height = _pages.Length == 0 ? 0 : _pages[^1].Bottom;
        foreach (var (page, drawing) in _drawn) Place(drawing.Image, _pages[page]);
        InvalidateVisual();
    }

    /// <summary>그 높이에 있는 쪽. 구분선은 위쪽에 붙은 것으로 본다.</summary>
    public int PageAt(double y)
    {
        int low = 0, high = _pages.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_pages[middle].Top <= y) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    /// <summary>쪽을 화면에 맞춰 보일 때 이 화면의 위쪽 끝이 놓일 자리. 화면보다 작은 쪽은 가운데에, 큰 쪽은 맨 위부터 보인다.</summary>
    public double OffsetOf(int page, double zoom, double viewport) =>
        Math.Max(0, (viewport - _pages[page].Height * zoom) / 2) - _pages[page].Top * zoom;

    /// <summary>첫 쪽보다 위나 마지막 쪽보다 아래로 넘어가지 않게 맞춘다.</summary>
    public double ClampOffset(double offset, double zoom, double viewport)
    {
        var last = _pages[^1];
        var bottom = last.Height * zoom <= viewport ? OffsetOf(_pages.Length - 1, zoom, viewport) : viewport - last.Bottom * zoom;
        return Math.Clamp(offset, bottom, OffsetOf(0, zoom, viewport));
    }

    /// <summary>보고 있는 높이를 알린다. 아직 그리지 않은 쪽을 가까운 것부터 그린다.</summary>
    public void Look(double top, double bottom)
    {
        _viewTop = top;
        _viewBottom = bottom;
        _ = DrawAsync();
    }

    /// <summary>쪽을 이 확대 배율에 맞춰 또렷하게 다시 그린다. 화면 가운데의 쪽을 그리면 끝난다.</summary>
    public Task SharpenAsync(double zoom)
    {
        _zoom = zoom;
        _failed.Clear();
        _centerDrawn ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drawn = _centerDrawn.Task;
        _ = DrawAsync();
        return drawn;
    }

    private async Task DrawAsync()
    {
        if (_drawing || Document is not { } document) return;
        _drawing = true;
        var version = _version;
        while (Next() is var (page, scale))
        {
            try
            {
                var image = await Task.Run(() => document.RenderPage(page, scale));
                if (version != _version) return;
                Put(page, image, scale);
            }
            catch (Exception ex)
            {
                if (version != _version) return;
                _failed.Add(page);
                Failed?.Invoke(ex);
            }
        }
        _drawing = false;
    }

    /// <summary>다음에 그릴 쪽과 배율. 두지 않을 쪽의 그림은 버린다. 더 그릴 것이 없으면 null.</summary>
    private (int Page, double Scale)? Next()
    {
        var wanted = Wanted();
        foreach (var page in _drawn.Keys.Except(wanted.Select(w => w.Page)).ToList())
        {
            Children.Remove(_drawn[page].Image);
            _drawn.Remove(page);
        }
        foreach (var (page, scale, _) in wanted)
        {
            if (!Done(page, scale)) return (page, scale);
            // 화면 가운데의 쪽이 맨 앞에 있다.
            FinishWaiting();
        }
        FinishWaiting();
        return null;
    }

    private bool Done(int page, double scale) => _failed.Contains(page) || (_drawn.TryGetValue(page, out var drawing) && drawing.Scale == scale);

    /// <summary>
    /// 그려 둘 쪽을 먼저 그릴 순서로. 보고 있는 쪽은 언제나 또렷하게 그리고, 그 앞뒤는 가까운 것부터 메모리가 남는 만큼 그린다.
    /// 확대해서 메모리가 모자라면 확대하지 않은 크기로라도 그려 두어 넘어갈 때 빈 종이가 보이지 않게 한다.
    /// </summary>
    private List<(int Page, double Scale, bool Visible)> Wanted()
    {
        var wanted = new List<(int, double, bool)>();
        if (_pages.Length == 0) return wanted;
        int first = PageAt(_viewTop), last = PageAt(_viewBottom);
        var left = ImageBudget;
        var center = PageAt((_viewTop + _viewBottom) / 2);
        foreach (var page in Enumerable.Range(first, last - first + 1).OrderBy(page => Math.Abs(page - center)))
        {
            wanted.Add((page, SharpScale(page), true));
            left -= Bytes(page, SharpScale(page));
        }
        var sharp = true;
        for (var step = 1; last + step < _pages.Length || first - step >= 0; step++)
        {
            foreach (var page in new[] { last + step, first - step })
            {
                if (page < 0 || page >= _pages.Length) continue;
                sharp = sharp && Bytes(page, SharpScale(page)) <= left;
                var scale = sharp ? SharpScale(page) : _scales[page];
                left -= Bytes(page, scale);
                // 바로 앞뒤 쪽은 메모리가 모자라도 그려 둔다.
                if (left < 0 && step > 1) return wanted;
                wanted.Add((page, scale, false));
            }
        }
        return wanted;
    }

    private double SharpScale(int page) =>
        Math.Max(_scales[page], Math.Min(_scales[page] * _zoom, MaxRenderSide / Math.Max(_sizes[page].Width, _sizes[page].Height)));

    private double Bytes(int page, double scale) => _sizes[page].Width * scale * _sizes[page].Height * scale * 4;

    private void Put(int page, BitmapSource source, double scale)
    {
        if (!_drawn.TryGetValue(page, out var drawing))
        {
            drawing = new Drawing(new Image { Stretch = Stretch.Fill }, scale);
            RenderOptions.SetBitmapScalingMode(drawing.Image, BitmapScalingMode.HighQuality);
            Place(drawing.Image, _pages[page]);
            Children.Add(drawing.Image);
        }
        drawing.Image.Source = source;
        _drawn[page] = drawing with { Scale = scale };
    }

    private static void Place(Image image, Rect page)
    {
        SetLeft(image, page.X);
        SetTop(image, page.Y);
        image.Width = page.Width;
        image.Height = page.Height;
    }

    private void FinishWaiting()
    {
        _centerDrawn?.TrySetResult();
        _centerDrawn = null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        for (var i = 0; i < _pages.Length; i++)
        {
            dc.DrawRectangle(Brushes.White, null, _pages[i]);
            if (i == 0) continue;
            var wider = _pages[i].Width > _pages[i - 1].Width ? _pages[i] : _pages[i - 1];
            dc.DrawRectangle(Divider, null, new Rect(new Point(wider.Left, _pages[i - 1].Bottom), new Point(wider.Right, _pages[i].Top)));
        }
    }
}

/// <summary>화면보다 커도 잘리지 않는 Grid. 넘친 부분은 변환으로 옮겨서 보이므로, 배치할 때 잘라 내면 안 된다.</summary>
internal sealed class UnclippedGrid : Grid
{
    protected override Geometry? GetLayoutClip(Size layoutSlotSize) => null;
}
