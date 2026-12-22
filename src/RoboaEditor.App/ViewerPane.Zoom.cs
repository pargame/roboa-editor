using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RoboaEditor.App;

/// <summary>
/// 확대·축소. Ctrl+휠(커서 자리 기준), Ctrl+= / Ctrl+-(표에서는 행 추가·삭제라서 빼고), Ctrl+0(원래대로)은 어느 화면에서나 같다.
/// 사진과 쪽으로 그린 문서는 화면(PageHost)을 키우고 휠이나 끌기로 옮기며, 문서는 확대가 멈추면 그 배율로 쪽을 다시 그려 글자가 또렷하다.
/// 표와 글 고치기 화면은 내용을 키우고, 한글·Word 편집기는 편집기가 스스로 확대한다.
/// 다른 파일을 띄우면 원래 크기로 돌아간다.
/// </summary>
public partial class ViewerPane
{
    private const double MaxStageZoom = 12;
    private const double MinViewZoom = 0.5;
    private const double MaxViewZoom = 3;
    private const double ZoomKeyStep = 1.25;
    // 휠 한 칸(120)에 약 1.21배.
    private const double ZoomWheelBase = 1.0016;
    // 확대한 쪽을 다시 그릴 때 그림의 긴 변이 넘지 않을 픽셀. 넘으면 그만큼까지만 또렷하게 그린다.
    private const double MaxPageRenderSide = 8000;

    private enum ZoomSurface { None, Stage, Table, Text }

    private enum PageEntry { None, Top, Bottom }

    private double _viewZoom = 1;
    private double? _textBaseSize;
    private double? _paragraphBaseSize;
    // 확대한 채 휠로 쪽을 넘겼을 때 새 쪽의 어디부터 보일지.
    private PageEntry _pageEntry;
    private Point? _panFrom;
    private Matrix _panStart;

    private ZoomSurface CurrentZoomSurface =>
        _webActive && !StampMode ? ZoomSurface.None
        : TextEditing || Reading ? ZoomSurface.Text
        : _kind == MediaKind.Table ? ZoomSurface.Table
        : _kind is MediaKind.Image or MediaKind.Document ? ZoomSurface.Stage
        : ZoomSurface.None;

    private double StageZoom => PageHost.RenderTransform.Value.M11;
    private bool StageZoomed => StageZoom > 1.001;

    private void SetUpZoom()
    {
        Stage.PreviewMouseWheel += OnStagePreviewWheel;
        Stage.PreviewMouseDown += OnStagePanStart;
        Stage.PreviewMouseMove += OnStagePan;
        Stage.PreviewMouseUp += (_, _) => EndStagePan();
        Stage.LostMouseCapture += (_, _) => _panFrom = null;
    }

    /// <summary>Ctrl+= / Ctrl+- / Ctrl+0. 처리했으면 true.</summary>
    private bool HandleZoomKey(KeyEventArgs e)
    {
        var modifiers = KeyModifiers.Current;
        if (!modifiers.HasFlag(ModifierKeys.Control) || modifiers.HasFlag(ModifierKeys.Alt)) return false;
        var surface = CurrentZoomSurface;
        if (surface == ZoomSurface.None) return false;
        switch (e.Key)
        {
            case Key.D0 or Key.NumPad0: ResetZoom(); return true;
            case (Key.OemPlus or Key.Add) when surface != ZoomSurface.Table: ZoomBy(ZoomKeyStep, null); return true;
            case (Key.OemMinus or Key.Subtract) when surface != ZoomSurface.Table: ZoomBy(1 / ZoomKeyStep, null); return true;
            default: return false;
        }
    }

    /// <summary>지금 화면을 factor배 한다. at은 Stage 위의 기준점이고, 없으면 화면 가운데다.</summary>
    private void ZoomBy(double factor, Point? at)
    {
        switch (CurrentZoomSurface)
        {
            case ZoomSurface.Stage: ZoomStage(StageZoom * factor, at); break;
            case ZoomSurface.Table or ZoomSurface.Text: SetViewZoom(_viewZoom * factor); break;
        }
    }

