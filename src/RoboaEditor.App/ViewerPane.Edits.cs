using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace RoboaEditor.App;

/// <summary>떠나도 되는지에 대한 답. Go는 계속, Wait는 저장한 뒤에 다시 시작, Stay는 그만두기.</summary>
public enum Leave { Go, Wait, Stay }

/// <summary>
/// 고친 것을 저장하고, 저장하지 않은 채 떠나기 전에 묻는 흐름. 표·글·한글과 Word·사진·도장이 모두 이것 하나를 쓴다.
/// 형식마다 다른 것(고쳤는지, 어디에 어떻게 쓰는지)만 Edits로 알려 주면 저장 단추, Ctrl+S, 메뉴, 탭의 * 표시, 닫을 때 묻기, 편집본, AI의 저장이 함께 된다.
/// </summary>
public partial class ViewerPane
{
    /// <param name="IsDirty">저장하지 않은 내용이 있는지.</param>
    /// <param name="Save">저장한다. 경로가 없으면 원본에 저장한다. 저장했으면 true.</param>
    /// <param name="PickPath">다른 이름으로 저장할 자리를 묻는다. 그만두면 null.</param>
    /// <param name="Ask">저장하지 않고 떠나기 전에 묻는다.</param>
    private sealed record Edits(Func<bool> IsDirty, Func<string?, Task<bool>> Save, Func<Task<string?>> PickPath, Func<MessageBoxResult> Ask);

    private enum SaveTo { Original, NewFile, Ask }

    private bool _saving;
    // 저장하지 않고 떠나겠다고 답했는지. 다른 탭의 저장을 기다렸다가 다시 닫을 때 또 묻지 않는다.
    private bool _abandoned;

    private Edits EditedTable => new(() => _table is { IsDirty: true }, SaveTableAsync, () => Task.FromResult(AskTableSavePath()), AskLeaveFile);
    private Edits EditedText => new(() => _textDirty, SaveTextAsync, PickDocumentPath, AskLeaveFile);
    private Edits EditedWeb => new(() => _webDirty, SaveWebEditorAsync, PickDocumentPath, AskLeaveFile);
    private Edits EditedPhoto => new(() => PhotoUnsaved, SavePhotoFromUserAsync, PickPhotoPathAsync, AskLeaveFile);
    private Edits EditedStamp => new(() => _stampsDirty && _stamps.Count > 0, _ => SaveStampedAsync(), () => Task.FromResult<string?>(null),
        () => AskDialog.Ask(Host, "도장을 넣은 내용을 저장할까요?", "저장하지 않으면 넣은 도장이 사라져요.", "저장", "저장 안 함"));

    /// <summary>지금 탭에서 파일에 저장할 수 있게 고치고 있는 것. 보기만 하는 파일이면 null. 도장은 원본에 저장하지 않으므로 여기 들지 않는다.</summary>
    private Edits? EditedFile => _temporary is not null && OwnEdits is { } edits ? Temporary(edits) : OwnEdits;

    private Edits? OwnEdits =>
        _table is not null ? EditedTable
        : _webActive && _kind == MediaKind.Document ? EditedWeb
        : TextEditing ? EditedText
        // 붙여 넣은 사진은 고치기 화면을 닫아도 저장하지 않은 것으로 남는다.
        : PhotoMode || PhotoUnsaved || _temporary is not null && CanEditPhoto ? EditedPhoto
        : null;

    /// <summary>닫으면 사라질, 저장하지 않은 내용이 있는지.</summary>
    public bool HasUnsavedChanges => EditedFile?.IsDirty() == true || EditedStamp.IsDirty();

    /// <summary>닫기 전에 저장할지 물어야 하는지.</summary>
    public bool NeedsLeaveAnswer => HasUnsavedChanges && !_abandoned;

    /// <summary>
    /// 다른 파일로 넘어가거나 탭·창을 닫기 전에 저장하지 않은 내용을 묻는다. 저장하기로 하면 Wait를 돌려주고 저장이 끝난 뒤 retry를 부른다.
    /// </summary>
    public Leave ConfirmLeave(Action retry)
    {
        CommitTableInput();
        if (!NeedsLeaveAnswer) return Leave.Go;
        _leavingDraft = _draft;
        foreach (var edits in new[] { EditedStamp, EditedFile })
        {
            var answer = AskLeave(edits, retry);
            if (answer != Leave.Go) return answer;
        }
        _abandoned = true;
        return Leave.Go;
    }

    /// <summary>떠나지 않기로 했거나 떠나지 못했을 때 부른다. 다음에 떠날 때 다시 묻는다.</summary>
    public void KeepEdits() => _abandoned = false;

    private Leave AskLeave(Edits? edits, Action retry)
    {
        if (edits?.IsDirty() != true) return Leave.Go;
        switch (edits.Ask())
        {
            case MessageBoxResult.Yes:
                _ = SaveThen(SaveAsync(edits, null), retry);
                return Leave.Wait;
            case MessageBoxResult.No:
                return Leave.Go;
            default:
                return Leave.Stay;
        }
    }

    private async Task SaveThen(Task<bool> saving, Action then)
    {
        if (await saving) then();
        else MainWindow.KeepAllEdits();
    }

