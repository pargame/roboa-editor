using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RoboaEditor.App;

/// <summary>
/// 현재 사용자(HKCU)에 앱을 Windows "기본 앱" 후보로 등록하거나 지운다. 관리자 권한은 필요 없다.
/// 등록하면 그 PC에 기본 앱이 없던 파일 종류는 바로 이 앱으로 열리고, 탐색기의 "연결 프로그램"에 이 앱이 나온다.
/// 이미 다른 앱이 기본으로 잡힌 종류는 Windows가 프로그램이 바꾸지 못하게 막아 두었으므로 사용자가 설정 앱에서 고른다.
/// </summary>
internal static class FileAssociations
{
    public static readonly string DisplayName =
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyTitleAttribute>()?.Title ?? AppKey;

    private static string AppKey => Path.GetFileNameWithoutExtension(ExePath);
    private static string ExePath => Environment.ProcessPath!;
    private static string ExeName => Path.GetFileName(ExePath);
    private static string CapabilitiesPath => $@"Software\{AppKey}\Capabilities";
    // 사용자가 기본 앱으로 고른 설정은 ProgID 이름에 묶여 있어서, 실행 파일 이름이 바뀌어도 고른 설정이 남도록
    // 처음 이름(MediaPlayer.exe 시절)의 ProgID를 그대로 쓴다.
    private const string ProgIdPrefix = "MediaPlayer";
    private static string VideoProgId => $"{ProgIdPrefix}.Media";
    private static string ImageProgId => $"{ProgIdPrefix}.Image";
    private static string DocumentProgId => $"{ProgIdPrefix}.Document";
    private static string TableProgId => $"{ProgIdPrefix}.Table";
    private static string ModelProgId => $"{ProgIdPrefix}.Model";
    private static string[] ProgIds => [VideoProgId, ImageProgId, DocumentProgId, TableProgId, ModelProgId];
    // 등록할 때의 앱 버전. 새 버전이 여는 파일 종류가 늘었을 때 다시 등록하려고 적어 둔다.
    private const string VersionValue = "RegisteredVersion";

    /// <summary>
    /// 받은 실행 파일을 켜기만 해도 등록되도록, 필요할 때만 묻지 않고 등록한다. 등록했으면 true다.
    /// 다른 자리에 있는 같은 앱(다른 폴더에 받아 둔 실행 파일)이 이미 맡고 있으면 건드리지 않는다.
    /// </summary>
    public static bool EnsureRegistered(PluginHost plugins)
    {
        var owner = RegisteredExe();
        string? stamp;
        using (var key = Registry.CurrentUser.OpenSubKey($@"Software\{AppKey}")) stamp = key?.GetValue(VersionValue) as string;
        if (!NeedsRegistration(owner, owner is not null && File.Exists(owner), ExePath, stamp, AppInfo.Version.ToString())) return false;
        Register(plugins);
        return true;
    }

    /// <summary>
    /// 등록이 없거나, 등록된 실행 파일이 사라졌거나(받은 파일을 옮기거나 지운 경우), 이 실행 파일이 맡고 있는데 버전이 바뀌었으면 등록한다.
    /// </summary>
    public static bool NeedsRegistration(string? owner, bool ownerExists, string self, string? stamp, string version)
    {
        if (owner is null || !ownerExists) return true;
        if (!string.Equals(Path.GetFullPath(owner), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase)) return false;
        return stamp != version;
    }

