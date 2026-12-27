using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace RoboaEditor.App;

/// <summary>
/// 파일을 고르는 창. 즐겨찾기·네트워크 폴더·최근 위치를 그대로 쓰도록 Windows의 창을 띄우되, 덮어쓸지는 앱의 창으로 묻는다.
/// 앱에서 파일을 고르게 하는 것은 모두 여기로 한다.
/// </summary>
internal static class FileDialogs
{
    /// <summary>파일을 고르는 창을 띄우는 중이거나 띄워 두었는지. 창이 화면에 나타나기 전부터 true다.</summary>
    public static bool Showing { get; private set; }

    private static bool Show(CommonDialog dialog, Window owner)
    {
        Showing = true;
        try
        {
            return dialog.ShowDialog(owner) == true;
        }
        finally
        {
            Showing = false;
        }
    }

    /// <summary>열 파일을 고른다. 그만두면 빈 배열.</summary>
    public static string[] Open(Window owner, string filter, string? title = null, string? folder = null, bool many = false)
    {
        var dialog = new OpenFileDialog { Title = title ?? "", Filter = filter, InitialDirectory = folder ?? "", Multiselect = many };
        return Show(dialog, owner) ? dialog.FileNames : [];
    }

    public static string? Folder(Window owner, string title, string? start)
    {
        var dialog = new OpenFolderDialog { Title = title, InitialDirectory = start ?? "" };
        return Show(dialog, owner) ? dialog.FolderName : null;
    }

    /// <summary>저장할 자리를 고른다. suggested는 처음에 보일 전체 경로다. 이미 있는 파일을 고르면 덮어쓸지 묻고, 아니라고 하면 다시 고르게 한다.</summary>
    public static string? Save(Window owner, string suggested, string filter, int filterIndex = 1)
    {
        while (true)
        {
            var dialog = new SaveFileDialog
            {
                InitialDirectory = Path.GetDirectoryName(suggested) ?? "",
                FileName = Path.GetFileName(suggested),
                Filter = filter,
                FilterIndex = filterIndex,
                DefaultExt = Path.GetExtension(suggested),
                AddExtension = true,
                OverwritePrompt = false,
            };
            if (!Show(dialog, owner)) return null;
            (suggested, filterIndex) = (dialog.FileName, dialog.FilterIndex);
            if (!File.Exists(suggested)) return suggested;
            if (AskDialog.Ask(owner, $"{Path.GetFileName(suggested)} 파일을 덮어쓸까요?", "같은 이름의 파일이 이미 있어요. 덮어쓰면 그 파일의 내용이 바뀌어요.",
                    "덮어쓰기", cancel: "다른 이름 고르기") == MessageBoxResult.Yes) return suggested;
        }
    }
}
