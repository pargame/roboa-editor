using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace RoboaEditor.App;

/// <summary>
/// 웹으로 만든 문서 편집기 하나. 앱 폴더의 editors\&lt;이름&gt;\editor.json이 편집기 이름, 첫 화면 파일, 여는 확장자와
/// 그 확장자를 저장할 때 쓸 형식, 편집기가 인터넷에서 받아도 되는 곳(allowedHosts, 글꼴 등)을 적는다.
/// 고치지 않고 보기만 하는 화면(3D 모델)은 formats 대신 views에 여는 확장자를 적는다.
/// 앱은 확장자를 직접 알지 않고 이 목록에서 찾는다.
/// </summary>
internal sealed record WebEditor(string Name, string Folder, string Entry, IReadOnlyDictionary<string, string> Formats,
    IReadOnlyList<string> Views, IReadOnlySet<string> AllowedHosts)
{
    /// <summary>편집기 폴더를 내어 주는 가상 주소. 편집기 파일이 / 아래 경로를 쓰므로 폴더마다 주소를 따로 둔다.</summary>
    public string HostName => $"{Path.GetFileName(Folder).ToLowerInvariant()}.editor.roboa";

    public string FormatOf(string path) => Formats[Path.GetExtension(path).ToLowerInvariant()];

    private static readonly Lazy<IReadOnlyList<WebEditor>> Found = new(Load);

    public static IReadOnlyList<WebEditor> All => Found.Value;

    /// <summary>이 파일을 여는 편집기. 없거나 이 PC에 WebView2 엔진이 없으면 null.</summary>
    public static WebEditor? Find(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var editor = All.FirstOrDefault(e => e.Formats.ContainsKey(extension));
        return editor is not null && WebEditorView.IsAvailable ? editor : null;
    }

    /// <summary>이 확장자를 보여 주는 화면. 이 PC에 WebView2 엔진이 없어도 돌려주므로 띄울 때 따로 본다.</summary>
    public static WebEditor? FindViewer(string extension) =>
        All.FirstOrDefault(e => e.Views.Contains(extension, StringComparer.OrdinalIgnoreCase));

    private static IReadOnlyList<WebEditor> Load() => Load(Path.Combine(AppContext.BaseDirectory, "editors"));

    internal static IReadOnlyList<WebEditor> Load(string root)
    {
        if (!Directory.Exists(root)) return [];
        var editors = new List<WebEditor>();
        foreach (var manifest in Directory.EnumerateFiles(root, "editor.json", SearchOption.AllDirectories))
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(manifest));
                var folder = Path.GetDirectoryName(manifest)!;
                var entry = json.RootElement.GetProperty("entry").GetString()!;
                if (!File.Exists(Path.Combine(folder, entry))) continue;
                var formats = json.RootElement.TryGetProperty("formats", out var saved)
                    ? saved.EnumerateObject().ToDictionary(p => p.Name.ToLowerInvariant(), p => p.Value.GetString()!)
                    : [];
                editors.Add(new WebEditor(json.RootElement.GetProperty("name").GetString()!, folder, entry, formats,
                    List(json.RootElement, "views"), List(json.RootElement, "allowedHosts").ToHashSet(StringComparer.OrdinalIgnoreCase)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // 잘못된 편집기 하나 때문에 앱이 멈추지 않게 건너뛴다.
            }
        }
        return editors;

        static List<string> List(JsonElement manifest, string name) =>
            manifest.TryGetProperty(name, out var items) ? [.. items.EnumerateArray().Select(i => i.GetString()!)] : [];
    }
}

