using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RoboaEditor.App;

/// <summary>
/// 이 앱이 설치된 자리. 버전마다 폴더가 따로 있고 그 위의 실행 파일(RoboaEditor.Setup)이 current 파일에 적힌 버전을 켠다.
/// 바로 가기·파일 연결·AI 도구 설정은 버전이 바뀌어도 그대로인 그 실행 파일을 가리킨다. 처음 설치와 제거는 RoboaEditor.Setup이 한다.
/// </summary>
internal static class Installation
{
    // 켜 준 실행 파일의 경로. 사람이 바탕화면에 받아 둔 것일 수 있다.
    private const string LauncherVariable = "ROBOA_EDITOR_LAUNCHER";

    /// <summary>다 풀기 전의 버전 폴더에 붙이는 꼬리.</summary>
    public const string Unfinished = ".tmp";
    private const string Doomed = ".old";

    private static string Here { get; } = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    public static string Root { get; } = Path.GetDirectoryName(Here)!;

    /// <summary>버전이 바뀌어도 그대로인 실행 파일.</summary>
    public static string Launcher { get; } = Path.Combine(Root, AppInfo.Name + ".exe");

    /// <summary>설치된 앱인지. 개발 빌드는 아니다.</summary>
    public static bool IsInstalled { get; } = Version.TryParse(Path.GetFileName(Here), out _) && File.Exists(Launcher);

    /// <summary>다른 프로그램이 이 앱을 켤 때 쓸 실행 파일.</summary>
    public static string EntryPoint => IsInstalled ? Launcher : Environment.ProcessPath!;

    /// <summary>사람이 누른 실행 파일. 바탕화면에 받아 둔 것이면 그 아이콘의 자리를 지키는 데 쓴다.</summary>
    public static string StartedFrom { get; } = Environment.GetEnvironmentVariable(LauncherVariable) is { Length: > 0 } path ? path : EntryPoint;

    public static string FolderOf(Version version) => Path.Combine(Root, version.ToString());

    /// <summary>다음부터 이 버전을 켠다.</summary>
    public static void Use(Version version)
    {
        File.WriteAllText(Path.Combine(Root, "current"), version.ToString());
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{AppInfo.Name}", writable: true);
        key?.SetValue("DisplayVersion", version.ToString());
    }

    /// <summary>지금 쓰는 버전으로 앱을 켠다.</summary>
    public static void Start(IEnumerable<string> paths)
    {
        // 받은 실행 파일은 설치한 뒤에 지웠을 수 있다.
        var exe = File.Exists(StartedFrom) ? StartedFrom : EntryPoint;
        Process.Start(new ProcessStartInfo(exe, paths) { UseShellExecute = false })?.Dispose();
    }

    /// <summary>작업 표시줄에 고정하면 버전 폴더의 실행 파일이 아니라 시작 메뉴의 바로 가기가 고정되도록, 바로 가기와 같은 앱 ID를 쓴다.</summary>
    public static void ClaimTaskbar()
    {
        if (IsInstalled) SetCurrentProcessExplicitAppUserModelID(AppInfo.Name);
    }

    /// <summary>
    /// 이 버전보다 낮은 버전의 폴더와, 실행 파일 하나로 묶었던 1.47까지의 앱이 남긴 것(임시 폴더에 풀린 파일, 비켜 둔 실행 파일)을 지운다.
    /// 다른 프로세스가 쓰고 있으면 두고 다음에 다시 지워 본다.
    /// </summary>
    public static void RemoveOld()
    {
        if (!IsInstalled) return;
        var mine = Version.Parse(Path.GetFileName(Here));
        var unpacked = Path.Combine(Path.GetTempPath(), ".net");
        foreach (var folder in Directory.EnumerateDirectories(Root).Where(folder => IsOlder(Path.GetFileName(folder), mine))
                     .Concat(new[] { StartedFrom, Launcher }.Select(exe => Path.Combine(unpacked, Path.GetFileNameWithoutExtension(exe))).Distinct()
                         .Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories))
                     .Concat(new[] { "Updates", "Replaced" }.Select(name => Path.Combine(AppInfo.DataFolder, name))).ToList())
            Remove(folder);
    }

    /// <summary>버전 폴더(풀다 만 것과 지우다 만 것 포함)의 이름이 그 버전보다 낮은지.</summary>
    public static bool IsOlder(string folder, Version than)
    {
        foreach (var suffix in new[] { Unfinished, Doomed })
            if (folder.EndsWith(suffix, StringComparison.Ordinal)) folder = folder[..^suffix.Length];
        return Version.TryParse(folder, out var version) && version < than;
    }


    private static void Remove(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            // 먼저 이름을 바꿔 본다. 쓰고 있는 파일이 있으면 바뀌지 않으므로, 켜져 있는 앱의 폴더를 반쯤 지우는 일이 없다.
            var doomed = folder.EndsWith(Doomed, StringComparison.Ordinal) ? folder : folder + Doomed;
            if (doomed != folder) Directory.Move(folder, doomed);
            Directory.Delete(doomed, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
}
