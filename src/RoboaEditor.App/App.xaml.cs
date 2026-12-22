using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace RoboaEditor.App;

public partial class App : Application
{
    private static readonly TimeSpan CheckNoticeDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CheckOnOpenInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan BackgroundClaimTimeout = TimeSpan.FromSeconds(5);
    // 업데이트하고 새 버전을 켤 때 앱을 연 모니터를 넘기는 환경 변수(값은 그 모니터의 한 점 "x,y").
    internal const string OpenAtVariable = "ROBOA_EDITOR_OPEN_AT";

    /// <summary>앱을 연 모니터를 가리키는 점.</summary>
    internal static NativeMethods.ScreenPoint LaunchPoint { get; private set; }

    private bool _checkingOnOpen;
    private DateTime _lastCheckedOnOpen = DateTime.UtcNow;

    private SingleInstance? _instance;
    private PluginHost? _plugins;
    // 창이 뜨기 전에 열어 달라고 받은 파일: 이 앱을 켤 때 받은 것과, 업데이트를 확인하고 받는 동안 다른 프로세스가 넘긴 것.
    // 창이 뜨면 열고 null이 된다. 업데이트하게 되면 새 버전이 대신 연다.
    private List<string>? _waiting = [];

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 앱 창과 업데이트 안내는 마지막으로 창을 닫은 모니터에 띄운다. 업데이트로 다시 켜졌으면 업데이트 전의 앱이 넘긴 모니터를 이어받고,
        // 닫은 적이 없으면 지금 앞에 있는 창(파일을 연 탐색기, 작업 표시줄)이 있는 모니터다. 앞에 있는 창은 바뀌기 전에 지금 잡아 두고, 설정은 아래에서 옮긴 뒤에 읽는다.
        var handedOver = NativeMethods.ScreenPoint.Parse(Environment.GetEnvironmentVariable(OpenAtVariable));
        var inFront = NativeMethods.MonitorPointOf(NativeMethods.GetForegroundWindow());
        Environment.SetEnvironmentVariable(OpenAtVariable, null);
        switch (e.Args.FirstOrDefault())
        {
            case "--register":
                FileAssociations.Register(LoadPlugins());
                Shutdown();
                return;
            case "--mcp":
                // AI 도구가 띄우는 MCP 서버. 창 없이 표준 입출력만 쓰고, 입력이 닫히면 끝난다.
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _ = Task.Run(() =>
                {
                    Automation.McpServer.Run();
                    Dispatcher.BeginInvoke(Shutdown);
                });
                return;
            case "--unregister":
                FileAssociations.Unregister();
                Shutdown();
                return;
        }

        // 넘겨받는 쪽은 현재 폴더가 다르므로 상대 경로는 여기서 풀어 둔다.
        // AI 연동(MCP)이 켠 앱은 사람의 화면과 분리된 데스크톱에서 돌고(BackgroundDesktop), 사람이 켠 앱과 따로 하나만 켜 둔다.
        const string automationFlag = "--automation";
        var background = e.Args.Contains(automationFlag);
        Automation.AutomationTools.LaunchedForAutomation = background;
        var paths = e.Args.Where(a => a != automationFlag).Select(FullPath).ToList();
        _instance = background ? await ClaimBackgroundAsync() : SingleInstance.Claim(SingleInstance.DefaultName);
        // 먼저 켜진 앱이 있으면 파일을 넘기고 끝낸다. 넘기지 못했으면 따로 켠다.
        if (_instance is null && (background || SingleInstance.Send(SingleInstance.DefaultName, paths)))
        {
            Shutdown();
            return;
        }
        _instance?.Listen(received => Dispatcher.BeginInvoke(() => OpenFromOtherProcess(received)));

