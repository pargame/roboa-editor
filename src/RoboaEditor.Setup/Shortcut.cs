using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace RoboaEditor.Setup;

/// <summary>설치된 실행 파일을 가리키는 바로 가기. 앱의 창과 같은 앱 ID를 적어, 작업 표시줄에 고정하면 버전이 바뀌어도 이 바로 가기로 열린다.</summary>
internal static class Shortcut
{
    // PKEY_AppUserModel_ID
    private static readonly Guid AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private const int AppUserModelId = 5;

    public static void Save(string path)
    {
        var link = (IShellLink)new ShellLink();
        link.SetPath(Installation.Launcher);
        link.SetWorkingDirectory(Installation.Root);
        var store = (IPropertyStore)link;
        var key = new PropertyKey { Format = AppUserModel, Id = AppUserModelId };
        var value = new PropVariant { Type = (ushort)VarEnum.VT_LPWSTR, Pointer = Marshal.StringToCoTaskMemUni(Installation.Name) };
        try
        {
            store.SetValue(ref key, ref value);
            store.Commit();
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.Pointer);
        }
        ((IPersistFile)link).Save(path, true);
    }

    /// <summary>바로 가기가 가리키는 파일.</summary>
    public static string TargetOf(string path)
    {
        var link = (IShellLink)new ShellLink();
        ((IPersistFile)link).Load(path, 0);
        var target = new System.Text.StringBuilder(1024);
        link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
        return target.ToString();
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    // 쓰는 것만 형식을 맞추고 나머지는 자리만 맞춘다.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder path, int size, IntPtr data, int flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation();
        void SetIconLocation();
        void SetRelativePath();
        void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount();
        void GetAt();
        void GetValue();
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid Format;
        public int Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public IntPtr Pointer, Rest;
    }
}
