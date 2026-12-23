using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace RoboaEditor.Setup;

/// <summary>앱을 내려받아 설치한다. 받을 것의 주소와 체크섬은 빌드할 때 이 파일에 적어 두므로, 같은 릴리스의 앱만 설치된다.</summary>
internal static class Installer
{
    public static Version Version { get; } = Version.Parse(Installation.Metadata("PackageVersion"));

    public static string UninstallKey => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Installation.Name;
    public static string StartMenuLink => LinkIn(Environment.SpecialFolder.Programs);
    public static string DesktopLink => LinkIn(Environment.SpecialFolder.DesktopDirectory);

    private static string Self => typeof(Installer).Assembly.Location;
    private static string LinkIn(Environment.SpecialFolder folder) => Path.Combine(Environment.GetFolderPath(folder), Installation.DisplayName + ".lnk");

    /// <summary>progress는 하는 일과 그 일의 비율(0~1)을 받는다. 창 없이 설치할 때는 null이다.</summary>
    public static void Install(Action<string, double> progress)
    {
        Directory.CreateDirectory(Installation.Root);
        var folder = Path.GetDirectoryName(Installation.AppOf(Version));
        var package = folder + ".zip";
        var unpacked = folder + ".tmp";
        try
        {
            Download(package, share => progress?.Invoke("내려받는 중", share));
            if (Directory.Exists(unpacked)) Directory.Delete(unpacked, true);
            Unpack(package, unpacked, share => progress?.Invoke("설치하는 중", share));
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.Move(unpacked, folder);
        }
        finally
        {
            File.Delete(package);
        }
        // 받은 파일을 베끼면 '인터넷에서 받음' 표시까지 따라와 열 때마다 보안 경고가 뜨므로 내용만 쓴다.
        if (!Same(Self, Installation.Launcher)) File.WriteAllBytes(Installation.Launcher, File.ReadAllBytes(Self));
        Register(folder);
        // 여기까지 되어야 설치된 것이다.
        File.WriteAllText(Installation.Current, Version.ToString());
    }

    private static void Download(string path, Action<double> progress)
    {
        using (var response = WebRequest.Create(Installation.Metadata("PackageUrl")).GetResponse())
        using (var source = response.GetResponseStream())
        using (var target = File.Create(path))
        {
            var buffer = new byte[1 << 17];
            long done = 0;
            for (int read; (read = source.Read(buffer, 0, buffer.Length)) > 0; progress((double)done / response.ContentLength))
            {
                target.Write(buffer, 0, read);
                done += read;
            }
        }
        using var sha = new SHA256Cng();
        using var file = File.OpenRead(path);
        var hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        if (!hash.Equals(Installation.Metadata("PackageSha256"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("받은 파일이 온전하지 않아요");
    }

    private static void Unpack(string package, string folder, Action<double> progress)
    {
        using var zip = ZipFile.OpenRead(package);
        double total = zip.Entries.Sum(entry => entry.Length), done = 0;
        foreach (var entry in zip.Entries.Where(entry => entry.Name.Length > 0))
        {
            var path = Path.Combine(folder, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            entry.ExtractToFile(path);
            progress((done += entry.Length) / total);
        }
    }

    /// <summary>시작 메뉴와 바탕화면의 바로 가기, Windows 앱 목록의 항목을 만든다. 파일 연결은 앱이 켜질 때 스스로 등록한다.</summary>
    private static void Register(string folder)
    {
        SaveLink(StartMenuLink);
        // 받은 실행 파일이 바탕화면에 있으면 그것이 바로 가기 노릇을 한다.
        if (!Same(Path.GetDirectoryName(Self), Path.GetDirectoryName(DesktopLink))) SaveLink(DesktopLink);

        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", Installation.DisplayName);
        key.SetValue("DisplayVersion", Version.ToString());
        key.SetValue("Publisher", Installation.Publisher);
        key.SetValue("DisplayIcon", Installation.Launcher);
        key.SetValue("InstallLocation", Installation.Root);
        key.SetValue("UninstallString", $"\"{Installation.Launcher}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{Installation.Launcher}\" --uninstall --quiet");
        key.SetValue("EstimatedSize", (int)(new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length) / 1024), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    // 이미 맞는 바로 가기는 다시 쓰지 않아 바탕화면의 아이콘이 자리를 지킨다.
    private static void SaveLink(string path)
    {
        if (!File.Exists(path) || !Same(Shortcut.TargetOf(path), Installation.Launcher)) Shortcut.Save(path);
    }

    private static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
