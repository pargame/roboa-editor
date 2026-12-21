using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// rhwp 명령줄 도구를 내려받아 두고 실행한다. 받을 판(버전·주소·SHA-256)은 여기 고정해 두고, 받은 파일이 그 SHA-256과 맞을 때만 푼다.
/// 다른 버전을 쓰려면 이 세 값을 함께 바꾼다.
/// </summary>
internal static class RhwpTool
{
    private const string Version = "0.9.2";
    private const string Url = $"https://github.com/edwardkim/rhwp/releases/download/v{Version}/rhwp-v{Version}-windows-x86_64.zip";
    private const string Sha256 = "d0b2a4676e4380d54926373019d74f29e809a72646f6aca2d29829765569779f";
    private const string ReadyMark = ".ready";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    // 앱의 데이터 폴더(%LOCALAPPDATA%\<앱 이름>) 아래 Tools에 버전별로 둔다.
    private static string ToolsFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Assembly.GetEntryAssembly()?.GetName().Name ?? "RoboaEditor", "Tools");

    private static string Folder => Path.Combine(ToolsFolder, $"rhwp-{Version}");

    private static string Exe => Path.Combine(Folder, "rhwp", "rhwp.exe");

    private static bool Ready => File.Exists(Path.Combine(Folder, ReadyMark)) && File.Exists(Exe);

    private static readonly object PrepareGate = new();
    private static Task? _preparing;

    /// <summary>받아 둔 도구의 실행 파일 경로. 아직 받지 않았으면 null.</summary>
    public static string? ReadyExe => Ready ? Exe : null;

    /// <summary>도구가 없으면 백그라운드에서 받아 둔다. 실패해도 알리지 않고, 앱을 켜 둔 동안에는 다시 받으려 하지 않는다. 받기가 끝나면 끝나는 작업을 돌려준다.</summary>
    public static Task Prepare()
    {
        if (Ready) return Task.CompletedTask;
        lock (PrepareGate)
        {
            return _preparing ??= Task.Run(async () =>
            {
                try { await EnsureAsync(null, CancellationToken.None); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException) { }
            });
        }
    }

    /// <summary>도구가 없으면 받아서 풀고, 실행 파일 경로를 돌려준다.</summary>
    public static async Task<string> EnsureAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (Ready) return Exe;
        await Gate.WaitAsync(cancellationToken);
        var download = Folder + ".zip.download";
        var extracting = Folder + ".extracting";
        try
        {
            if (Ready) return Exe;
            Directory.CreateDirectory(ToolsFolder);
            await DownloadAsync(download, progress, cancellationToken);
            if (Directory.Exists(extracting)) Directory.Delete(extracting, true);
            await Task.Run(() => ZipFile.ExtractToDirectory(download, extracting), cancellationToken);
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            Directory.Move(extracting, Folder);
            File.WriteAllText(Path.Combine(Folder, ReadyMark), Version);
            RemoveOtherVersions();
            return Exe;
        }
        catch (HttpRequestException ex)
        {
            throw new IOException("변환 도구를 받지 못했어요. 인터넷 연결을 확인해 주세요", ex);
        }
        finally
        {
            File.Delete(download);
            if (Directory.Exists(extracting)) Directory.Delete(extracting, true);
            Gate.Release();
        }
    }

    private static async Task DownloadAsync(string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RoboaEditor");
        using var response = await http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var file = File.Create(path))
        {
            var buffer = new byte[81920];
            long received = 0;
            var percent = -1;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                hash.AppendData(buffer, 0, read);
                received += read;
                // 화면에는 1% 단위로만 알린다.
                if (total is not > 0 || (int)(95 * received / total.Value) is var now && now == percent) continue;
                percent = now;
                progress?.Report(now / 100.0);
            }
        }
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("받은 변환 도구가 올바르지 않아서 쓰지 않았어요");
    }

    private static void RemoveOtherVersions()
    {
        foreach (var old in Directory.GetDirectories(ToolsFolder, "rhwp-*"))
        {
            if (string.Equals(Path.GetFullPath(old), Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(old, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>도구를 창 없이 실행하고 종료 코드와, 실패했을 때 보여 줄 이유를 돌려준다.</summary>
    public static async Task<(int ExitCode, string Error)> RunAsync(string exe, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("변환 도구를 실행하지 못했어요");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException("바꾸는 데 너무 오래 걸려서 멈췄어요");
        }
        return (process.ExitCode, Reason(await output, await error));
    }

    // 실패 이유는 JSON 봉투의 error.message, 없으면 표준 오류의 첫 줄에서 찾는다.
    private static string Reason(string output, string error)
    {
        try
        {
            using var json = JsonDocument.Parse(output);
            if (json.RootElement.TryGetProperty("error", out var e))
                return e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : e.ToString();
        }
        catch (JsonException)
        {
        }
        var line = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return string.IsNullOrEmpty(line) ? "한글 문서를 바꾸지 못했어요" : line;
    }
}
