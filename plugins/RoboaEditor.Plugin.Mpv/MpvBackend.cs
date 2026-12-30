using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Mpv;

/// <summary>
/// libmpv로 재생한다. mpv는 자기 스레드에서 우리 창의 자식 창을 만들면서 UI 스레드에 메시지를 보내기 때문에,
/// UI 스레드가 mpv를 기다리는 순간 서로 멈춘다. 그래서 UI 스레드에서는 기다리는 호출을 하지 않는다:
/// 초기화·종료는 다른 스레드에서 하고, 명령은 비동기로 넣고, 상태 값은 mpv가 알려 줄 때마다 저장해 둔다.
/// </summary>
public sealed class MpvBackend : IVideoBackend
{
    private readonly VideoHost _host = new();
    private readonly object _gate = new();
    private IntPtr _ctx;
    private Task? _initTask;
    private Thread? _eventThread;
    private volatile bool _running;
    private string? _pendingPath;

    private double _volume = 100;
    private bool _muted;
    private double _speed = 1.0;

    private double _position;
    private double _duration;
    private volatile bool _paused;
    private volatile bool _eof;

    public string Name => "mpv 동영상 엔진";

    public IReadOnlyCollection<string> AudioExtensions { get; } =
        [".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".wma"];

    public IReadOnlyCollection<string> Extensions { get; }

    private static readonly string[] VideoExtensions =
    [
        ".mp4", ".m4v", ".mkv", ".webm", ".avi", ".mov", ".wmv", ".flv", ".ts", ".m2ts", ".mts",
        ".mpg", ".mpeg", ".vob", ".3gp", ".ogv", ".rmvb",
    ];

    public FrameworkElement View => _host;

    public event EventHandler<string>? Failed;
    public event EventHandler? Clicked;
    public event EventHandler? DoubleClicked;
    public event EventHandler<int>? Wheel;

    public MpvBackend()
    {
        Extensions = [.. VideoExtensions, .. AudioExtensions];
        _host.HandleCreated += hwnd => _initTask ??= Task.Run(() => Initialize(hwnd));
    }

    private void Initialize(IntPtr hwnd)
    {
        var ctx = IntPtr.Zero;
        try
        {
            ctx = LibMpv.mpv_create();
            if (ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create 실패");

            SetOption(ctx, "wid", hwnd.ToInt64().ToString(CultureInfo.InvariantCulture));
            SetOption(ctx, "vo", "gpu-next");
            SetOption(ctx, "hwdec", "auto-safe");
            SetOption(ctx, "keep-open", "yes");
            SetOption(ctx, "idle", "yes");
            SetOption(ctx, "force-window", "yes");
            SetOption(ctx, "osc", "no");
            SetOption(ctx, "terminal", "no");
            SetOption(ctx, "input-default-bindings", "no");
            SetOption(ctx, "input-vo-keyboard", "no");
            SetOption(ctx, "drag-and-drop", "no");
            SetOption(ctx, "cursor-autohide", Format(IVideoBackend.PointerIdle.TotalMilliseconds));

            var code = LibMpv.mpv_initialize(ctx);
            if (code < 0) throw new InvalidOperationException($"mpv_initialize: {LibMpv.ErrorString(code)}");

            LibMpv.mpv_observe_property(ctx, 0, "time-pos", LibMpv.FormatDouble);
            LibMpv.mpv_observe_property(ctx, 0, "duration", LibMpv.FormatDouble);
            LibMpv.mpv_observe_property(ctx, 0, "pause", LibMpv.FormatFlag);
            LibMpv.mpv_observe_property(ctx, 0, "eof-reached", LibMpv.FormatFlag);

            lock (_gate)
            {
                _ctx = ctx;
                _running = true;

                // 마우스 입력은 mpv 창이 받으므로 앱에 메시지로 넘긴다.
                Command("keybind", "MBTN_LEFT", "script-message mp-click");
                Command("keybind", "MBTN_LEFT_DBL", "script-message mp-dblclick");
                Command("keybind", "WHEEL_UP", "script-message mp-wheel-up");
                Command("keybind", "WHEEL_DOWN", "script-message mp-wheel-down");
                Command("set", "volume", Format(_volume));
                Command("set", "mute", _muted ? "yes" : "no");
                Command("set", "speed", Format(_speed));

                _eventThread = new Thread(() => EventLoop(ctx)) { IsBackground = true, Name = "mpv events" };
                _eventThread.Start();

                if (_pendingPath is { } path)
                {
                    _pendingPath = null;
                    Load(path);
                }
            }
        }
        catch (Exception ex)
        {
            if (ctx != IntPtr.Zero && !_running) LibMpv.mpv_terminate_destroy(ctx);
            var message = ex is DllNotFoundException
                ? "동영상 엔진(libmpv-2.dll)을 찾지 못했어요"
                : $"동영상 엔진을 시작하지 못했어요: {ex.Message}";
            Failed?.Invoke(this, message);
        }
    }

    public void Open(string path)
    {
        lock (_gate)
        {
            if (_running) Load(path);
            else _pendingPath = path;
        }
    }

    private void Load(string path)
    {
        _position = 0;
        _duration = 0;
        _eof = false;
        Command("loadfile", path, "replace");
        Command("set", "pause", "no");
    }

    public void Stop()
    {
        lock (_gate)
        {
            _pendingPath = null;
            if (_running) Command("stop");
        }
    }

    public bool IsPaused
    {
        get => _paused;
        set
        {
            // keep-open 상태에서 끝까지 본 영상은 처음부터 다시 튼다.
            if (!value && _eof) Seek(0, relative: false);
            _paused = value;
            Command("set", "pause", value ? "yes" : "no");
        }
    }

    public double Position => _position;

    public double Duration => _duration;

    public void Seek(double seconds, bool relative) =>
        Command("seek", Format(seconds), relative ? "relative" : "absolute");

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0, 100);
            Command("set", "volume", Format(_volume));
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            _muted = value;
            Command("set", "mute", value ? "yes" : "no");
        }
    }

    public double Speed
    {
        get => _speed;
        set
        {
            _speed = value;
            Command("set", "speed", Format(value));
        }
    }

    private void EventLoop(IntPtr ctx)
    {
        while (_running)
        {
            var ev = LibMpv.mpv_wait_event(ctx, -1);
            var data = Marshal.ReadIntPtr(ev, 16);
            switch (Marshal.ReadInt32(ev))
            {
                case LibMpv.EventShutdown:
                    return;
                case LibMpv.EventPropertyChange:
                    OnPropertyChange(data);
                    break;
                case LibMpv.EventEndFile:
                    if (Marshal.ReadInt32(data) == LibMpv.EndFileReasonError)
                        Failed?.Invoke(this, $"재생할 수 없는 파일이에요 ({LibMpv.ErrorString(Marshal.ReadInt32(data, 4))})");
                    break;
                case LibMpv.EventClientMessage:
                    if (Marshal.ReadInt32(data) < 1) break;
                    var args = Marshal.ReadIntPtr(data, IntPtr.Size);
                    switch (Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(args)))
                    {
                        case "mp-click": Clicked?.Invoke(this, EventArgs.Empty); break;
                        case "mp-dblclick": DoubleClicked?.Invoke(this, EventArgs.Empty); break;
                        case "mp-wheel-up": Wheel?.Invoke(this, 1); break;
                        case "mp-wheel-down": Wheel?.Invoke(this, -1); break;
                    }
                    break;
            }
        }
    }

    // mpv_event_property { const char* name; mpv_format format; void* data; }
    private void OnPropertyChange(IntPtr property)
    {
        var name = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(property));
        var format = Marshal.ReadInt32(property, IntPtr.Size);
        var value = Marshal.ReadIntPtr(property, IntPtr.Size * 2);
        var available = format != LibMpv.FormatNone && value != IntPtr.Zero;
        switch (name)
        {
            case "time-pos":
                _position = available ? BitConverter.Int64BitsToDouble(Marshal.ReadInt64(value)) : 0;
                break;
            case "duration":
                _duration = available ? BitConverter.Int64BitsToDouble(Marshal.ReadInt64(value)) : 0;
                break;
            case "pause":
                _paused = available && Marshal.ReadInt32(value) != 0;
                break;
            case "eof-reached":
                _eof = available && Marshal.ReadInt32(value) != 0;
                break;
        }
    }

    public void Dispose()
    {
        var init = _initTask;
        if (init is null) return;
        _initTask = Task.CompletedTask;

        // 종료 중에도 mpv가 UI 스레드에 메시지를 보내므로, 기다리는 동안 메시지 펌프를 돌린다.
        WaitPumping(init.ContinueWith(_ =>
        {
            IntPtr ctx;
            lock (_gate)
            {
                ctx = _ctx;
                _ctx = IntPtr.Zero;
                if (!_running) return;
                _running = false;
            }
            LibMpv.mpv_wakeup(ctx);
            _eventThread?.Join();
            LibMpv.mpv_terminate_destroy(ctx);
        }, TaskScheduler.Default));
    }

    private static void WaitPumping(Task task)
    {
        if (Dispatcher.FromThread(Thread.CurrentThread) is null)
        {
            task.Wait();
            return;
        }
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
    }

    private static void SetOption(IntPtr ctx, string name, string value)
    {
        var code = LibMpv.mpv_set_option_string(ctx, name, value);
        if (code < 0) throw new InvalidOperationException($"{name}: {LibMpv.ErrorString(code)}");
    }

    private void Command(params string[] args)
    {
        var ctx = _ctx;
        if (!_running || ctx == IntPtr.Zero) return;
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            LibMpv.mpv_command_async(ctx, 0, ptrs);
        }
        finally
        {
            foreach (var p in ptrs)
                if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

    private static string Format(double value) => value.ToString(CultureInfo.InvariantCulture);
}
