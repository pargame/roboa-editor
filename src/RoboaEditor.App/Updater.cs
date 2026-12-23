using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace RoboaEditor.App;

/// <summary>
/// GitHub 릴리스로 스스로 업데이트한다. 켤 때(설정에서 껐으면 사용자가 시킬 때만) 최신 릴리스를 확인해서, 새 버전이 있으면
/// 지금 버전 옆에 설치하고(Installation) 앱을 다시 켠다. 설치된 앱만 업데이트하고, 개발 빌드는 건드리지 않는다.
/// </summary>
internal static class Updater
{
    // 새 버전을 확인하는 데 기다리는 시간. 길면 앱을 한창 쓰는 중에 업데이트가 시작된다.
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(3);

    // 최신 릴리스를 알려 주는 GitHub API 주소
    private static string? Feed { get; } = AppInfo.Metadata("UpdateFeed");

    public enum Check
    {
        /// <summary>새 버전이 있다.</summary>
        Available,
        UpToDate,
        /// <summary>인터넷이 끊겼거나 느려서, 또는 릴리스에 받을 파일이 없어서 알아내지 못했다.</summary>
        Unreachable,
        /// <summary>설치된 앱이 아니라서(개발 빌드) 업데이트하지 않는다.</summary>
        Unsupported,
    }

    public sealed record Release(Version Version, string Url, string Sha256);

    /// <summary>업데이트할 수 있는 앱인지. 알파 판은 업데이트할 저장소를 정해 두지 않아서 아니다.</summary>
    public static bool IsSupported => Feed is not null && Installation.IsInstalled;

    /// <summary>최신 릴리스를 확인한다. 새 버전이 있을 때만 Release를 함께 돌려준다.</summary>
    public static async Task<(Check Result, Release? Release)> CheckAsync()
    {
        if (!IsSupported) return (Check.Unsupported, null);
        try
        {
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
    /// 새 버전을 받아 지금 버전 옆에 설치한다. true면 다음부터 새 버전이 켜지므로 앱을 끝내고 다시 켜야 한다.
    /// 받지 못했으면 false이고 앱은 지금 버전으로 계속 쓴다.
    /// </summary>
    public static async Task<bool> InstallAsync(Release release, NativeMethods.ScreenPoint at)
    {
        var window = new UpdateWindow(release.Version, at);
        var folder = Installation.FolderOf(release.Version);
        var package = folder + ".zip";
        var unpacked = folder + Installation.Unfinished;
        IsInstalling = true;
        try
        {
            window.Show();
            using var http = CreateClient();
            await DownloadAsync(http, release, package, window.SetProgress);
            window.SetPreparing();
            await Task.Run(() =>
            {
                foreach (var old in new[] { unpacked, folder }.Where(Directory.Exists)) Directory.Delete(old, true);
                ZipFile.ExtractToDirectory(package, unpacked);
                Directory.Move(unpacked, folder);
                Installation.Use(release.Version);
            });
            return true;
        }
        catch (Exception ex)
        {
            IsInstalling = false;
            LogError(ex);
            window.Close();
            return false;
        }
        finally
        {
            try { File.Delete(package); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
            File.WriteAllText(Path.Combine(AppInfo.DataFolder, "update-error.txt"), $"{DateTime.Now:s} {error}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>최신 릴리스의 앱. 확인하지 못했거나 받을 파일이 없으면 null.</summary>
    private static async Task<Release?> FindLatestAsync(HttpClient http)
    {
        using var timeout = new CancellationTokenSource(CheckTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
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
            .FirstOrDefault(a => a.GetProperty("name").GetString()?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true);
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
}
