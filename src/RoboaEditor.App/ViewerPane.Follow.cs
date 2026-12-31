using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 보고 있는 파일을 다른 프로그램이 바꾸면 화면을 새 내용으로 맞춘다. 저장하지 않은 수정이 있어도 파일의 내용을 따른다.
/// 폴더 감시(FileSystemWatcher)는 상위 폴더의 이름을 바꾸지 못하게 막으므로 쓰지 않고, 보이는 탭의 파일만 잠깐씩 견준다.
/// 재생이 끊기는 동영상·음악과, 원본과 따로 두는 편집본·붙여 넣은 탭은 따르지 않는다.
/// </summary>
public partial class ViewerPane
{
    private static readonly TimeSpan FollowInterval = TimeSpan.FromMilliseconds(500);
    // 쉬지 않고 쓰는 파일(로그 등)도 이만큼 견준 뒤에는 보여 준다.
    private const int MaxUnsettledChecks = 4;

    private DispatcherTimer? _followTimer;
    // 화면에 떠 있는 내용과 여는 중인 내용.
    private FileVersion? _seen;
    private FileVersion? _opening;
    // 지난번에 견줄 때의 상태. 두 번 잇달아 같으면 다 쓴 것으로 본다.
    private FileStamp? _unsettled;
    private int _unsettledChecks;
    // 열지 못한 내용. 파일이 또 바뀔 때까지 다시 열지 않는다.
    private FileStamp? _rejected;
    private bool _checkingFile;
    // 화면을 새 내용으로 맞추는 동안 다른 곳에 있는 키보드 포커스를 가져오지 않는다.
    private bool _keepFocusAway;

    private bool CanFollow =>
        _shown && !_released && !_draft && _temporary is null && !_saving && !IsWorking
        && _kind is not (MediaKind.None or MediaKind.Video)
        && _seen is { } seen && seen.Path == _currentPath
        // 가려진 웹 편집기는 문서를 다 열지 못한다.
        && !(_webActive && StampMode) && Shell?.WindowState != WindowState.Minimized
        && Mouse.Captured is null && !ComponentDispatcher.IsThreadModal;

