using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace RoboaEditor.Setup;

/// <summary>
/// 설치된 앱의 자리. 버전마다 폴더를 따로 두고 current 파일에 지금 쓸 버전을 적는다. AI 도구가 켠 MCP 서버처럼 예전 버전이 돌고 있어도
/// 새 버전을 설치할 수 있다. 이 실행 파일은 그 위에 놓여 바뀌지 않는 경로가 되고, 바로 가기와 파일 연결은 이것을 가리킨다.
/// 앱 쪽에서 같은 자리를 다루는 것은 RoboaEditor.App의 Installation이다.
/// </summary>
internal static class Installation
{
    private static readonly Assembly Self = typeof(Installation).Assembly;

    /// <summary>실행 파일과 폴더, 레지스트리 항목의 이름.</summary>
    public static string Name { get; } = Self.GetName().Name;

    /// <summary>사람에게 보이는 이름.</summary>
    public static string DisplayName { get; } = Self.GetCustomAttribute<AssemblyTitleAttribute>().Title;

    public static string Publisher { get; } = Self.GetCustomAttribute<AssemblyCompanyAttribute>().Company;

    public static string LocalData { get; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string Root { get; } = Path.Combine(LocalData, "Programs", Name);
    public static string Launcher { get; } = Path.Combine(Root, Name + ".exe");
    public static string Current { get; } = Path.Combine(Root, "current");

    /// <summary>설정과 도장이 있는 폴더.</summary>
    public static string UserData { get; } = Path.Combine(LocalData, Name);

    public static string Metadata(string key) =>
        Self.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;

    public static string AppOf(Version version) => Path.Combine(Root, version.ToString(), Name + ".exe");

    /// <summary>지금 쓸 버전. 설치되지 않았으면 null.</summary>
    public static Version InstalledVersion()
    {
        try
        {
            return Version.TryParse(File.ReadAllText(Current).Trim(), out var version) && File.Exists(AppOf(version)) ? version : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
