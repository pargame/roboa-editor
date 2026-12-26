using System.Runtime.InteropServices;

namespace RoboaEditor.App;

internal static class NativeMethods
{
    public const int DwmUseImmersiveDarkMode = 20;
    public const int DwmCaptionColor = 35;
    public const int DwmTextColor = 36;

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hwnd);

    public const int ShowRestore = 9;
    public const int AnyProcess = -1;

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);

    /// <summary>방금 사용자가 켠 이 프로세스가 가진, 창을 앞으로 올릴 권한을 다른 프로세스도 쓰게 한다.</summary>
    [DllImport("user32.dll")]
    public static extern bool AllowSetForegroundWindow(int processId);

    public const int WmNcCalcSize = 0x0083;
    public const int WmNcHitTest = 0x0084;
    public const int WmNcMouseMove = 0x00A0;
    public const int WmNcLButtonDown = 0x00A1;
    public const int WmNcLButtonUp = 0x00A2;
    public const int WmNcMouseLeave = 0x02A2;
    public static readonly IntPtr HtMaxButton = new(9);

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Window;
        public uint HoverTime;
    }

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TrackMouseEventInfo info);

    /// <summary>마우스가 창의 제목 줄 영역을 떠날 때 WM_NCMOUSELEAVE를 받게 한다.</summary>
    public static void TrackNonClientLeave(IntPtr hwnd)
    {
        const uint leave = 0x00000002, nonClient = 0x00000010;
        var info = new TrackMouseEventInfo { Size = Marshal.SizeOf<TrackMouseEventInfo>(), Flags = leave | nonClient, Window = hwnd };
        TrackMouseEvent(ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hwnd, [Out] char[] name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, [Out] char[] text, int capacity);

    public const uint WmCommand = 0x0111;

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern int GetDlgCtrlID(IntPtr hwnd);

    public const int IdOk = 1;

    [DllImport("user32.dll")]
    public static extern IntPtr GetDlgItem(IntPtr dialog, int id);

    /// <summary>창 제목 줄의 글.</summary>
    public static string WindowTitle(IntPtr hwnd)
    {
        var text = new char[256];
        return new string(text, 0, Math.Max(0, GetWindowText(hwnd, text, text.Length)));
    }

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    /// <summary>투명한 크기 조절 테두리를 뺀, 눈에 보이는 창의 자리. 읽지 못하면 창 전체의 자리다.</summary>
    public static bool GetVisibleRect(IntPtr hwnd, out Rect rect)
    {
        const int extendedFrameBounds = 9;
        return DwmGetWindowAttribute(hwnd, extendedFrameBounds, out rect, Marshal.SizeOf<Rect>()) == 0 || GetWindowRect(hwnd, out rect);
    }

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    public static extern IntPtr DefWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    /// <summary>화면 좌표(물리 픽셀)의 한 점. 모니터를 가리킬 때 쓴다.</summary>
    public readonly record struct ScreenPoint(int X, int Y)
    {
        public override string ToString() => $"{X},{Y}";

        public static ScreenPoint? Parse(string? text) =>
            text?.Split(',') is [var x, var y] && int.TryParse(x, out var px) && int.TryParse(y, out var py) ? new ScreenPoint(px, py) : null;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(ScreenPoint point, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out ScreenPoint point);

    public static ScreenPoint CursorPosition() => GetCursorPos(out var cursor) ? cursor : default;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    /// <summary>마우스가 아래 창으로 지나가고, 활성 창이 되거나 Alt+Tab에 나오지 않는 창으로 만든다.</summary>
    public static void MakeClickThrough(IntPtr hwnd)
    {
        const int extendedStyle = -20;
        const long transparent = 0x20, toolWindow = 0x80, noActivate = 0x08000000;
        SetWindowLongPtr(hwnd, extendedStyle, new IntPtr(GetWindowLongPtr(hwnd, extendedStyle).ToInt64() | transparent | toolWindow | noActivate));
    }

    /// <summary>그 점이 있는(가장 가까운) 모니터의 작업 영역. 읽지 못하면 null.</summary>
    public static Rect? WorkAreaAt(ScreenPoint point)
    {
        const uint nearest = 2;
        var monitor = MonitorFromPoint(point, nearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) ? info.Work : null;
    }

    /// <summary>창이 놓인 모니터를 가리키는 점(그 모니터 작업 영역의 가운데). 창이 없거나 읽지 못하면 마우스 포인터 자리.</summary>
    public static ScreenPoint MonitorPointOf(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && WorkAreaOf(hwnd) is { } work) return new ScreenPoint((work.Left + work.Right) / 2, (work.Top + work.Bottom) / 2);
        return CursorPosition();
    }

    /// <summary>
    /// 창을 그 점이 있는 모니터의 작업 영역 가운데에 둔다. size가 그 작업 영역에 맞는 크기(물리 픽셀)를 주면 그 크기로 바꾸고,
    /// null을 주거나 size가 없으면 지금 크기를 쓴다. 작업 영역보다 크면 맞게 줄인다.
    /// </summary>
    public static void CenterOnMonitor(IntPtr hwnd, ScreenPoint point, Func<Rect, (int Width, int Height)?>? size = null)
    {
        if (WorkAreaAt(point) is not { } work || !GetWindowRect(hwnd, out var rect)) return;
        var (wanted, wantedHeight) = size?.Invoke(work) ?? (rect.Right - rect.Left, rect.Bottom - rect.Top);
        int width = Math.Min(wanted, work.Right - work.Left);
        int height = Math.Min(wantedHeight, work.Bottom - work.Top);
        PlaceWindow(hwnd, work.Left + (work.Right - work.Left - width) / 2, work.Top + (work.Bottom - work.Top - height) / 2, width, height);
    }

    /// <summary>창이 놓인(가장 가까운) 모니터의 작업 영역(작업 표시줄을 뺀 곳). 읽지 못하면 null.</summary>
    public static Rect? WorkAreaOf(IntPtr hwnd)
    {
        const uint nearest = 2;
        var monitor = MonitorFromWindow(hwnd, nearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) ? info.Work : null;
    }

    /// <summary>겹침 순서는 그대로 두고 창 자리와 크기를 정한다.</summary>
    public static void PlaceWindow(IntPtr hwnd, int x, int y, int width, int height)
    {
        const uint noZOrder = 0x0004, noActivate = 0x0010;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, noZOrder | noActivate);
    }

    /// <summary>창의 자리는 그대로 두고 테두리와 내용의 경계만 다시 정하게 한다.</summary>
    public static void RefreshFrame(IntPtr hwnd)
    {
        const uint noSize = 0x0001, noMove = 0x0002, noZOrder = 0x0004, noActivate = 0x0010, frameChanged = 0x0020;
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, noSize | noMove | noZOrder | noActivate | frameChanged);
    }

    /// <summary>크기와 겹침 순서는 그대로 두고 창 자리만 옮긴다.</summary>
    public static void MoveWindow(IntPtr hwnd, int x, int y)
    {
        const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, noSize | noZOrder | noActivate);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void SetDwmInt(IntPtr hwnd, int attribute, int value) =>
        DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    /// <summary>탐색기와 같은 방식으로 파일 이름을 비교한다("2.jpg"가 "10.jpg"보다 앞).</summary>
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    public static extern int StrCmpLogicalW(string a, string b);
}

internal sealed class NaturalFileNameComparer : IComparer<string>
{
    public static readonly NaturalFileNameComparer Instance = new();

    public int Compare(string? x, string? y) =>
        NativeMethods.StrCmpLogicalW(System.IO.Path.GetFileName(x) ?? "", System.IO.Path.GetFileName(y) ?? "");
}