    private void FollowFile(bool on)
    {
        if (!on)
        {
            _followTimer?.Stop();
            return;
        }
        if (_followTimer is null)
        {
            _followTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = FollowInterval };
            _followTimer.Tick += (_, _) => _ = CheckFileAsync();
        }
        _followTimer.Start();
    }

    /// <summary>화면에 띄운 뒤로 파일이 바뀌었으면 새 내용으로 맞춘다.</summary>
    private async Task CheckFileAsync()
    {
        if (_checkingFile || !CanFollow || _seen is not { } seen) return;
        _checkingFile = true;
        try
        {
            var stamp = await Task.Run(() => FileStamp.Of(seen.Path));
            if (stamp is null || stamp == seen.Stamp || stamp == _rejected)
            {
                (_unsettled, _unsettledChecks) = (null, 0);
                return;
            }
            if (stamp != _unsettled && ++_unsettledChecks < MaxUnsettledChecks)
            {
                _unsettled = stamp;
                return;
            }
            var now = FileVersion.Of(seen.Path);
            if (await now.Hash is not { } hash || seen != _seen || !CanFollow) return;
            (_unsettled, _unsettledChecks) = (null, 0);
            if (hash == await seen.Hash)
            {
                _seen = now;
                return;
            }
            if (!await ShowNewContentAsync(now))
            {
                _rejected = now.Stamp;
                return;
            }
            _rejected = null;
            if (_currentPath == now.Path) ShowStatus("밖에서 바뀐 내용으로 갱신했어요");
        }
        finally
        {
            _checkingFile = false;
        }
    }

    /// <summary>보던 자리를 지키면서 지금 화면을 now의 내용으로 바꾼다. 읽지 못했으면 보던 화면을 두고 false.</summary>
    private async Task<bool> ShowNewContentAsync(FileVersion now)
    {
        _keepFocusAway = !IsKeyboardFocusWithin;
        try
        {
            switch (_kind)
            {
                case MediaKind.Document:
                    if (!await RefreshDocumentAsync(now.Path)) return false;
                    if (_currentPath == now.Path) _seen = now;
                    return true;
                case MediaKind.Table:
                    return await ReopenTableAsync(now.Path);
                case MediaKind.Image:
                    var (zoomed, view) = (StageZoomed, PageHost.RenderTransform.Value);
                    var size = ImageView.RenderSize;
                    if (!await ReopenAsync(now.Path)) return false;
                    PageHost.UpdateLayout();
                    if (zoomed && ImageView.RenderSize == size) SetStageTransform(view);
                    return true;
                default:
                    return await ReopenAsync(now.Path);
            }
        }
        finally
        {
            _keepFocusAway = false;
        }
    }

    private async Task<bool> ReopenAsync(string path)
    {
        var before = _seen;
        if (OpenerOf(path).Open is not { } open) return false;
        await open(path);
        return _seen != before;
    }

    private async Task<bool> RefreshDocumentAsync(string path)
    {
        TextDocument? text = null;
        if (_textFormat is { } format)
        {
            try
            {
                text = await Task.Run(() => format.ReadText(path));
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                return false;
            }
        }
        if (!await ReloadDocumentAsync()) return false;
        if (path != _currentPath) return true;

        if (_webActive && _web is { } web) return await ReloadWebEditorAsync(web, path);
        if (text is not null)
        {
            if (_readingText is not null) _readingText = text.Text;
            if (_textDocument is not null) ReplaceEditedText(text);
            else if (_previewFormat is not null && TextPreview.Document is not null) RefreshTextPreview();
        }
        else if (_paragraphDocument is not null)
        {
            ClearTextEdit();
            await SetTextEditingAsync(true);
        }
        return true;
    }

    /// <summary>고치던 글을 파일의 글로 바꾼다. 고치던 글은 실행 취소로 되찾을 수 있다.</summary>
    private void ReplaceEditedText(TextDocument text)
    {
        var (caret, offset) = (TextEditBox.CaretIndex, TextEditBox.VerticalOffset);
        _textDocument = text;
        if (TextEditBox.Text != text.Text)
        {
            TextEditBox.BeginChange();
            TextEditBox.SelectAll();
            TextEditBox.SelectedText = text.Text;
            TextEditBox.EndChange();
            TextEditBox.CaretIndex = Math.Min(caret, TextEditBox.Text.Length);
            TextEditBox.ScrollToVerticalOffset(offset);
        }
        _textDirty = false;
        UpdateTextEditUi();
        if (_previewFormat is not null) RefreshTextPreview();
    }

    private async Task<bool> ReloadWebEditorAsync(WebEditorView web, string path)
    {
        var version = _openVersion;
        _webLoading = true;
        try
        {
            var place = await web.ReadScrollAsync();
            await web.LoadAsync(path);
            if (version != _openVersion) return true;
            _webDirty = false;
            UpdateTextEditUi();
            await web.RestoreScrollAsync(place);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version == _openVersion) ShowStatus($"밖에서 바뀐 내용을 불러오지 못했어요: {ex.Message}");
            return false;
        }
        finally
        {
            if (version == _openVersion) _webLoading = false;
        }
    }

    private async Task<bool> ReopenTableAsync(string path)
    {
        if (_table is not { } old || _sheet is not { } shown) return false;
        CommitTableInput();
        _sheetCursors[shown] = CurrentPosition();
        var cursors = old.Sheets.Where(_sheetCursors.ContainsKey).ToDictionary(sheet => sheet.Name, sheet => _sheetCursors[sheet]);
        var (name, index, zoom) = (shown.Name, shown.Index, _viewZoom);
        var scroll = FindChild<ScrollViewer>(TableView);
        var (left, top) = (scroll?.HorizontalOffset ?? 0, scroll?.VerticalOffset ?? 0);

        if (!await ReopenAsync(path)) return false;
        if (_table is not { } table || path != _currentPath) return true;
        _viewZoom = zoom;
        ApplyViewZoom();
        foreach (var sheet in table.Sheets)
            if (cursors.TryGetValue(sheet.Name, out var cursor)) _sheetCursors[sheet] = cursor;
        var target = table.Sheets.FirstOrDefault(sheet => sheet.Name == name) ?? table.Sheets[Math.Clamp(index, 0, table.Sheets.Count - 1)];
        ShowSheet(target);
        // 시트를 띄우면 첫 칸을 고르는 일이 뒤에 잡혀 있으므로, 그 뒤에 보던 칸과 자리로 돌아간다.
        await Dispatcher.InvokeAsync(() =>
        {
            if (_sheet != target) return;
            var (row, column) = _sheetCursors.GetValueOrDefault(target);
            FocusCell(row, column);
            TableView.UpdateLayout();
            if (FindChild<ScrollViewer>(TableView) is not { } view) return;
            view.ScrollToHorizontalOffset(left);
            view.ScrollToVerticalOffset(top);
        }, DispatcherPriority.Loaded);
        return true;
    }
}
