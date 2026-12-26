using System.Runtime.InteropServices;
using System.Windows.Interop;
using RoboaEditor.App;

namespace RoboaEditor.Tests;

public static class WindowFrameTests
{
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeMethods.Rect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref NativeMethods.Rect point);

    public static void 좌우와_아래의_크기_조절_테두리가_내용_바깥에_있다() => UiThread.Run(() =>
    {
        // 창을 보이지 않고 핸들만 만들어 잰다.
        var window = new MainWindow([]);
        try
        {
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            NativeMethods.GetWindowRect(hwnd, out var whole);
            GetClientRect(hwnd, out var client);
            var origin = default(NativeMethods.Rect);
            ClientToScreen(hwnd, ref origin);
            Check.Equal(whole.Top, origin.Top);
            Check.True(origin.Left > whole.Left, "왼쪽 테두리를 내용이 덮어요");
            Check.True(origin.Left + client.Right < whole.Right, "오른쪽 테두리를 내용이 덮어요");
            Check.True(origin.Top + client.Bottom < whole.Bottom, "아래쪽 테두리를 내용이 덮어요");
        }
        finally
        {
            window.Close();
        }
    });
}
