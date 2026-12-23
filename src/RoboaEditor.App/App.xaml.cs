using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace RoboaEditor.App;

public partial class App : Application
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan BackgroundClaimTimeout = TimeSpan.FromSeconds(5);
    // 업데이트하고 새 버전을 켤 때 앱을 연 모니터를 넘기는 환경 변수(값은 그 모니터의 한 점 "x,y").
    internal const string OpenAtVariable = "ROBOA_EDITOR_OPEN_AT";

    /// <summary>앱을 연 모니터를 가리키는 점.</summary>
    internal static NativeMethods.ScreenPoint LaunchPoint { get; private set; }

    private bool _checking;
    private DateTime _lastChecked;

    private SingleInstance? _instance;
    private PluginHost? _plugins;
    // 끝난 뒤 다시 켤 때 열 파일. 다시 켜지 않으면 null이다.
    private IReadOnlyList<string>? _restart;
    // 플러그인을 읽는 동안 다른 프로세스가 열어 달라고 넘긴 파일. 다 읽으면 열고 null이 된다.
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
                FileAssociations.Register(PluginHost.Load(PluginsFolder));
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
                FileAssociations.Release();
                Shutdown();
                return;
        }

        Installation.ClaimTaskbar();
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
        // 보이지 않는 데스크톱에서는 그래픽 카드로 그린 화면이 창에 올라오지 않아 창 그림이 비어 나오므로, 소프트웨어로 그린다.
        if (background) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        // 파일을 두 번 누르면 창부터 떠야 한다. 오래 걸릴 수 있는 일(플러그인 읽기, 새 버전 확인, 파일 읽기)은 창을 띄우는 것을 막지 않는다.
        var finding = Task.Run(() => PluginHost.Find(PluginsFolder));
        var window = new MainWindow(paths)
        {
            OpenedAt = LaunchPoint,
        };
        // 평소에는 창을 만드는 사이에 다 읽는다. 아직이면 여는 중인 창을 먼저 띄운다.
        if (!finding.IsCompleted) window.ShowOpening();
        var found = await finding;
        // 기다리는 사이에 창을 닫았으면 앱도 끝나는 중이다.
        if (Windows.Count == 0) return;
        // 한글·Word 편집기 엔진은 띄우는 데 오래 걸리므로 탭을 만드는 동안 함께 띄운다.
        WebEditorView.Prewarm();
        _plugins = PluginHost.Create(found);
        window.Start(_plugins);
        window.Show();
        var late = _waiting!;
        _waiting = null;
        if (late.Count > 0) window.OpenFiles(late);
        // AI 연동으로 켠 앱은 업데이트 안내 창으로 사람을 방해하지 않도록 확인하지 않는다.
        if (!background) _ = UpdateAsync();
        // AI 연동은 하나만 켜 둔 앱이 맡는다. 따로 켜진 앱까지 받으면 요청이 어느 앱으로 갈지 알 수 없다.
        if (_instance is not null) Automation.AutomationServer.Start();
        RegisterQuietly(_plugins);
        _ = Task.Run(Installation.RemoveOld);
        if (Installation.IsInstalled) DesktopIcon.RestoreInBackground();
    }

    private void OpenFromOtherProcess(IReadOnlyList<string> paths)
    {
        if (_waiting is not null)
        {
            _waiting.AddRange(paths);
            return;
        }
        RoboaEditor.App.MainWindow.OpenExternal(paths);
        if (paths.Count > 0) _ = UpdateAsync();
    }

    /// <summary>
    /// 켤 때와 켜 둔 앱으로 파일을 열 때(탐색기에서 두 번 누르기 등) 뒤에서 새 버전을 확인하고, 있으면 업데이트한다. 열어 둔 탭은 새 버전이 모두 다시 연다.
    /// 저장하지 않은 내용이 있으면 닫을 수 없으므로 이번에는 건너뛴다.
    /// </summary>
    private async Task UpdateAsync()
    {
        if (_checking || !Settings.Current.AutoUpdate || !Updater.IsSupported) return;
        // 자주 여는 동안 매번 묻지 않도록, 확인한 뒤 얼마 동안은 다시 확인하지 않는다.
        if (DateTime.UtcNow - _lastChecked < CheckInterval) return;
        if (RoboaEditor.App.MainWindow.HasUnsavedChanges) return;
        _checking = true;
        try
        {
            var (_, release) = await Task.Run(Updater.CheckAsync);
            _lastChecked = DateTime.UtcNow;
            if (release is null || Updater.IsInstalling || Windows.Count == 0 || RoboaEditor.App.MainWindow.HasUnsavedChanges) return;
            RoboaEditor.App.MainWindow.SetAllEnabled(false);
            // 새 버전은 지금 앱 창이 있는 모니터에 연다. 닫을 때 기억하는 모니터와 같다.
            var at = RoboaEditor.App.MainWindow.MonitorPoint();
            if (await Updater.InstallAsync(release, at))
            {
                Restart(RoboaEditor.App.MainWindow.FilesToReopen(), at);
                return;
            }
            RoboaEditor.App.MainWindow.SetAllEnabled(true);
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>업데이트한 뒤 앱을 끝내고 새 버전으로 다시 켠다. 새 버전은 같은 모니터에 뜨고 files를 탭으로 연다.</summary>
    internal static void Restart(IReadOnlyList<string> files, NativeMethods.ScreenPoint at)
    {
        var app = (App)Current;
        app._restart = files;
        Environment.SetEnvironmentVariable(OpenAtVariable, at.ToString());
        RoboaEditor.App.MainWindow.ClosingForUpdate = true;
        app.Shutdown();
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
        if (Installation.IsInstalled) DesktopIcon.Remember();
        // 새로 켜진 앱이 이 앱에 파일을 넘기고 끝나지 않도록, 자리(_instance)를 비운 뒤에 켠다.
        if (_restart is not null) Installation.Start(_restart);
        base.OnExit(e);
    }

    /// <summary>
    /// 설치하면 바로 파일 열기 후보가 되도록, 창을 띄운 뒤 뒤에서 조용히 등록한다. 개발 빌드는 등록하지 않는다.
    /// </summary>
    private static void RegisterQuietly(PluginHost plugins)
    {
        if (!Installation.IsInstalled || AppInfo.IsAlpha) return;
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

    private static string PluginsFolder => Path.Combine(AppContext.BaseDirectory, "plugins");

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AskDialog.TellCrash(e.Exception);
        e.Handled = true;
    }
}
