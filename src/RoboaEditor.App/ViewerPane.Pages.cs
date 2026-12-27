using System.Windows;
using System.Windows.Media;

namespace RoboaEditor.App;

/// <summary>
/// 쪽으로 그린 문서를 이어서 스크롤하는 화면. 쪽을 이어 붙이고 미리 그리는 일은 PageStrip이 하고, 여기서는 어디를 얼마나 크게 볼지 정한다.
/// 자리와 배율은 PageHost의 변환 하나로 잡고, 휠과 키로 옮길 때는 가려던 자리까지 부드럽게 미끄러진다.
/// </summary>
public partial class ViewerPane
{
    // 미끄러져 가는 중인 세로 자리와 지금 자리. 멈춰 있으면 _glideTo가 null이다.
    private double? _glideTo;
    private double _glideAt;
    private TimeSpan? _glideTime;
    // 화면 가운데에 있는 자리(쪽 높이에 대한 비율). 창 크기가 바뀌어도 여기를 가운데에 둔다.
    private (int Page, double Ratio) _pageAnchor = (0, 0.5);
    private (int First, int Last) _pagesInView;

    /// <summary>쪽을 이어 붙인 화면에 지금 문서가 놓여 있는지.</summary>
    private bool PagesShown => _kind == MediaKind.Document && _document is not null && Pages.Document == _document && Pages.Arranged;

    /// <summary>문서를 화면에 놓고 지금 크기와 배율에 맞춰 또렷하게 그린다. 화면 가운데의 쪽을 그리면 끝난다. 쪽 보기가 가려져 있으면 아무것도 하지 않는다.</summary>
    private async Task ShowPagesAsync()
    {
        if (_document is not { } document || Stage.ActualWidth < 1 || Stage.ActualHeight < 1) return;
        UpdatePageUi();
        if (Reading || (_webActive && !StampMode)) return;
        var version = ++_pagesVersion;
        try
        {
            if (Pages.Document != document)
            {
                var sizes = await Task.Run(() => Enumerable.Range(0, document.PageCount).Select(document.GetPageSize).ToList());
                if (version != _pagesVersion) return;
                Pages.Load(document, sizes);
                PageHost.HorizontalAlignment = HorizontalAlignment.Left;
                PageHost.VerticalAlignment = VerticalAlignment.Top;
                if (_page != _pageAnchor.Page) _pageAnchor = (_page, 0.5);
            }
            ArrangePages();
            await Pages.SharpenAsync(StageZoom);
        }
        catch (Exception ex)
        {
            if (version == _pagesVersion) ShowStatus($"쪽을 그리지 못했어요: {ex.Message}");
        }
    }

    /// <summary>다른 파일을 띄우기 직전에 부른다.</summary>
    private void ClearPages()
    {
        StopGlide();
        Pages.Clear();
        _pagesInView = default;
        _pageAnchor = (0, 0.5);
        PageHost.HorizontalAlignment = HorizontalAlignment.Center;
        PageHost.VerticalAlignment = VerticalAlignment.Center;
    }

    /// <summary>지금 화면 크기에 맞춰 쪽들의 자리를 다시 잡고, 보던 곳을 그대로 가운데에 둔다.</summary>
    private void ArrangePages()
    {
        if (_document is not { PageCount: > 0 } document || Pages.Document != document || Stage.ActualWidth < 1 || Stage.ActualHeight < 1) return;
        var (page, ratio) = _pageAnchor;
        Pages.Arrange(new Size(Math.Max(1, Stage.ActualWidth - 2 * DocumentMargin), Math.Max(1, Stage.ActualHeight - 2 * DocumentMargin)),
            VisualTreeHelper.GetDpi(this).DpiScaleX);
        var bounds = Pages.Page(page);
        var matrix = PageHost.RenderTransform.Value;
        matrix.OffsetY = Stage.ActualHeight / 2 - (bounds.Y + bounds.Height * ratio) * matrix.M22;
        SetStageTransform(matrix);
        RefreshStamps();
    }

