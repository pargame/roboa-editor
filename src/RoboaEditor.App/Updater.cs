using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RoboaEditor.App;

/// <summary>
/// GitHub 릴리스로 스스로 업데이트한다. 켤 때(설정에서 껐으면 사용자가 시킬 때만) 최신 릴리스를 확인해서 새 버전이 있으면 받아 두고,
/// 숨은 PowerShell을 띄워 이 프로세스가 끝난 뒤 실행 파일을 그 자리에 바꿔 놓은 다음 새 버전을 다시 연다.
/// 업데이트하는 것은 실행 파일 하나로 묶인 앱(릴리스의 exe)뿐이고, 개발 빌드는 건드리지 않는다.
/// </summary>
internal static class Updater
{
    // 새 버전을 확인하는 데 기다리는 시간. 길면 앱을 한창 쓰는 중에 업데이트가 시작된다.
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(3);

    private static string AppName => AppInfo.Name;
    private static string? Repository { get; } = AppInfo.Metadata("UpdateRepository");

    private static string Root { get; } = Path.Combine(AppInfo.DataFolder, "Updates");

    // 다른 프로세스가 쓰고 있어 바로 지울 수 없는 예전 실행 파일을 비켜 두는 곳. 사용자가 보는 폴더에 남지 않게 한다.
    private static string Replaced { get; } = Path.Combine(AppInfo.DataFolder, "Replaced");

    public enum Check
    {
        /// <summary>새 버전이 있다.</summary>
        Available,
        UpToDate,
        /// <summary>인터넷이 끊겼거나 느려서, 또는 릴리스에 받을 파일이 없어서 알아내지 못했다.</summary>
        Unreachable,
        /// <summary>실행 파일 하나로 묶인 앱이 아니라서(개발 빌드) 업데이트하지 않는다.</summary>
        Unsupported,
        /// <summary>같은 앱이 또 켜져 있다. 그 창을 닫아야 바꿀 수 있다.</summary>
        OtherWindowOpen,
    }

    public sealed record Release(Version Version, string Url, string Sha256);

    /// <summary>실행 파일 하나로 묶인 앱인지. 처음 실행할 때 임시 폴더에 풀려서, 그 폴더가 실행 파일이 있는 폴더와 다르다.</summary>
    public static bool IsBundled => Environment.ProcessPath is { } exe && !SamePath(Path.GetDirectoryName(exe)!, AppContext.BaseDirectory);

    /// <summary>업데이트할 수 있는 앱인지. 알파 판은 업데이트할 저장소를 정해 두지 않아서 아니다.</summary>
    public static bool IsSupported => Repository is not null && IsBundled;