    /// <summary>저장된 파일로 하는 일(인쇄, 다른 형식으로 저장, 도장)을 하기 전에, 편집기에서 고친 내용이 있으면 먼저 저장할지 묻는다. 계속해도 되면 true.</summary>
    private bool SavedFirst(string otherwise, Action retry)
    {
        if (!_webActive || !_webDirty || _currentPath is not { } path) return true;
        var answer = AskDialog.Ask(Host, $"{Path.GetFileName(path)}에서 고친 내용을 먼저 저장할까요?",
            $"저장하지 않으면 마지막으로 저장한 {otherwise}.", "저장하고 계속", "저장 안 하고 계속");
        if (answer == MessageBoxResult.Yes) _ = SaveThen(_draft ? SaveAsync(SaveTo.Ask) : SaveAsync(EditedWeb, null), retry);
        return answer == MessageBoxResult.No;
    }

    /// <summary>사용자가 저장을 시켰을 때(단추, Ctrl+S, 메뉴). 편집본은 원본에 저장할지 새 파일로 저장할지부터 묻는다.</summary>
    private async Task<bool> SaveAsync(SaveTo to)
    {
        if (EditedFile is not { } edits || _currentPath is not { } path) return false;
        _leavingDraft = false;
        if (to == SaveTo.Ask)
        {
            var answer = AskDialog.Ask(Host, $"{Path.GetFileName(path)} 원본에 저장할까요?", "새 파일로 저장하면 원본은 그대로 남아요.", "원본에 저장", "새 파일로 저장");
            if (answer == MessageBoxResult.Cancel) return false;
            to = answer == MessageBoxResult.Yes ? SaveTo.Original : SaveTo.NewFile;
        }
        if (to == SaveTo.Original) return await SaveAsync(edits, null);
        return await edits.PickPath() is { } target && await SaveAsync(edits, target);
    }

    private void SaveFromUser() => _ = SaveAsync(_draft ? SaveTo.Ask : SaveTo.Original);

    /// <summary>Ctrl+S는 저장, Ctrl+Shift+S는 다른 이름으로 저장. 도장을 넣는 중이면 둘 다 도장을 찍어 저장한다. 고치고 있는 것이 없으면 false이고, 그때 Ctrl+S는 다른 형식으로 저장 메뉴를 연다.</summary>
    private bool SaveByKey(System.Windows.Input.ModifierKeys modifiers)
    {
        // 도장을 넣는 중이면 도장을 찍은 새 파일로 저장한다. 원본에 쓰지 않으므로 다른 이름으로 저장도 같다.
        if (StampMode)
        {
            _ = SaveStampedAsync();
            return true;
        }
        if (EditedFile is null) return false;
        if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)) _ = SaveAsync(SaveTo.NewFile);
        else SaveFromUser();
        return true;
    }

    private async Task<bool> SaveAsync(Edits edits, string? target)
    {
        if (_saving) return false;
        _saving = true;
        // 편집본은 원본에 저장할지 이미 물었으므로 사진을 덮어쓸지 또 묻지 않는다.
        if (_draft && target is null) _overwriteAccepted = _currentPath;
        try
        {
            if (!await edits.Save(target)) return false;
        }
        finally
        {
            _saving = false;
        }
        AfterSave();
        return true;
    }

    private void AfterSave()
    {
        if (_currentPath is { } path) _seen = FileVersion.Of(path);
        FinishDraft();
        SettleTemporary();
        UpdateNavigationButtons();
        UpdateSaveUi();
    }

    /// <summary>저장 단추와 탭 이름(저장하지 않았으면 *)을 지금 상태에 맞춘다. 고치거나 저장할 때마다 부른다.</summary>
    private void UpdateSaveUi()
    {
        var edits = EditedFile;
        var dirty = edits?.IsDirty() == true;
        SaveButton.Visibility = edits is not null && !_draft ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = dirty;
        var name = _currentPath is null || _kind == MediaKind.None ? null : Path.GetFileName(_currentPath);
        var marked = dirty ? $"{name} *" : name;
        TitleText.Text = marked ?? "";
        if (_header != marked) SetHeader(marked);
    }

    /// <summary>창 메뉴의 저장 항목.</summary>
    private IEnumerable<Control> SaveMenuItems()
    {
        if (_draft)
        {
            yield return Item("원본에 저장", () => _ = SaveAsync(SaveTo.Original));
            yield return Item("새 파일로 저장", () => _ = SaveAsync(SaveTo.NewFile));
            yield return Item("편집본 버리기", () => Shell?.DiscardDraft(this));
        }
        else if (EditedFile is { } edits)
        {
            yield return Item("저장", SaveFromUser, edits.IsDirty(), "Ctrl+S");
            yield return Item("다른 이름으로 저장", () => _ = SaveAsync(SaveTo.NewFile), gesture: "Ctrl+Shift+S");
        }
    }

    private MessageBoxResult AskLeaveFile()
    {
        var name = Path.GetFileName(_currentPath);
        return _draft
            ? AskDialog.Ask(Host, $"{name} 편집본을 저장할까요?", "저장하지 않으면 편집본은 사라지고 원본은 그대로 있어요.", "원본에 저장", "저장 안 함")
            : AskDialog.Ask(Host, $"{name}에서 고친 내용을 저장할까요?", "저장하지 않으면 고친 내용이 사라져요.", "저장", "저장 안 함");
    }

    private Task<string?> PickDocumentPath()
    {
        var extension = Path.GetExtension(_currentPath!);
        return Task.FromResult(AskSavePath(_currentPath!, extension, $"{extension.TrimStart('.').ToUpperInvariant()} 문서", _temporary is null ? "-편집" : ""));
    }

    private void OnSaveClick(object sender, RoutedEventArgs e) => SaveFromUser();
}
