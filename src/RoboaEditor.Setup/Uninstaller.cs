using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace RoboaEditor.Setup;

/// <summary>Windows 앱 목록에서 [제거]를 누르면 돈다. 설정과 도장은 따로 고르지 않으면 남긴다.</summary>
internal static class Uninstaller
{
    public static int Run(string flag, string quiet)
    {
        var self = typeof(Uninstaller).Assembly.Location;
        // 돌고 있는 자신과 현재 폴더는 지울 수 없으므로 임시 폴더에 베껴 거기서 지운다.
        if (string.Equals(self, Installation.Launcher, StringComparison.OrdinalIgnoreCase))
        {
            var copy = Path.Combine(Path.GetTempPath(), $"{Installation.Name}-uninstall-{Guid.NewGuid():N}.exe");
            File.Copy(self, copy);
            Process.Start(new ProcessStartInfo(copy, $"{flag} {quiet}") { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })?.Dispose();
            return 0;
        }
        var removed = quiet is not null ? RemoveQuietly() : SetupWindow.Uninstall();
        if (self.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) DeleteAfterExit(self);
        return removed ? 0 : 1;
    }

    private static bool RemoveQuietly()
    {
        try { return Remove(settings: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>앱을 지운다. 사람이 쓰는 창이 열려 있으면 아무것도 지우지 않고 false.</summary>
    public static bool Remove(bool settings)
    {
        var running = Running();
        try
        {
            if (running.Any(process => process.MainWindowHandle != IntPtr.Zero)) return false;
            // 창 없이 도는 것(AI 연동)은 끝낸다.
            foreach (var process in running)
            {
                try { process.Kill(); process.WaitForExit(5000); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            }
        }
        finally
        {
            foreach (var process in running) process.Dispose();
        }

        // 파일 연결은 앱이 등록했으므로 앱이 지운다.
        if (Installation.InstalledVersion() is { } version)
            using (var app = Process.Start(new ProcessStartInfo(Installation.AppOf(version), "--unregister") { UseShellExecute = false })) app?.WaitForExit(30000);
        foreach (var link in new[] { Installer.StartMenuLink, Installer.DesktopLink })
            if (File.Exists(link) && string.Equals(Shortcut.TargetOf(link), Installation.Launcher, StringComparison.OrdinalIgnoreCase)) File.Delete(link);
        Directory.Delete(Installation.Root, true);
        Registry.CurrentUser.DeleteSubKeyTree(Installer.UninstallKey, false);
        if (settings && Directory.Exists(Installation.UserData)) Directory.Delete(Installation.UserData, true);
        return true;
    }

    private static List<Process> Running() => Process.GetProcessesByName(Installation.Name).Where(process =>
    {
        try { return process.MainModule.FileName.StartsWith(Installation.Root + "\\", StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return false; }
    }).ToList();

    private static void DeleteAfterExit(string path) =>
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & del \"{path}\"") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
}
