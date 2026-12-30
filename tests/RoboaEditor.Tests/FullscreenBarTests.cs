using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using RoboaEditor.App;
using RoboaEditor.Core;

namespace RoboaEditor.Tests;

// 전체 화면에서 포인터를 움직이면 조작 막대가 나타나고, 멈추거나 다른 앱으로 넘어가면 숨는지. 포인터 자리와 시각은 지어서 넣는다.
public static class FullscreenBarTests
{
    private static readonly long Idle = (long)IVideoBackend.PointerIdle.TotalMilliseconds;

    private sealed class Screen(ViewerPane pane)
    {
        private long _now = Environment.TickCount64;

        public ViewerPane Pane => pane;
        public Popup Floating => (Popup)pane.FindName("FloatingBar");
        public Border Bar => (Border)pane.FindName("ControlBar");
        public FrameworkElement Slot => (FrameworkElement)pane.FindName("BarSlot");

        /// <summary>after만큼 지난 뒤 포인터가 탭 안의 이 자리에 있는 것으로 알린다.</summary>
        public void Pointer(double x, double y, long after = 100, bool active = true)
        {
            var at = pane.PointToScreen(new Point(x, y));
            pane.FollowPointer(new((int)at.X, (int)at.Y), active, _now += after);
        }
    }

    private static void Fullscreen(Action<Screen> work) => UiThread.Run(() =>
    {
        var pane = new ViewerPane(new PluginHost(), null);
        using var source = new HwndSource(new HwndSourceParameters("fullscreen-test") { Width = 800, Height = 400, WindowStyle = 0 }) { RootVisual = pane };
        pane.Measure(new Size(800, 400));
        pane.Arrange(new Rect(0, 0, 800, 400));
        pane.UpdateLayout();
        // 팝업은 화면이 다 불려온(Loaded) 뒤에야 열린다.
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        pane.ApplyFullscreen(true);
        try
        {
            work(new Screen(pane));
        }
        finally
        {
            pane.Release();
        }
    });

    public static void 포인터를_움직이면_막대가_내용_위에_겹쳐_나타난다() => Fullscreen(screen =>
    {
        Check.True(!screen.Floating.IsOpen, "움직이기 전부터 막대가 떠 있어요");
        screen.Pointer(100, 100);
        Check.True(screen.Floating.IsOpen, "움직였는데 막대가 나타나지 않았어요");
        screen.Bar.UpdateLayout();
        Check.True(screen.Bar.IsVisible && screen.Bar.ActualHeight > 0, "막대가 비어 있어요");
        screen.Pane.UpdateLayout();
        Check.Equal(0.0, screen.Slot.ActualHeight);
        Check.True(Math.Abs(screen.Bar.ActualWidth - 800) < 1, $"막대 너비가 {screen.Bar.ActualWidth}예요");
        var bottom = screen.Pane.PointFromScreen(screen.Bar.PointToScreen(new Point(0, screen.Bar.ActualHeight))).Y;
        Check.True(Math.Abs(bottom - 400) <= 1, $"막대 아래 끝이 {bottom}에 있어요");
    });

    public static void 멈춘_채_두면_숨고_다시_움직이면_나타난다() => Fullscreen(screen =>
    {
        screen.Pointer(100, 100);
        screen.Pointer(100, 100, Idle - 1);
        Check.True(screen.Floating.IsOpen, "너무 일찍 숨었어요");
        screen.Pointer(101, 100, 1);
        Check.True(!screen.Floating.IsOpen, "멈춰 있는데 숨지 않았어요");
        screen.Pointer(140, 100);
        Check.True(screen.Floating.IsOpen, "다시 움직였는데 나타나지 않았어요");
    });

    public static void 다른_앱으로_넘어가거나_탭_밖에서_움직이면_나타나지_않는다() => Fullscreen(screen =>
    {
        screen.Pointer(100, 100);
        screen.Pointer(200, 100, active: false);
        Check.True(!screen.Floating.IsOpen, "다른 앱을 쓰는데 막대가 남았어요");
        screen.Pointer(300, 100, active: false);
        Check.True(!screen.Floating.IsOpen, "다른 앱을 쓰는데 막대가 나타났어요");
        screen.Pointer(900, 100);
        Check.True(!screen.Floating.IsOpen, "탭 밖에서 움직였는데 막대가 나타났어요");
    });

    public static void 막대가_떠_있을_때_나와도_제자리로_돌아온다() => Fullscreen(screen =>
    {
        for (var i = 1; i <= 2; i++)
        {
            screen.Pointer(100 * i, 100);
            Check.True(screen.Floating.IsOpen, "막대가 나타나지 않았어요");
            screen.Pane.ApplyFullscreen(false);
            screen.Pane.UpdateLayout();
            Check.True(!screen.Floating.IsOpen, "나왔는데 떠 있는 막대가 남았어요");
            Check.True(screen.Slot.ActualHeight > 0 && screen.Bar.IsVisible, "막대가 제자리로 돌아오지 않았어요");
            screen.Pane.ApplyFullscreen(true);
        }
    });
}