    private void ResetZoom()
    {
        switch (CurrentZoomSurface)
        {
            case ZoomSurface.Stage:
                ResetStageZoom();
                ShowZoomStatus(1);
                break;
            case ZoomSurface.Table or ZoomSurface.Text:
                SetViewZoom(1);
                break;
        }
    }

    private void ShowZoomStatus(double zoom) => ShowStatus($"배율 {Math.Round(zoom * 100)}%");

    private void OnStagePreviewWheel(object sender, MouseWheelEventArgs e)
    {
        if (KeyModifiers.Current.HasFlag(ModifierKeys.Control))
        {
            if (CurrentZoomSurface == ZoomSurface.None) return;
            ZoomBy(Math.Pow(ZoomWheelBase, e.Delta), e.GetPosition(Stage));
            e.Handled = true;
            return;
        }
        if (CurrentZoomSurface != ZoomSurface.Stage) return;
        // 사진 고치기에서는 휠만으로 확대한다.
        if (PhotoMode)
        {
            ZoomStage(StageZoom * Math.Pow(ZoomWheelBase, e.Delta), e.GetPosition(Stage));
            e.Handled = true;
            return;
        }
        if (!StageZoomed) return;
        e.Handled = true;
        var shift = KeyModifiers.Current.HasFlag(ModifierKeys.Shift);
        if (ScrollStage(shift ? e.Delta : 0, shift ? 0 : e.Delta) || shift || _kind != MediaKind.Document) return;
        // 쪽 끝에서 더 굴리면 다음(이전) 쪽의 처음(끝)으로 넘어간다.
        var direction = e.Delta > 0 ? -1 : 1;
        if (_document is null || _page + direction < 0 || _page + direction >= _document.PageCount) return;
        _pageEntry = direction > 0 ? PageEntry.Top : PageEntry.Bottom;
        GoToPage(_page + direction);
    }

    private void ZoomStage(double scale, Point? at)
    {
        scale = Math.Clamp(scale, 1, MaxStageZoom);
        if (scale <= 1.001)
        {
            ResetStageZoom();
            ShowZoomStatus(1);
            return;
        }
        var matrix = PageHost.RenderTransform.Value;
        var point = Stage.TranslatePoint(at ?? new Point(Stage.ActualWidth / 2, Stage.ActualHeight / 2), PageHost);
        var factor = scale / matrix.M11;
        matrix.ScaleAtPrepend(factor, factor, point.X, point.Y);
        SetStageTransform(matrix);
        ShowZoomStatus(scale);
        if (_kind == MediaKind.Document) ScheduleRender();
    }

    private void ResetStageZoom()
    {
        var wasZoomed = StageZoomed;
        PageHost.RenderTransform = Transform.Identity;
        PageHost.Cursor = null;
        _photoOverlay.Zoom = 1;
        _pageEntry = PageEntry.None;
        // 크게 그려 둔 쪽은 화면 크기로 다시 그려 메모리를 돌려준다.
        if (wasZoomed && _kind == MediaKind.Document) ScheduleRender();
    }

    /// <summary>확대한 화면을 놓는다. 쪽이 화면보다 크면 가장자리가 화면 안쪽으로 들어오지 않게, 작으면 가운데에 둔다.</summary>
    private void SetStageTransform(Matrix matrix)
    {
        var origin = VisualTreeHelper.GetOffset(PageHost);
        matrix.OffsetX = Settle(matrix.OffsetX, origin.X, PageHost.ActualWidth * matrix.M11, Stage.ActualWidth);
        matrix.OffsetY = Settle(matrix.OffsetY, origin.Y, PageHost.ActualHeight * matrix.M22, Stage.ActualHeight);
        PageHost.RenderTransform = new MatrixTransform(matrix);
        _photoOverlay.Zoom = matrix.M11;
        PageHost.Cursor = matrix.M11 > 1.001 && !PhotoMode && !StampMode ? Cursors.Hand : null;
    }

    private static double Settle(double shift, double origin, double size, double room) =>
        size <= room ? (room - size) / 2 - origin : Math.Clamp(origin + shift, room - size, 0) - origin;