    /// <summary>
    /// 같은 실행 파일로 켜져 사람의 화면에 창을 띄운 다른 앱이 있는지. 창이 없는 프로세스(AI 도구가 켠 MCP 서버, 파일만 넘기고 끝나는 프로세스)와
    /// 분리된 데스크톱의 백그라운드 앱은 사람이 쓰는 창이 아니므로 세지 않는다. 이들이 실행 파일을 쥐고 있어도 바꿔 끼우는 데는 지장이 없다.
    /// </summary>
    private static bool OtherWindowOpen()
    {
        var found = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath!)))
        {
            using (process)
            {
                try
                {
                    found |= process.Id != Environment.ProcessId && process.MainWindowHandle != IntPtr.Zero;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // 그 사이에 끝났거나 들여다볼 수 없는 프로세스다.
                }
            }
        }
        return found;
    }

    /// <summary>최신 릴리스를 확인한다. 새 버전이 있을 때만 Release를 함께 돌려준다.</summary>
    public static async Task<(Check Result, Release? Release)> CheckAsync()
    {
        if (!IsSupported) return (Check.Unsupported, null);
        if (OtherWindowOpen()) return (Check.OtherWindowOpen, null);
        try
        {
            Cleanup();
            using var http = CreateClient();
            var latest = await FindLatestAsync(http);
            if (latest is null) return (Check.Unreachable, null);
            return latest.Version <= AppInfo.Version ? (Check.UpToDate, null) : (Check.Available, latest);
        }
        catch (Exception ex)
        {
            LogError(ex);
            return (Check.Unreachable, null);
        }
    }

    /// <summary>새 버전을 받는 중이거나 받아서 곧 끝날 앱인지. 켤 때의 확인과 메뉴의 확인이 겹쳐 두 번 받지 않게 한다.</summary>
    public static bool IsInstalling { get; private set; }

    /// <summary>
    /// 새 버전을 받아서 바꿔 끼울 준비를 한다. true면 앱을 바로 끝내야 하고, 끝난 뒤 새 버전이 openPaths를 탭으로 열며 다시 켜진다.
    /// 받는 동안에도 다른 프로세스가 파일을 넘길 수 있어 openPaths는 다 받은 뒤에 묻는다.
    /// 받지 못했으면 false이고 앱은 지금 버전으로 계속 쓴다.
    /// </summary>
    public static async Task<bool> InstallAsync(Release release, Func<IReadOnlyList<string>> openPaths, NativeMethods.ScreenPoint at)
    {
        UpdateWindow? window = null;
        IsInstalling = true;
        try
        {
            window = new UpdateWindow(release.Version, at);
            window.Show();
            var folder = Path.Combine(Root, release.Version.ToString());
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            var download = Path.Combine(folder, "download.exe");
            using var http = CreateClient();
            await DownloadAsync(http, release, download, window.SetProgress);

            window.SetPreparing();
            StartHelper(download, folder, openPaths(), at);
            return true;
        }
        catch (Exception ex)
        {
            IsInstalling = false;
            LogError(ex);
            window?.Close();
            return false;
        }
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Viewer-Updater");
        return http;
    }

    /// <summary>업데이트가 안 되어도 앱은 지금 버전으로 쓴다. 마지막 실패 이유만 남겨 둔다.</summary>
    private static void LogError(Exception error)
    {
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "last-error.txt"), $"{DateTime.Now:s} {error}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>최신 릴리스의 실행 파일. 확인하지 못했거나 받을 파일이 없으면 null.</summary>
    private static async Task<Release?> FindLatestAsync(HttpClient http)
    {
        using var timeout = new CancellationTokenSource(CheckTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        string json;
        try
        {
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            json = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // 오프라인이거나 느리면 조용히 넘어간다.
            return null;
        }

        using var document = JsonDocument.Parse(json);
        var tag = document.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var parsed)) return null;
        var asset = document.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(a => a.GetProperty("name").GetString()?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true);
        if (asset.ValueKind != JsonValueKind.Object) return null;
        // 받은 파일은 GitHub가 알려 준 SHA-256과 맞을 때만 쓴다. 체크섬이 없는 릴리스는 받지 않는다.
        if (!asset.TryGetProperty("digest", out var digest) || digest.GetString() is not { } value
            || !value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
        return new Release(AppInfo.Normalize(parsed), asset.GetProperty("browser_download_url").GetString()!,
            value["sha256:".Length..]);
    }

    private static async Task DownloadAsync(HttpClient http, Release release, string path, Action<double?> progress)
    {
        using var response = await http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync();
        await using (var target = File.Create(path))
        {
            var buffer = new byte[1 << 17];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read));
                done += read;
                progress(total > 0 ? (double)done / total.Value : null);
            }
        }
        await using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream));
        if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("받은 파일의 체크섬이 릴리스와 달라요");
    }

    private static void StartHelper(string payload, string folder, IReadOnlyList<string> openPaths, NativeMethods.ScreenPoint at)
    {
        var script = Path.Combine(folder, "apply.ps1");
        // BOM을 붙여야 Windows PowerShell 5.1이 한글 안내문을 UTF-8로 읽는다.
        File.WriteAllText(script, HelperScript, new UTF8Encoding(true));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var argument in new[]
                 {
                     "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-STA", "-File", script,
                     "-ProcessId", Environment.ProcessId.ToString(),
                     "-Payload", payload,
                     "-Exe", Environment.ProcessPath!,
                     "-Folder", folder,
                     "-Aside", Replaced,
                     // 경로에 쓸 수 없는 글자로 이어서 하나의 인자로 넘긴다.
                     "-OpenPath", string.Join('|', openPaths),
                     "-OpenAt", at.ToString(),
                 })
            start.ArgumentList.Add(argument);
        Process.Start(start);
    }

    /// <summary>
    /// 예전 버전이 풀어 둔 폴더를 지운다. 실행 파일 하나로 묶인 앱은 버전마다 %TEMP%\.net\&lt;실행 파일 이름&gt;\&lt;해시&gt;에 300MB 가까이
    /// 풀리고 저절로 지워지지 않는다. 지금 이 앱이 쓰는 폴더는 두고, 다른 프로세스가 쓰고 있어 옮길 수 없는 폴더도 건드리지 않는다.
    /// </summary>
    public static void RemoveOldExtractions()
    {
        if (!IsBundled) return;
        var current = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd('\\'));
        // 풀리는 자리를 따로 정했으면(DOTNET_BUNDLE_EXTRACT_BASE_DIR) 다른 것이 섞여 있을 수 있으므로 기본 자리일 때만 정리한다.
        if (current.Parent is not { } parent || !string.Equals(parent.Parent?.Name, ".net", StringComparison.OrdinalIgnoreCase)) return;
        foreach (var old in parent.EnumerateDirectories())
        {
            if (SamePath(old.FullName, current.FullName)) continue;
            try
            {
                // 먼저 이름을 바꿔 본다. 쓰고 있는 파일이 있으면 바뀌지 않으므로, 켜져 있는 다른 버전의 폴더를 반쯤 지우는 일이 없다.
                var doomed = old.Name.EndsWith(".old", StringComparison.Ordinal) ? old.FullName : old.FullName + ".old";
                if (doomed != old.FullName) Directory.Move(old.FullName, doomed);
                Directory.Delete(doomed, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// 바꿔 끼울 때 비켜 둔 예전 실행 파일을 지운다. 아직 쓰고 있는 프로세스가 있으면 남겨 두고 다음에 다시 지워 본다.
    /// 예전 버전은 실행 파일 옆에 비켜 두었으므로 거기도 본다.
    /// </summary>
    public static void RemoveReplacedExecutables()
    {
        if (!IsBundled) return;
        var exe = Environment.ProcessPath!;
        var aside = Directory.Exists(Replaced) ? Directory.EnumerateFiles(Replaced) : [];
        foreach (var old in aside.Concat(Directory.EnumerateFiles(Path.GetDirectoryName(exe)!, Path.GetFileName(exe) + ".*.old")))
        {
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>이미 적용했거나 받다 만 업데이트 폴더를 지운다.</summary>
    private static void Cleanup()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            try { Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // 앱이 끝나기를 기다렸다가 바꿔 끼우고 새 버전을 다시 연다. 새 버전은 처음 켤 때 압축을 푸느라 창이 늦게 뜨므로,
    // 설치하는 동안 띄운 작은 안내 창을 새 버전의 창이 뜰 때까지 그대로 둔다.
    private const string HelperScript = """
        param([int]$ProcessId, [string]$Payload, [string]$Exe, [string]$Folder, [string]$Aside, [string]$OpenPath, [string]$OpenAt)
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Windows.Forms, System.Drawing
        $form = New-Object Windows.Forms.Form
        $form.Text = '로보아 에디터 업데이트'
        $form.FormBorderStyle = 'FixedDialog'; $form.ControlBox = $false; $form.StartPosition = 'CenterScreen'
        $form.ClientSize = New-Object Drawing.Size(380, 112); $form.BackColor = [Drawing.Color]::FromArgb(28, 28, 31)
        # 앱을 연 모니터의 가운데에 띄운다.
        $at = $OpenAt.Split(',')
        if ($at.Count -eq 2) {
            $area = [Windows.Forms.Screen]::FromPoint((New-Object Drawing.Point([int]$at[0], [int]$at[1]))).WorkingArea
            $form.StartPosition = 'Manual'
            $form.Location = New-Object Drawing.Point(($area.X + ($area.Width - $form.Width) / 2), ($area.Y + ($area.Height - $form.Height) / 2))
        }
        $form.TopMost = $true
        $label = New-Object Windows.Forms.Label
        $label.Text = "업데이트를 설치하는 중이에요.`n잠시 뒤 로보아 에디터가 다시 열려요."
        $label.ForeColor = [Drawing.Color]::White; $label.Font = New-Object Drawing.Font('Malgun Gothic', 10)
        $label.Dock = 'Fill'; $label.TextAlign = 'MiddleCenter'
        $bar = New-Object Windows.Forms.ProgressBar
        $bar.Style = 'Marquee'; $bar.MarqueeAnimationSpeed = 25; $bar.Dock = 'Bottom'; $bar.Height = 6
        $form.Controls.Add($label); $form.Controls.Add($bar)
        $form.Show(); [Windows.Forms.Application]::DoEvents()
        # 실행 파일을 지우고 새로 만들면 탐색기가 처음 보는 파일로 여겨 바탕화면 아이콘을 정렬된 빈자리로 옮긴다.
        # 그래서 먼저 제자리에서 내용만 덮어쓴다. 쓰고 있는 프로세스가 있어 열 수 없거나 쓰다 실패하면 false이고, 그때는 통째로 바꿔 끼운다.
        function Write-InPlace([string]$From, [string]$To) {
            if (-not (Test-Path -LiteralPath $To)) { return $false }
            try { $target = [IO.File]::Open($To, 'Open', 'Write', 'None') } catch { return $false }
            try {
                $source = [IO.File]::OpenRead($From)
                try { $target.SetLength(0); $source.CopyTo($target); $target.Flush($true) } finally { $source.Dispose() }
            }
            catch { return $false }
            finally { $target.Dispose() }
            # 처음 받은 파일에 붙은 '인터넷에서 받음' 표시가 남으면 열 때마다 보안 경고가 뜬다. 바꿔 끼운 파일에는 원래 없다.
            Remove-Item -LiteralPath $To -Stream Zone.Identifier -ErrorAction SilentlyContinue
            return $true
        }
        try {
            try { Wait-Process -Id $ProcessId -Timeout 120 } catch { }
            for ($i = 0; $i -lt 20; $i++) {
                if (Write-InPlace $Payload $Exe) { break }
                try { Move-Item -LiteralPath $Payload -Destination $Exe -Force; break } catch { }
                # 다른 프로세스(AI 도구가 켠 MCP 서버 등)가 쓰고 있는 실행 파일은 덮어쓸 수 없지만 이름은 바꿀 수 있다. 비켜 둔 파일은 새 버전이 지운다.
                # 앱과 드라이브가 다르면 옮길 수 없으므로 그때만 제자리에서 이름을 바꾼다.
                $name = [IO.Path]::GetFileName($Exe) + '.' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.old'
                try { $null = New-Item -ItemType Directory -Force -Path $Aside; [IO.Directory]::Move($Exe, (Join-Path $Aside $name)) }
                catch { try { Rename-Item -LiteralPath $Exe -NewName $name } catch { Start-Sleep -Milliseconds 500 } }
            }
        }
        catch { }
        finally {
            try {
                Set-Location $env:TEMP
                Remove-Item -LiteralPath $Folder -Recurse -Force -ErrorAction SilentlyContinue
                $label.Text = "새 버전을 여는 중이에요.`n처음 켤 때는 조금 걸릴 수 있어요."
                [Windows.Forms.Application]::DoEvents()
                $files = @($OpenPath.Split('|') | Where-Object { $_ } | ForEach-Object { '"' + $_ + '"' })
                # 새 버전도 같은 모니터에 열리게 넘겨준다.
                $env:ROBOA_EDITOR_OPEN_AT = $OpenAt
                $app = if ($files.Count) { Start-Process -FilePath $Exe -ArgumentList $files -PassThru } else { Start-Process -FilePath $Exe -PassThru }
                for ($i = 0; $i -lt 450 -and -not $app.HasExited; $i++) {
                    $app.Refresh()
                    if ($app.MainWindowHandle -ne [IntPtr]::Zero) { break }
                    Start-Sleep -Milliseconds 200; [Windows.Forms.Application]::DoEvents()
                }
            }
            finally { $form.Close() }
        }
        """;
}