/// <summary>
/// 탭 하나에 놓는 웹 편집기 화면. WebView2로 편집기의 연결 페이지(roboa-host.html)를 띄우고, 그 페이지와 메시지로
/// 파일을 넣고(load) 꺼내고(export) 저장했음을 알린다(saved). 편집기가 알리는 것: 고친 내용이 있는지(dirty)와
/// 앱이 맡는 단축키(key).
/// </summary>
internal sealed class WebEditorView : IDisposable
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    // 보기 화면이 파일 내용을 받아 가는 가상 주소. 큰 파일을 메시지에 글자로 싣지 않으려고 따로 둔다.
    private const string FileHost = "file.editor.roboa";
    private static Task<CoreWebView2Environment>? _environment;

    private readonly WebView2 _view = new() { AllowExternalDrop = false };
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = [];
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _starting;
    private int _nextId;
    private byte[]? _served;

    public WebEditorView(WebEditor editor) => Editor = editor;

    public WebEditor Editor { get; }

    public FrameworkElement Element => _view;

    /// <summary>고친 내용이 있는지가 바뀌었다.</summary>
    public event Action<bool>? DirtyChanged;

    /// <summary>편집기 안에서 누른, 앱이 맡는 단축키.</summary>
    public event Action<Key, ModifierKeys>? KeyPressed;

    /// <summary>이 PC에 WebView2 엔진이 있는지. Windows 11과 업데이트된 Windows 10에는 들어 있다.</summary>
    public static bool IsAvailable { get; } = CheckAvailable();

    private static bool CheckAvailable()
    {
        try
        {
            return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or IOException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    /// <summary>엔진을 미리 띄워 둔다. 처음 한글 문서를 열 때 기다리는 시간이 준다.</summary>
    public static void Prewarm()
    {
        if (WebEditor.All.Count > 0 && IsAvailable) _ = Environment();
    }

    private static Task<CoreWebView2Environment> Environment() =>
        _environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(AppInfo.DataFolder,
            // 같은 폴더를 쓰는 앱끼리는 엔진 프로세스를 함께 쓰므로, 다른 데스크톱에서 도는 백그라운드 앱은 폴더를 따로 쓴다.
            Automation.AutomationTools.LaunchedForAutomation ? "WebView2.Background" : "WebView2"));

    /// <summary>편집기를 띄우고 준비될 때까지 기다린다. 여러 번 불러도 한 번만 띄운다.</summary>
    public Task StartAsync() => _starting ??= StartCoreAsync();

    private async Task StartCoreAsync()
    {
        await _view.EnsureCoreWebView2Async(await Environment());
        var core = _view.CoreWebView2;
        var settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        // 브라우저 단축키(Ctrl+P 인쇄 창, F5 새로 고침, Ctrl+F 찾기 등)를 끄고 편집기와 앱의 단축키만 쓴다.
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        ApplyTheme();
        Themes.Changed += ApplyTheme;
        core.SetVirtualHostNameToFolderMapping(Editor.HostName, Editor.Folder, CoreWebView2HostResourceAccessKind.Allow);
        core.WebMessageReceived += OnMessage;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenOutside(e.Uri);
        };
        core.DownloadStarting += (_, e) => e.Cancel = true;
        // 이 PC에 깔린 글꼴(맑은 고딕 등)은 편집기 페이지에만 읽게 한다. 문서를 원래 글꼴로 그리는 데 쓴다. 다른 권한은 주지 않는다.
        core.PermissionRequested += (_, e) =>
        {
            var own = Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Host.Equals(Editor.HostName, StringComparison.OrdinalIgnoreCase);
            e.State = own && e.PermissionKind == CoreWebView2PermissionKind.LocalFonts
                ? CoreWebView2PermissionState.Allow
                : CoreWebView2PermissionState.Deny;
        };
        // 편집기는 앱에 들어 있는 파일로 돈다. 사용 통계처럼 밖으로 나가는 요청은 막고, editor.json이 허락한 곳(글꼴 등)만 받는다.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
            if (uri.Host.Equals(Editor.HostName, StringComparison.OrdinalIgnoreCase) || Editor.AllowedHosts.Contains(uri.Host)) return;
            if (uri.Host == FileHost && _served is { } served)
            {
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(served), 200, "OK",
                    $"Access-Control-Allow-Origin: https://{Editor.HostName}\nContent-Type: application/octet-stream");
                return;
            }
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
        };
        core.Navigate($"https://{Editor.HostName}/{Editor.Entry}");
        var finished = await Task.WhenAny(_ready.Task, Task.Delay(StartTimeout));
        if (finished != _ready.Task) throw new TimeoutException("편집기가 준비되지 않았어요");
        await _ready.Task;
        SendThemeColors();
    }

    /// <summary>앱 테마의 색을 편집기 페이지에 --app-* 변수로 넘긴다. 편집기 위쪽을 앱과 같은 색으로 그리는 데 쓰고, 쓰지 않는 편집기는 그냥 둔다.</summary>
    private void SendThemeColors()
    {
        if (_view.CoreWebView2 is not { } core || !_ready.Task.IsCompletedSuccessfully) return;
        var theme = Themes.Current;
        var colors = new Dictionary<string, string>
        {
            ["--app-stage"] = theme.Stage,
            ["--app-chip"] = theme.Chip,
            ["--app-chip-border"] = theme.ChipBorder,
            ["--app-menu"] = theme.Menu,
            ["--app-text"] = theme.Text,
            ["--app-text-secondary"] = theme.TextSecondary,
            ["--app-accent"] = theme.Accent,
        };
        _ = core.ExecuteScriptAsync($$"""
            for (const [name, value] of Object.entries({{JsonSerializer.Serialize(colors)}})) document.documentElement.style.setProperty(name, value);
            document.documentElement.dataset.appTheme = '';
            """);
    }

    private void ApplyTheme()
    {
        SendThemeColors();
        if (_view.CoreWebView2 is not { } core) return;
        core.Profile.PreferredColorScheme = Themes.Current.Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
        if (Application.Current.TryFindResource("StageBrush") is SolidColorBrush stage)
            _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(stage.Color.A, stage.Color.R, stage.Color.G, stage.Color.B);
    }

    // 편집기 페이지 밖으로 나가는 이동(문서 안의 링크 등)은 막고 기본 브라우저로 연다.
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Host == Editor.HostName) return;
        e.Cancel = true;
        OpenOutside(e.Uri);
    }

    private static void OpenOutside(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var target) || target.Scheme is not ("http" or "https" or "mailto")) return;
        try
        {
            Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var json = JsonDocument.Parse(e.WebMessageAsJson);
        var message = json.RootElement;
        switch (message.GetProperty("kind").GetString())
        {
            case "ready":
                _ready.TrySetResult();
                break;
            case "failed":
                _ready.TrySetException(new InvalidOperationException(message.GetProperty("message").GetString()));
                break;
            case "dirty":
                DirtyChanged?.Invoke(message.GetProperty("dirty").GetBoolean());
                break;
            case "key":
                if (ToKey(message.GetProperty("code").GetString()) is { } key)
                {
                    var modifiers = ModifierKeys.None;
                    if (message.GetProperty("ctrl").GetBoolean()) modifiers |= ModifierKeys.Control;
                    if (message.GetProperty("shift").GetBoolean()) modifiers |= ModifierKeys.Shift;
                    if (message.GetProperty("alt").GetBoolean()) modifiers |= ModifierKeys.Alt;
                    KeyPressed?.Invoke(key, modifiers);
                }
                break;
            case "reply":
                var id = message.GetProperty("id").GetInt32();
                if (!_pending.Remove(id, out var reply)) break;
                if (message.GetProperty("ok").GetBoolean()) reply.TrySetResult(message.GetProperty("result").Clone());
                else reply.TrySetException(new InvalidDataException(message.GetProperty("error").GetString()));
                break;
        }
    }

    /// <summary>KeyboardEvent.code(예: KeyS, Tab, F11)를 WPF 키로 바꾼다.</summary>
    private static Key? ToKey(string? code) => code switch
    {
        null => null,
        _ when code.StartsWith("Key", StringComparison.Ordinal) && code.Length == 4 && Enum.TryParse<Key>(code[3..], out var letter) => letter,
        "Tab" => Key.Tab,
        "Escape" => Key.Escape,
        _ when Enum.TryParse<Key>(code, out var other) => other,
        _ => null,
    };

    private async Task<JsonElement> CallAsync(string method, object parameters)
    {
        await StartAsync();
        var id = ++_nextId;
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        _view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { id, method, @params = parameters }));
        return await reply.Task;
    }

    /// <summary>파일을 편집기에 넣고 쪽 수를 돌려준다.</summary>
    public async Task<int> LoadAsync(string path)
    {
        var bytes = await Task.Run(() => RoboaEditor.Core.SharedFile.ReadAllBytes(path));
        var result = await CallAsync("load", new { name = Path.GetFileName(path), data = Convert.ToBase64String(bytes) });
        return result.GetProperty("pageCount").GetInt32();
    }

    /// <summary>보기 화면에 파일을 띄우고, 화면이 알려 준 것(부품 수)을 돌려준다. 나머지는 FinishAsync로 기다린다.</summary>
    public async Task<JsonElement> ShowAsync(string path)
    {
        var bytes = await Task.Run(() => RoboaEditor.Core.SharedFile.ReadAllBytes(path));
        _served = bytes;
        try
        {
            return await CallAsync("load", new { name = Path.GetFileName(path), url = $"https://{FileHost}/{Guid.NewGuid():N}" });
        }
        finally
        {
            // 그사이 다른 파일을 띄우기 시작했으면 그것을 둔다.
            if (_served == bytes) _served = null;
        }
    }

    /// <summary>띄운 파일을 끝까지 읽기를 기다려 크기를 돌려준다. 그사이 다른 파일을 띄우면 예외가 난다.</summary>
    public async Task<string?> FinishAsync() => (await CallAsync("finish", new { })).GetProperty("size").GetString();

    /// <summary>편집기의 지금 문서를 format(hwp, hwpx 등) 파일 내용으로 꺼낸다.</summary>
    public async Task<byte[]> ExportAsync(string format) =>
        Convert.FromBase64String((await CallAsync("export", new { format })).GetString()!);

    /// <summary>꺼낸 내용을 파일에 썼음을 알린다. 편집기는 고친 내용이 없는 상태가 된다.</summary>
    public Task NotifySavedAsync(string path) => CallAsync("saved", new { name = Path.GetFileName(path) });

    /// <summary>
    /// 편집기의 문서를 읽거나(read) 고치라고(edit) 연결 페이지에 넘기고 답을 그대로 받는다. AI 연동이 쓴다.
    /// 페이지가 거절하면 그 이유를 담은 InvalidDataException이 난다.
    /// </summary>
    public Task<JsonElement> RequestAsync(string method, JsonElement parameters) => CallAsync(method, parameters);

    // 편집기 안에서 문서를 스크롤하는 칸. 편집기마다 이름이 다르므로 스크롤되는 칸 가운데 가장 큰 것으로 찾는다.
    private const string FindScroller = """
        const findScroller = () => {
          const pages = [document, ...[...document.querySelectorAll('iframe')].map((frame) => frame.contentDocument).filter(Boolean)];
          let [found, largest] = [null, 0];
          for (const page of pages)
            for (const element of page.querySelectorAll('*')) {
              const size = element.clientWidth * element.clientHeight;
              if (size <= largest || element.scrollHeight <= element.clientHeight + 1) continue;
              if (/auto|scroll/.test(page.defaultView.getComputedStyle(element).overflowY)) [found, largest] = [element, size];
            }
          return found;
        };
        """;

    /// <summary>문서를 세로로 어디까지 내려 보고 있는지. RestoreScrollAsync에 그대로 넘긴다.</summary>
    public async Task<double> ReadScrollAsync()
    {
        var top = await _view.CoreWebView2.ExecuteScriptAsync($"(() => {{ {FindScroller} return findScroller()?.scrollTop ?? 0; }})()");
        return double.TryParse(top, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    /// <summary>문서를 새로 넣은 뒤 보던 자리로 돌아간다. 쪽이 놓이면서 높이가 늘어나므로 닿을 때까지 잠깐 되풀이한다.</summary>
    public Task RestoreScrollAsync(double top) => top <= 0 ? Task.CompletedTask : _view.CoreWebView2.ExecuteScriptAsync($$"""
        (() => {
          {{FindScroller}}
          const top = {{top.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
          let [tries, held] = [30, 0];
          const place = () => {
            const scroller = findScroller();
            held = scroller && Math.abs(scroller.scrollTop - top) < 2 ? held + 1 : 0;
            if (held === 0) scroller?.scrollTo({ top, behavior: 'instant' });
            if (held < 5 && --tries > 0) setTimeout(place, 50);
          };
          place();
        })()
        """);

    /// <summary>편집기에 키보드 포커스를 준다.</summary>
    public void Focus() => _view.Focus();

    public void Dispose()
    {
        Themes.Changed -= ApplyTheme;
        foreach (var pending in _pending.Values) pending.TrySetCanceled();
        _pending.Clear();
        _view.Dispose();
    }
}