    /// <summary>확대한 화면을 옮긴다. 더 갈 곳이 없어 그대로면 false.</summary>
    private bool ScrollStage(double dx, double dy)
    {
        var before = PageHost.RenderTransform.Value;
        var matrix = before;
        matrix.Translate(dx, dy);
        SetStageTransform(matrix);
        var after = PageHost.RenderTransform.Value;
        return Math.Abs(after.OffsetX - before.OffsetX) > 0.5 || Math.Abs(after.OffsetY - before.OffsetY) > 0.5;
    }

    /// <summary>쪽을 새로 그린 뒤 부른다. 쪽 크기가 바뀌었을 수 있으므로 자리를 다시 맞추고, 휠로 넘어왔으면 처음이나 끝을 보인다.</summary>
    private void SettleStage()
    {
        if (!StageZoomed) return;
        var matrix = PageHost.RenderTransform.Value;
        if (_pageEntry != PageEntry.None) matrix.OffsetY = _pageEntry == PageEntry.Top ? double.MaxValue / 4 : double.MinValue / 4;
        _pageEntry = PageEntry.None;
        SetStageTransform(matrix);
    }

    /// <summary>쪽을 그릴 배율. 확대한 만큼 크게 그리되, 그림이 너무 커지지 않게 한다.</summary>
    private double PageRenderScale(Size page, double fit, double dpi) =>
        Math.Max(fit * dpi, Math.Min(fit * dpi * StageZoom, MaxPageRenderSide / Math.Max(page.Width, page.Height)));

    private void ScheduleRender()
    {
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    // 끌어서 옮기기: 확대했을 때 왼쪽 단추로(사진 고치기·도장 넣기 중에는 도구를 쓰므로 빼고), 오른쪽이나 가운데 단추로는 언제나.
    private void OnStagePanStart(object sender, MouseButtonEventArgs e)
    {
        if (CurrentZoomSurface != ZoomSurface.Stage) return;
        var grab = e.ChangedButton is MouseButton.Right or MouseButton.Middle
            ? PhotoMode || StageZoomed
            : e.ChangedButton == MouseButton.Left && StageZoomed && !PhotoMode && !StampMode;
        if (!grab) return;
        _panFrom = e.GetPosition(Stage);
        _panStart = PageHost.RenderTransform.Value;
        Stage.CaptureMouse();
        e.Handled = true;
    }

    private void OnStagePan(object sender, MouseEventArgs e)
    {
        if (_panFrom is not { } from) return;
        var by = e.GetPosition(Stage) - from;
        var matrix = _panStart;
        matrix.Translate(by.X, by.Y);
        if (matrix.M11 > 1.001) SetStageTransform(matrix);
        e.Handled = true;
    }

    private void EndStagePan()
    {
        if (_panFrom is null) return;
        _panFrom = null;
        Stage.ReleaseMouseCapture();
    }

    private void SetViewZoom(double zoom)
    {
        zoom = Math.Clamp(zoom, MinViewZoom, MaxViewZoom);
        if (Math.Abs(zoom - 1) < 0.02) zoom = 1;
        _viewZoom = zoom;
        ApplyViewZoom();
        ShowZoomStatus(zoom);
    }

    /// <summary>표·글 고치기 화면에 지금 배율을 입힌다. 글은 글자 크기를 바꿔서 줄이 창 너비에 맞게 다시 나뉜다.</summary>
    private void ApplyViewZoom()
    {
        TableView.LayoutTransform = _viewZoom == 1 ? Transform.Identity : new ScaleTransform(_viewZoom, _viewZoom);
        _textBaseSize ??= TextEditBox.FontSize;
        _paragraphBaseSize ??= ParagraphList.FontSize;
        TextEditBox.FontSize = _textBaseSize.Value * _viewZoom;
        ParagraphList.FontSize = _paragraphBaseSize.Value * _viewZoom;
        TextPreview.Zoom = _viewZoom * 100;
        if (TextPreview.Document is { } preview) FitPreviewWidth(preview);
    }

    /// <summary>다른 파일을 띄우기 직전에 부른다.</summary>
    private void ClearZoom()
    {
        ResetStageZoom();
        if (_viewZoom == 1) return;
        _viewZoom = 1;
        ApplyViewZoom();
    }
}
