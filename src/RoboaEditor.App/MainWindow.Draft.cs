using System.IO;
using System.Windows;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App;

// AI가 고친 편집본(ViewerPane.Draft.cs)을 보이지 않는 자리에서 만들어 탭으로 띄우고, 저장하거나 버린 뒤 탭을 정리한다.
public partial class MainWindow
{
    /// <summary>source의 파일을 편집본으로 열어 edit로 고친 다음 새 탭으로 띄운다. 고치지 못하면 아무 탭도 띄우지 않는다.</summary>
    internal async Task<T> EditInDraftAsync<T>(ViewerPane source, Func<ViewerPane, Task<T>> edit)
    {
        var pane = new ViewerPane(_plugins.Fork(), null);
        // 웹 편집기는 숨기면 그리기를 멈춰서 문서를 다 열지 못하므로, 숨기지 않고 창의 왼쪽 바깥에 둔다.
        pane.HorizontalAlignment = HorizontalAlignment.Left;
        pane.Width = Math.Max(1, source.ActualWidth);
        pane.Margin = new Thickness(-pane.Width - 100, 0, 0, 0);
        Panes.Children.Add(pane);
        try
        {
            using (source.BusyDrafting())
            {
                await pane.OpenDraftAsync(source);
                var result = await edit(pane);
                if (!All.Contains(this)) throw new EditException("창이 닫혀서 고치지 않았어요");
                pane.ClearValue(HorizontalAlignmentProperty);
                pane.ClearValue(WidthProperty);
                pane.ClearValue(MarginProperty);
                AddTab(pane, _tabs.FindIndex(tab => tab.Pane == source) + 1);
                return result;
            }
        }
        catch
        {
            Panes.Children.Remove(pane);
            pane.Release();
            throw;
        }
    }

    /// <summary>편집본을 저장하지 않고 닫고 원본을 보던 탭으로 돌아간다.</summary>
    internal void DiscardDraft(ViewerPane draft)
    {
        if (_tabs.FirstOrDefault(t => t.Pane == draft) is not { } tab || !draft.IsDraft) return;
        var original = draft.FilePath is { } path ? _tabs.FirstOrDefault(t => t != tab && SameFile(t.Pane, path)) : null;
        // 원본을 보던 탭을 닫아 두었으면 편집본 자리에 원본을 연다.
        if (original is null && draft.FilePath is { } file && File.Exists(file)) AddTab(file);
        else if (original is not null) Select(original);
        Detach(tab);
        draft.Release();
    }

    /// <summary>편집본을 저장한 뒤, 같은 파일의 저장 전 내용을 보여 주던 탭을 닫는다. 편집본을 닫는 중이거나 그 탭뿐인 창이면 닫지 않는다.</summary>
    internal void SettleSavedDraft(ViewerPane saved, string path, bool leaving)
    {
        foreach (var window in All.ToList())
            foreach (var tab in window._tabs.Where(t => t.Pane != saved && SameFile(t.Pane, path) && !t.Pane.HasUnsavedChanges).ToList())
            {
                // 남겨 둔 탭은 파일이 바뀐 것을 스스로 알고 새 내용을 보여 준다(ViewerPane.Follow.cs).
                if (leaving || window._tabs.Count == 1) continue;
                window.Detach(tab);
                tab.Pane.Release();
            }
    }

    private static bool SameFile(ViewerPane pane, string path) =>
        !pane.IsDraft && pane.FilePath is { } open && string.Equals(FullPath(open), FullPath(path), StringComparison.OrdinalIgnoreCase);
}