        // 설정은 처음 쓸 때 한 번만 읽으므로, 예전 이름이나 쓰던 앱의 것을 먼저 옮겨 둔다.
        AppInfo.CopyReleaseData();
        AppInfo.MoveLegacyData();
        LaunchPoint = handedOver ?? NativeMethods.ScreenPoint.Parse(Settings.Current.WindowMonitor) ?? inFront;
        Themes.EnsureApplied();
        var open = _waiting!;
        open.AddRange(paths);
        // 새 버전은 창을 띄우기 전에 확인한다. 확인은 네트워크를 기다리는 일이라, 그동안 플러그인을 읽고 창까지 만들어 둔다.
        // 업데이트하게 되면 만들어 둔 창은 띄우지 않고 끝낸다.
        // 안내 창만 떠 있다가 닫혀도 앱이 끝나지 않게, 창을 띄울 때까지는 직접 끝낼 때만 끝나게 한다.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // AI 연동으로 켠 앱은 업데이트 안내 창으로 사람을 방해하지 않도록 켤 때 확인하지 않는다.
        var update = Settings.Current.AutoUpdate && Updater.IsSupported && !background
            ? Updater.CheckAsync() : null;
        _plugins = LoadPlugins();
        // 한글·Word 편집기 엔진은 띄우는 데 오래 걸리므로 창을 만드는 동안 함께 띄운다.
        WebEditorView.Prewarm();
        // 보이지 않는 데스크톱에서는 그래픽 카드로 그린 화면이 창에 올라오지 않아 창 그림이 비어 나오므로, 소프트웨어로 그린다.
        if (background) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var window = new MainWindow(_plugins, open)
        {
            OpenedAt = LaunchPoint,
        };
        var opened = open.Count;
        if (update is not null && await UpdateBeforeStartAsync(update, open))
        {
            Shutdown();
            return;
        }
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        // 창을 만든 뒤에 다른 프로세스가 넘긴 파일은 창을 띄우고 나서 연다.
        var late = open.Skip(opened).ToList();
        _waiting = null;
        window.Show();
        if (late.Count > 0) window.OpenFiles(late);
        // AI 연동은 하나만 켜 둔 앱이 맡는다. 따로 켜진 앱까지 받으면 요청이 어느 앱으로 갈지 알 수 없다.
        if (_instance is not null) Automation.AutomationServer.Start();
        RegisterQuietly(_plugins);
        _ = Task.Run(Updater.RemoveOldExtractions);
        _ = Task.Run(Updater.RemoveReplacedExecutables);
        if (Updater.IsBundled) DesktopIcon.RestoreInBackground();
    }

    /// <summary>
    /// 새 버전이 있으면 안내 창만 띄운 채 받아서 바꿔 끼울 준비를 한다. true면 앱을 끝내야 하고, 새 버전이 openPaths를 열며 켜진다.
    /// 새 버전이 없거나 확인하지 못했거나 받지 못했으면 false이고 지금 버전으로 연다.
    /// </summary>
    private static async Task<bool> UpdateBeforeStartAsync(Task<(Updater.Check Result, Updater.Release? Release)> checking, IReadOnlyList<string> openPaths)
    {
        // 확인이 금방 끝나지 않으면 켜지는 중임을 알 수 있게 작은 안내를 띄운다.
        UpdateWindow? notice = null;
        if (await Task.WhenAny(checking, Task.Delay(CheckNoticeDelay)) != checking)
        {
            notice = UpdateWindow.Checking(LaunchPoint);
            notice.Show();
        }
        var (_, release) = await checking;
        notice?.Close();
        return release is not null && await Updater.InstallAsync(release, openPaths, LaunchPoint);
    }

    private async void OpenFromOtherProcess(IReadOnlyList<string> paths)
    {
        if (_waiting is not null)
        {
            _waiting.AddRange(paths);
            return;
        }
        if (await UpdateOnOpenAsync(paths)) return;
        RoboaEditor.App.MainWindow.OpenExternal(paths);
    }

    /// <summary>
    /// 켜 둔 앱으로 파일을 열 때(탐색기에서 두 번 누르기 등)도 새 버전이 있으면 열기 전에 업데이트한다. 열어 둔 탭과 새로 연 파일은
    /// 새 버전이 모두 다시 연다. 저장하지 않은 내용이 있으면 닫을 수 없으므로 이번에는 건너뛴다. 업데이트했으면 true.
    /// </summary>
    private async Task<bool> UpdateOnOpenAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || _checkingOnOpen || !Settings.Current.AutoUpdate || !Updater.IsSupported) return false;
        // 자주 여는 동안 매번 묻지 않도록, 새 버전이 없다고 확인한 뒤 얼마 동안은 다시 확인하지 않는다.
        if (DateTime.UtcNow - _lastCheckedOnOpen < CheckOnOpenInterval) return false;
        if (RoboaEditor.App.MainWindow.HasUnsavedChanges) return false;
        _checkingOnOpen = true;
        try
        {
            var (_, release) = await Updater.CheckAsync();
            _lastCheckedOnOpen = DateTime.UtcNow;
            if (release is null || RoboaEditor.App.MainWindow.HasUnsavedChanges) return false;
            var reopen = RoboaEditor.App.MainWindow.FilesToReopen()
                .Where(file => !paths.Contains(file, StringComparer.OrdinalIgnoreCase)).Concat(paths).ToList();
            RoboaEditor.App.MainWindow.SetAllEnabled(false);
            // 새 버전은 지금 앱 창이 있는 모니터에 연다. 닫을 때 기억하는 모니터와 같다.
            if (await Updater.InstallAsync(release, reopen, RoboaEditor.App.MainWindow.MonitorPoint()))
            {
                RoboaEditor.App.MainWindow.ClosingForUpdate = true;
                Shutdown();
                return true;
            }
            RoboaEditor.App.MainWindow.SetAllEnabled(true);
            return false;
        }
        finally
        {
            _checkingOnOpen = false;
        }
    }

    /// <summary>방금 끝나는 중인 백그라운드 앱이 자리를 비울 때까지 잠깐 기다려 본다. 이미 잘 돌고 있는 앱이 있으면 null.</summary>
    private static async Task<SingleInstance?> ClaimBackgroundAsync()
    {
        var until = DateTime.UtcNow + BackgroundClaimTimeout;
        while (true)
        {
            if (SingleInstance.Claim(SingleInstance.BackgroundName) is { } claimed) return claimed;
            if (DateTime.UtcNow > until) return null;
            await Task.Delay(100);
        }
    }

    private static string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        _plugins?.Dispose();
        if (Updater.IsBundled) DesktopIcon.Remember();
        base.OnExit(e);
    }

    /// <summary>
    /// 설치하지 않고 받은 실행 파일만 켜도 파일 열기 후보가 되도록, 창을 띄운 뒤 뒤에서 조용히 등록한다.
    /// 개발 빌드나 zip을 풀어 그 자리에서 쓰는 앱은 자리가 정해진 것이 아니므로 등록하지 않는다.
    /// </summary>
    private static void RegisterQuietly(PluginHost plugins)
    {
        if (!Updater.IsBundled || AppInfo.IsAlpha) return;
        _ = Task.Run(() =>
        {
            try
            {
                FileAssociations.EnsureRegistered(plugins);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                // 등록하지 못해도 앱을 쓰는 데는 지장이 없다. 다음에 켤 때 다시 해 본다.
            }
        });
    }

    private static PluginHost LoadPlugins() => PluginHost.Load(Path.Combine(AppContext.BaseDirectory, "plugins"));

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AskDialog.TellCrash(e.Exception);
        e.Handled = true;
    }
}