    /// <summary>지금 파일 열기를 맡고 있는 실행 파일. 등록이 없으면 null이다.</summary>
    private static string? RegisteredExe()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{VideoProgId}\shell\open\command");
        return ExeOf(key?.GetValue("") as string);
    }

    /// <summary>"C:\앱.exe" "%1" 같은 열기 명령에서 실행 파일 경로만 꺼낸다.</summary>
    public static string? ExeOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command.Trim();
        if (command[0] != '"') return command.Split(' ')[0];
        var end = command.IndexOf('"', 1);
        return end > 1 ? command[1..end] : null;
    }

    /// <summary>
    /// Windows 설정의 "기본 앱"에서 이 앱의 화면을 연다. 거기서 사용자가 이 앱으로 열 파일 종류를 고른다.
    /// 등록돼 있지 않으면 설정에 앱이 나오지 않으므로 먼저 등록한다.
    /// </summary>
    public static bool OpenDefaultAppsSettings(PluginHost plugins)
    {
        try
        {
            if (RegisteredExe() is not { } owner || !File.Exists(owner)) Register(plugins);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                $"ms-settings:defaultapps?registeredAppUser={Uri.EscapeDataString(DisplayName)}") { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                                       or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    public static void Register(PluginHost plugins)
    {
        var map = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ext in WebEditor.All.SelectMany(e => e.Views)) map[ext] = ModelProgId;
        foreach (var ext in plugins.TableFormats.SelectMany(p => p.Extensions)) map[ext] = TableProgId;
        foreach (var ext in plugins.DocumentRenderers.SelectMany(p => p.Extensions)) map[ext] = DocumentProgId;
        foreach (var ext in plugins.ImageDecoders.SelectMany(p => p.Extensions)) map[ext] = ImageProgId;
        // 앱이 파일을 열 때 동영상 엔진 → 사진 디코더 → 문서 엔진 순서로 찾으므로, 등록도 그 순서가 이기게 덮어쓴다.
        foreach (var ext in plugins.VideoBackends.SelectMany(p => p.Extensions)) map[ext] = VideoProgId;

        Unregister();
        var open = $"\"{ExePath}\" \"%1\"";
        var icon = $"\"{ExePath}\",0";

        CreateProgId(VideoProgId, "동영상·음악 파일", open, icon);
        CreateProgId(ImageProgId, "사진 파일", open, icon);
        CreateProgId(DocumentProgId, "문서 파일", open, icon);
        CreateProgId(TableProgId, "표 파일", open, icon);
        CreateProgId(ModelProgId, "3D 모델 파일", open, icon);

        using (var app = Registry.CurrentUser.CreateSubKey($@"Software\Classes\Applications\{ExeName}"))
        {
            app.SetValue("FriendlyAppName", DisplayName);
            using (var command = app.CreateSubKey(@"shell\open\command")) command.SetValue("", open);
            using var types = app.CreateSubKey("SupportedTypes");
            foreach (var ext in map.Keys) types.SetValue(ext, "");
        }

        foreach (var (ext, progId) in map)
        {
            using var openWith = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids");
            openWith.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        using (var caps = Registry.CurrentUser.CreateSubKey(CapabilitiesPath))
        {
            caps.SetValue("ApplicationName", DisplayName);
            caps.SetValue("ApplicationDescription", "동영상, 사진, 문서, 표, 3D 모델을 한 창에서 보고 한글·Word·텍스트 문서와 CSV·엑셀 표를 고치는 편집기");
            caps.SetValue("ApplicationIcon", icon);
            using var assoc = caps.CreateSubKey("FileAssociations");
            foreach (var (ext, progId) in map) assoc.SetValue(ext, progId);
        }

        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue(DisplayName, CapabilitiesPath);
        using (var app = Registry.CurrentUser.CreateSubKey($@"Software\{AppKey}"))
            app.SetValue(VersionValue, AppInfo.Version.ToString());

        NotifyShell();
    }

    public static void Unregister()
    {
        string[] extensions;
        using (var assoc = Registry.CurrentUser.OpenSubKey($@"{CapabilitiesPath}\FileAssociations"))
            extensions = assoc?.GetValueNames() ?? [];

        foreach (var ext in extensions)
        {
            using var openWith = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", writable: true);
            foreach (var progId in ProgIds) openWith?.DeleteValue(progId, throwOnMissingValue: false);
        }

        foreach (var progId in ProgIds) Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{progId}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\Applications\{ExeName}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\{AppKey}", throwOnMissingSubKey: false);
        // 이름이 바뀌었어도 이전 등록이 남지 않도록 이름이 아니라 가리키는 경로로 찾아 지운다.
        using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
        {
            foreach (var name in registered?.GetValueNames() ?? [])
                if (string.Equals(registered!.GetValue(name) as string, CapabilitiesPath, StringComparison.OrdinalIgnoreCase))
                    registered.DeleteValue(name);
        }

        NotifyShell();
    }

    private static void CreateProgId(string progId, string typeName, string open, string icon)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}");
        key.SetValue("", typeName);
        using (var defaultIcon = key.CreateSubKey("DefaultIcon")) defaultIcon.SetValue("", icon);
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", open);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    private static void NotifyShell() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
}
