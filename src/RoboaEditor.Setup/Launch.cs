using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RoboaEditor.Setup;

/// <summary>설치된 앱을 켠다. 표준 입출력도 그대로 물려주어, AI 도구가 이 파일을 MCP 서버로 켜도 앱과 바로 이어진다.</summary>
internal static class Launch
{
    // 앱이 바탕화면 아이콘의 자리를 지킬 수 있게, 사람이 누른 실행 파일을 알려 준다.
    private const string LauncherVariable = "ROBOA_EDITOR_LAUNCHER";
    // 평소에는 이 안에 앱의 창이 뜬다. 설치하거나 업데이트한 뒤 처음 켤 때는 백신이 앱을 검사하느라 더 걸린다.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan WindowWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    /// <summary>창 없이 도는 앱을 켜고 끝날 때까지 기다린다. 앱이 끝나며 남긴 값을 돌려준다.</summary>
    public static int Serve(string app, string[] args)
    {
        var made = Create(app, args, shareStreams: true);
        WaitForSingleObject(made.Process, -1);
        GetExitCodeProcess(made.Process, out var code);
        return code;
    }

    /// <summary>앱을 켠다. 창이 뜨는 데 오래 걸리면 그때까지 여는 중이라고 알린다. window는 방금 설치하면서 띄워 둔 창이다.</summary>
    public static void Open(string app, string[] args, SetupWindow window)
    {
        // 처음 켜는 실행 파일은 켜는 일 자체가 백신 검사를 기다리므로 뒤에서 켠다.
        var starting = Task.Run(() =>
        {
            var made = Create(app, args, shareStreams: false);
            AllowSetForegroundWindow(made.ProcessId);
            return Process.GetProcessById(made.ProcessId);
        });
        bool Ready()
        {
            if (!starting.IsCompleted) return false;
            if (starting.IsFaulted) return true;
            starting.Result.Refresh();
            return starting.Result.HasExited || starting.Result.MainWindowHandle != IntPtr.Zero;
        }
        var until = DateTime.UtcNow + Patience;
        while (window is null && !Ready())
        {
            if (DateTime.UtcNow > until) window = SetupWindow.Opening();
            else Thread.Sleep(Poll);
        }
        window?.StayUntil(Ready, WindowWait);
        starting.GetAwaiter().GetResult();
    }

    private static ProcessInformation Create(string app, string[] args, bool shareStreams)
    {
        Environment.SetEnvironmentVariable(LauncherVariable, typeof(Launch).Assembly.Location);
        var command = new StringBuilder(string.Join(" ", new[] { app }.Concat(args).Select(Quote)));
        var startup = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)) };
        if (shareStreams)
        {
            startup.Flags = UseStdHandles;
            startup.Input = GetStdHandle(-10);
            startup.Output = GetStdHandle(-11);
            startup.Error = GetStdHandle(-12);
            foreach (var handle in new[] { startup.Input, startup.Output, startup.Error }) SetHandleInformation(handle, Inherit, Inherit);
        }
        if (!CreateProcess(app, command, IntPtr.Zero, IntPtr.Zero, shareStreams, 0, IntPtr.Zero, null, ref startup, out var made)) throw new Win32Exception();
        return made;
    }

    // Windows의 인자 나누기 규칙: 따옴표 앞의 역슬래시는 두 배로 적는다.
    private static string Quote(string text)
    {
        if (text.Length > 0 && text.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return text;
        var quoted = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in text)
        {
            if (c == '\\') { slashes++; continue; }
            quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }

    private const int UseStdHandles = 0x100;
    private const int Inherit = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, CharsWide, CharsHigh, Fill, Flags;
        public short Show, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string app, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inherit,
        int flags, IntPtr environment, string folder, ref StartupInfo startup, out ProcessInformation made);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);

    [DllImport("kernel32.dll")]
    private static extern int WaitForSingleObject(IntPtr handle, int milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out int code);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);
}