    /// <summary>쪽들을 그 자리에 놓는다. 화면을 벗어나지 않게 하고, 글자가 번지지 않게 화면 픽셀에 맞춘다.</summary>
    private void PlacePages(Matrix matrix)
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double Snap(double offset) => Math.Round(offset * dpi) / dpi;
        matrix.OffsetX = Snap(Settle(matrix.OffsetX, 0, Pages.Width * matrix.M11, Stage.ActualWidth));
        matrix.OffsetY = Snap(Pages.ClampOffset(matrix.OffsetY, matrix.M22, Stage.ActualHeight));
        PageHost.RenderTransform = new MatrixTransform(matrix);
        PageHost.Cursor = matrix.M11 > 1.001 && !StampMode ? System.Windows.Input.Cursors.Hand : null;
        FollowPages();
    }

    /// <summary>보는 자리에 맞춰 지금 쪽을 정하고 그 언저리를 그리게 한다. 미끄러지는 중이면 가려는 자리를 본 것으로 친다.</summary>
    private void FollowPages()
    {
        var matrix = PageHost.RenderTransform.Value;
        var offset = _glideTo ?? matrix.OffsetY;
        double At(double y, double from) => (y - from) / matrix.M22;
        var center = At(Stage.ActualHeight / 2, offset);
        var page = Pages.PageAt(center);
        var bounds = Pages.Page(page);
        _pageAnchor = (page, (center - bounds.Y) / bounds.Height);
        if (page != _page)
        {
            _page = page;
            UpdatePageUi();
        }
        Pages.Look(At(0, offset), At(Stage.ActualHeight, offset));

        var inView = (Pages.PageAt(At(0, Math.Max(offset, matrix.OffsetY))), Pages.PageAt(At(Stage.ActualHeight, Math.Min(offset, matrix.OffsetY))));
        if (inView == _pagesInView) return;
        _pagesInView = inView;
        // 끌고 있는 도장을 다시 만들면 손에서 놓치므로, 놓은 뒤에 그린다.
        if (_draggingStamp is null) RefreshStamps();
    }

    /// <summary>쪽들을 dy만큼 옮긴다(위로 굴리면 양수). 미끄러지는 중이면 가려던 자리에서 더 간다.</summary>
    private void ScrollPages(double dy)
    {
        if (PagesShown) GlideTo((_glideTo ?? PageHost.RenderTransform.Value.OffsetY) + dy);
    }

    private void GoToPage(int page, bool smooth = true)
    {
        if (_document is null) return;
        page = Math.Clamp(page, 0, _document.PageCount - 1);
        if (Reading)
        {
            ReadPage(page);
            return;
        }
        if (!PagesShown)
        {
            _page = page;
            UpdatePageUi();
            return;
        }
        var matrix = PageHost.RenderTransform.Value;
        matrix.OffsetY = Pages.OffsetOf(page, matrix.M22, Stage.ActualHeight);
        // 멀리 갈 때는 사이의 쪽을 훑지 않고 바로 간다.
        if (smooth && Math.Abs(page - _page) <= 1) GlideTo(matrix.OffsetY);
        else SetStageTransform(matrix);
    }

    private void GlideTo(double offset)
    {
        var matrix = PageHost.RenderTransform.Value;
        if (_glideTo is null)
        {
            _glideAt = matrix.OffsetY;
            _glideTime = null;
            CompositionTarget.Rendering += OnGlide;
        }
        _glideTo = Pages.ClampOffset(offset, matrix.M22, Stage.ActualHeight);
        FollowPages();
    }

    private void OnGlide(object? sender, EventArgs e)
    {
        if (_glideTo is not { } target) return;
        if (!PagesShown)
        {
            StopGlide();
            return;
        }
        var now = ((RenderingEventArgs)e).RenderingTime;
        var elapsed = now - (_glideTime ?? now);
        if (_glideTime is not null && elapsed <= TimeSpan.Zero) return;
        _glideTime = now;
        _glideAt += (target - _glideAt) * Motion.GlideProgress(elapsed);
        if (Math.Abs(target - _glideAt) < 0.5)
        {
            _glideAt = target;
            StopGlide();
        }
        var matrix = PageHost.RenderTransform.Value;
        matrix.OffsetY = _glideAt;
        PlacePages(matrix);
    }

    private void StopGlide()
    {
        if (_glideTo is null) return;
        _glideTo = null;
        CompositionTarget.Rendering -= OnGlide;
    }

    /// <summary>창 크기나 배율이 바뀌는 동안에는 기다렸다가, 멈추면 지금 크기에 맞춰 쪽을 다시 그린다.</summary>
    private void ScheduleSharpen()
    {
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }
}
