using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace RoboaEditor.App;

/// <summary>
/// 바탕화면에 둔 실행 파일의 아이콘 자리를 지킨다. 실행 파일 하나로 묶었던 1.47까지의 앱에서 업데이트하면 그 파일이 통째로 바뀌는데, 탐색기는 처음 보는 파일로 여겨
/// 아이콘을 정렬된 빈자리로 옮긴다. 그래서 끝날 때 자리를 기억해 두고, 실행 파일이 바뀐 뒤 처음 켤 때 그 자리로 되돌린다.
/// 탐색기의 바탕화면 보기(IFolderView)에 묻고 시키므로, 탐색기가 없거나 아이콘 자동 정렬을 켜 두었으면 아무것도 하지 않는다.
/// </summary>
internal static class DesktopIcon
{
    private const int SwcDesktop = 8;
    private const int SwfoNeedDispatch = 1;
    private const uint SvgioAllView = 2;
    private const uint SvsiPositionItem = 0x80;
    private const uint SigdnFileSysPath = 0x80058000;
    private static readonly Guid ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid TopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly string SpotFile = Path.Combine(AppInfo.DataFolder, "desktop-icon.json");
    // 바뀐 실행 파일은 탐색기가 알아채기까지 잠깐 걸린다.
    private static readonly TimeSpan AppearWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AppearPoll = TimeSpan.FromMilliseconds(500);

    private static readonly string Exe = Installation.StartedFrom;
    // 이 프로세스가 켜질 때 실행 파일을 쓴 시각. 다르면 그사이 실행 파일이 바뀐 것이다.
    private static DateTime _startedFrom;
    // 바뀐 실행 파일을 탐색기가 알아채기를 다 기다렸는지. 그 전의 자리는 곧 옮겨질 수 있어 기억하지 않는다.
    private static volatile bool _settled;

    private sealed record Spot(int X, int Y, DateTime Written);

    /// <summary>실행 파일이 바뀌어 아이콘이 기억한 자리를 떠났으면 되돌리고, 지금 자리를 기억한다. 탐색기를 기다리므로 뒤에서 돈다.</summary>
    public static void RestoreInBackground()
    {
        _startedFrom = File.GetLastWriteTimeUtc(Exe);
        var thread = new Thread(() =>
        {
            var saved = Load();
            var changed = saved is not null && saved.Written != _startedFrom;
            (int X, int Y)? last = null;
            for (var waited = TimeSpan.Zero; waited < AppearWait; waited += AppearPoll)
            {
                last = Find(Exe) ?? last;
                if (last is { } at)
                {
                    if (!changed) break;
                    // 아직 제자리면 탐색기가 바뀐 것을 모르는 것일 수 있어 더 지켜본다.
                    if (at != (saved!.X, saved.Y))
                    {
                        if (Move(Exe, (saved.X, saved.Y))) last = (saved.X, saved.Y);
                        break;
                    }
                }
                Thread.Sleep(AppearPoll);
            }
            if (last is not { } spot) return;
            Save(new Spot(spot.X, spot.Y, _startedFrom));
            _settled = true;
        }) { IsBackground = true, Name = "DesktopIcon" };
        // 셸 개체는 STA에서 부른다.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>
    /// 끝날 때 지금 자리를 기억한다. RestoreInBackground로 지켜본 앱(MCP 서버 등이 아닌 창을 띄운 앱)만 기억하고, 켜져 있는 동안
    /// 실행 파일이 바뀌었으면 그 아이콘은 이미 옮겨진 것이라 기억하지 않는다. STA에서 부른다.
    /// </summary>
    public static void Remember()
    {
        if (!_settled) return;
        try
        {
            if (File.GetLastWriteTimeUtc(Exe) == _startedFrom && Find(Exe) is { } at) Save(new Spot(at.X, at.Y, _startedFrom));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static Spot? Load()
    {
        try
        {
            return File.Exists(SpotFile) ? JsonSerializer.Deserialize<Spot>(File.ReadAllText(SpotFile)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void Save(Spot spot)
    {
        try
        {
            Directory.CreateDirectory(AppInfo.DataFolder);
            File.WriteAllText(SpotFile, JsonSerializer.Serialize(spot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>path 파일의 아이콘 자리. 바탕화면에 없거나 읽지 못하면 null.</summary>
    private static (int X, int Y)? Find(string path) => WithItem(path, (view, item) =>
    {
        view.GetItemPosition(item, out var point);
        return ((int X, int Y)?)(point.X, point.Y);
    });

    /// <summary>path 파일의 아이콘을 at으로 옮긴다. 옮겼으면 true.</summary>
    private static bool Move(string path, (int X, int Y) at) => WithItem(path, (view, item) =>
    {
        // 자동 정렬이면 자리를 정할 수 없다.
        if (view.GetAutoArrange() == 0) return false;
        view.SelectAndPositionItems(1, [item], [new Point { X = at.X, Y = at.Y }], SvsiPositionItem);
        return true;
    });

    private static T? WithItem<T>(string path, Func<IFolderView, IntPtr, T> work)
    {
        try
        {
            if (DesktopView() is not { } view) return default;
            view.ItemCount(SvgioAllView, out var count);
            for (var i = 0; i < count; i++)
            {
                view.Item(i, out var item);
                try
                {
                    // 바탕화면이 셸의 뿌리라서 바탕화면 보기의 항목 ID는 그대로 전체 ID다.
                    if (SHGetNameFromIDList(item, SigdnFileSysPath, out var name) == 0 &&
                        string.Equals(name, path, StringComparison.OrdinalIgnoreCase))
                        return work(view, item);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(item);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
        {
        }
        return default;
    }

    private static IFolderView? DesktopView()
    {
        if (Type.GetTypeFromCLSID(ShellWindows) is not { } type || Activator.CreateInstance(type) is not { } created) return null;
        dynamic windows = created;
        object location = 0;
        object root = Type.Missing;
        var found = windows.FindWindowSW(ref location, ref root, SwcDesktop, out int _, SwfoNeedDispatch);
        if (found is not IServiceProvider provider) return null;
        var browserId = typeof(IShellBrowser).GUID;
        var service = TopLevelBrowser;
        provider.QueryService(ref service, ref browserId, out var browser);
        ((IShellBrowser)browser).QueryActiveShellView(out var shellView);
        return shellView as IFolderView;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    // 쓰는 것은 QueryActiveShellView 하나이고, 앞의 것들은 자리만 맞춘다.
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow();
        void ContextSensitiveHelp();
        void InsertMenusSB();
        void SetMenuSB();
        void RemoveMenusSB();
        void SetStatusTextSB();
        void EnableModelessSB();
        void TranslateAcceleratorSB();
        void BrowseObject();
        void GetViewStateStream();
        void GetControlWindow();
        void SendControlMsg();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        void GetCurrentViewMode();
        void SetCurrentViewMode();
        void GetFolder();
        void Item(int index, out IntPtr pidl);
        void ItemCount(uint flags, out int count);
        void Items();
        void GetSelectionMarkedItem();
        void GetFocusedItem();
        void GetItemPosition(IntPtr pidl, out Point point);
        void GetSpacing();
        void GetDefaultSpacing();

        /// <summary>자동 정렬이면 0(S_OK), 아니면 1(S_FALSE).</summary>
        [PreserveSig]
        int GetAutoArrange();

        void SelectItem();
        void SelectAndPositionItems(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] items,
            [MarshalAs(UnmanagedType.LPArray)] Point[] points, uint flags);
    }
}
