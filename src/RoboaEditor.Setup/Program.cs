using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;

namespace RoboaEditor.Setup;

/// <summary>
/// 받는 실행 파일. 앱이 없거나 이 파일이 더 새 버전이면 설치하고, 받은 인자를 그대로 넘겨 앱을 켠다.
/// </summary>
internal static class Program
{
    // 창 없이 도는 앱(AI 연동)으로 켰을 때의 인자. 설치할 때도 창을 띄우지 않는다.
    private const string McpFlag = "--mcp";
    private const string UninstallFlag = "--uninstall";
    private const string QuietFlag = "--quiet";

    [STAThread]
    private static int Main(string[] args)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        if (args.Contains(UninstallFlag)) return Uninstaller.Run(UninstallFlag, args.Contains(QuietFlag) ? QuietFlag : null);

        var mcp = args.Contains(McpFlag);
        SetupWindow window = null;
        if (NeedsInstall())
        {
            // 여러 번 두 번 눌러도 한 번만 설치한다. 나중 것은 기다렸다가 받은 파일만 넘긴다.
            using var turn = new Mutex(false, Installation.Name + ".setup");
            try { turn.WaitOne(); }
            catch (AbandonedMutexException) { }
            try
            {
                if (NeedsInstall())
                {
                    if (mcp) Installer.Install(null);
                    else window = SetupWindow.Install();
                }
            }
            catch (Exception ex) when (mcp && ex is IOException or WebException or UnauthorizedAccessException or InvalidDataException)
            {
                Console.Error.WriteLine(ex.Message);
            }
            finally
            {
                turn.ReleaseMutex();
            }
        }
        if (Installation.InstalledVersion() is not { } version) return 1;
        if (mcp) return Launch.Serve(Installation.AppOf(version), args);
        Launch.Open(Installation.AppOf(version), args, window);
        return 0;
    }

    private static bool NeedsInstall() => !(Installation.InstalledVersion() >= Installer.Version);
}
