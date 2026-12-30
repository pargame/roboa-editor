using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 전체 화면의 조작 막대. 동영상과 웹 편집기는 제 창에 그려져 WPF로 덮을 수 없으므로, 막대를 팝업(FloatingBar)에 옮겨 담아 위에 겹친다.
/// 포인터를 움직이면 막대가 나타나고, 멈춘 채 두면 포인터와 함께 숨는다. 그 창들 위의 마우스 움직임은 WPF에 오지 않으므로 포인터 자리를 때때로 읽는다.
/// </summary>
public partial class ViewerPane
{
    private static readonly TimeSpan PointerCheck = TimeSpan.FromMilliseconds(100);
    // 책상이 흔들려 움직인 것은 움직인 것으로 보지 않는다(물리 픽셀).
    private const int PointerSlack = 3;

    private readonly DispatcherTimer _pointerTimer = new() { Interval = PointerCheck };
    private NativeMethods.ScreenPoint _pointer;
    private long _pointerMovedAt;
    private bool _pointerHidden;

    private void SetUpFullscreenBar()
    {
        FloatingBar.CustomPopupPlacementCallback = (popup, target, _) =>
            [new CustomPopupPlacement(new Point(0, target.Height - popup.Height), PopupPrimaryAxis.None)];
        _pointerTimer.Tick += (_, _) => FollowPointer(NativeMethods.CursorPosition(), Shell?.IsActive == true, Environment.TickCount64);
    }

    /// <summary>창이 전체 화면에 들어가거나 나올 때 조작 막대를 영상 위에 겹치는 팝업으로 옮기거나 제자리로 되돌린다.</summary>
    public void ApplyFullscreen(bool fullscreen)
    {
        if (_fullscreen == fullscreen) return;
        _fullscreen = fullscreen;
        var (from, to) = fullscreen ? (BarSlot, FloatingSlot) : (FloatingSlot, BarSlot);
        from.Child = null;
        to.Child = ControlBar;
        WatchPointer();
    }

    /// <summary>막대를 숨긴 채로 시작해, 이 탭이 전체 화면으로 보이는 동안에만 포인터를 지켜본다.</summary>
    private void WatchPointer()
    {
        FloatingBar.IsOpen = false;
        HidePointer(false);
        _pointer = NativeMethods.CursorPosition();
        _pointerMovedAt = Environment.TickCount64;
        _pointerTimer.IsEnabled = _fullscreen && _shown && !_released;
    }

    /// <param name="at">포인터 자리(물리 픽셀).</param>
    /// <param name="active">이 창을 쓰는 중인지. 다른 앱으로 넘어가면 막대가 그 앱을 가리지 않게 숨긴다.</param>
    /// <param name="now">지금 시각(밀리초).</param>
    internal void FollowPointer(NativeMethods.ScreenPoint at, bool active, long now)
    {
        if (MenuPinDrag.Active) return;
        var moved = Math.Abs(at.X - _pointer.X) > PointerSlack || Math.Abs(at.Y - _pointer.Y) > PointerSlack;
        if (moved) (_pointer, _pointerMovedAt) = (at, now);
        if (!active)
        {
            FloatingBar.IsOpen = false;
            HidePointer(false);
        }
        else if (moved)
        {
            HidePointer(false);
            // 도장이나 표의 칸을 끄는 중에는 아래쪽을 가리지 않는다.
            if (IsOver(at) && Mouse.Captured is null) FloatingBar.IsOpen = true;
        }
        else if (now - _pointerMovedAt >= IVideoBackend.PointerIdle.TotalMilliseconds && !UsingBar)
        {
            FloatingBar.IsOpen = false;
            HidePointer(IsOver(at));
        }
    }

    // 막대에서 연 메뉴는 열려 있는 동안 마우스를 쥐고 있다.
    private bool UsingBar => ControlBar.IsMouseOver || ControlBar.IsMouseCaptureWithin || Mouse.Captured is MenuBase;

    private bool IsOver(NativeMethods.ScreenPoint at) =>
        PresentationSource.FromVisual(this) is not null && new Rect(RenderSize).Contains(PointFromScreen(new Point(at.X, at.Y)));

    private void HidePointer(bool hide)
    {
        if (_pointerHidden == hide) return;
        _pointerHidden = hide;
        Mouse.OverrideCursor = hide ? Cursors.None : null;
    }
}
