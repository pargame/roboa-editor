using System.IO;
using System.Windows;
using System.Windows.Input;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 웹 편집기(한글 편집기 등)로 문서를 여는 부분. 편집기가 있는 형식은 열자마자 편집기로 보여 주고 바로 고치게 한다.
/// 쪽으로 그린 보기(_document)도 함께 열어 두어서 인쇄, 다른 형식으로 저장, 도장은 저장된 파일로 그대로 한다.
/// 편집기를 띄우지 못하면 쪽으로 그린 보기로 연다.
/// </summary>
public partial class ViewerPane
{
    private WebEditorView? _web;
    // 지금 파일을 편집기로 보고 있는지.
    private bool _webActive;
    private bool _webDirty;
    // 편집기에 파일을 넣는 중인지. 다 들어가기 전에는 문서를 읽거나 고칠 수 없다.
    private bool _webLoading;

    /// <summary>편집기로 파일을 연다. 열었으면 true, 띄우지 못했으면 false이고 그때는 쪽으로 그린 보기를 쓴다.</summary>
    private async Task<bool> ShowWebEditorAsync(WebEditor editor, string path, int version)
    {
        try
        {
            var web = UseWebEditor(editor);
            // 엔진이 창 크기를 알아야 그릴 수 있으므로 자리는 잡아 두고, 다 열릴 때까지는 여는 중 화면 아래에 숨겨 둔다.
            SetWebEditorDot(false);
            WebEditorSlot.Visibility = Visibility.Visible;
            WebEditorSlot.Opacity = 0;
            _webLoading = true;
            await web.LoadAsync(path);
            if (version != _openVersion) return true;
            _webActive = true;
            _webDirty = false;
            UpdateWebEditorSurface();
            UpdateTextEditUi();
            if (!Automation.AutomationTools.SuppressFocus) web.Focus();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version == _openVersion) ShowStatus($"{editor.Name}를 띄우지 못해 보기 화면으로 열었어요: {ex.Message}");
            _webActive = false;
            UpdateWebEditorSurface();
            return false;
        }
        finally
        {
            if (version == _openVersion) _webLoading = false;
        }
    }

    /// <summary>이 탭의 편집기를 editor로 맞춘다. 다른 편집기가 있으면 닫고 새로 만든다.</summary>
    private WebEditorView UseWebEditor(WebEditor editor)
    {
        if (_web is { } current && current.Editor == editor) return current;
        if (_web is not null)
        {
            WebEditorSlot.Content = null;
            _web.Dispose();
        }
        var web = _web = new WebEditorView(editor);
        web.DirtyChanged += dirty =>
        {
            if (!_webActive || _webDirty == dirty) return;
            _webDirty = dirty;
            UpdateTextEditUi();
        };
        web.KeyPressed += (key, modifiers) => HandleWebEditorKey(key, modifiers);
        WebEditorSlot.Content = web.Element;
        return web;
    }

    /// <summary>
    /// 편집기로 열 문서를 쪽 보기용으로 읽는 동안 편집기를 먼저 띄워 둔다. 큰 문서일수록 읽는 데 오래 걸리므로 기다리는 시간이 준다.
    /// 엔진은 창이 화면에 있어야 준비를 시작하는데, 편집기 창은 WPF 화면 위에 겹쳐 그려지므로 여는 중 화면을 가리지 않게 한 점 크기로 띄운다.
    /// 이 탭에 아직 편집기가 없을 때만 한다. 띄우다 실패하면 ShowWebEditorAsync가 같은 실패를 받아 쪽 보기로 연다.
    /// </summary>
    private void StartWebEditorEarly(WebEditor editor)
    {
        if (_web is not null) return;
        var web = UseWebEditor(editor);
        SetWebEditorDot(true);
        WebEditorSlot.Visibility = Visibility.Visible;
        _ = web.StartAsync();
    }

    private void SetWebEditorDot(bool dot)
    {
        WebEditorSlot.Width = WebEditorSlot.Height = dot ? 1 : double.NaN;
        WebEditorSlot.HorizontalAlignment = dot ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        WebEditorSlot.VerticalAlignment = dot ? VerticalAlignment.Top : VerticalAlignment.Stretch;
    }

    /// <summary>편집기를 치운다. 다른 파일을 띄우기 직전에 부른다. 같은 탭에서 다시 쓰도록 화면은 남겨 둔다.</summary>
    private void ClearWebEditor()
    {
        _webActive = false;
        _webDirty = false;
        _webLoading = false;
        UpdateWebEditorSurface();
    }

    /// <summary>편집기와 쪽으로 그린 보기 가운데 무엇을 보일지 맞춘다. 도장을 넣는 동안에는 쪽 보기를 쓴다.</summary>
    private void UpdateWebEditorSurface()
    {
        var showEditor = _webActive && !StampMode;
        SetWebEditorDot(false);
        WebEditorSlot.Visibility = showEditor ? Visibility.Visible : Visibility.Collapsed;
        WebEditorSlot.Opacity = 1;
        PageHost.Visibility = showEditor ? Visibility.Collapsed : Visibility.Visible;
        if (!showEditor) PageHost.Opacity = 1;
        // 편집기로 열었던 문서는 아직 쪽을 그리지 않았으므로 쪽 보기로 바꿀 때 그린다.
        if (!showEditor && _kind == MediaKind.Document && Pages.Document != _document) _ = ShowPagesAsync();
    }

    /// <summary>편집기의 문서를 원래 형식으로 원래 파일에 저장한다. 저장했으면 true.</summary>
    private async Task<bool> SaveWebEditorAsync(string? target)
    {
        if (!_webActive || _web is null || _currentPath is not { } source) return false;
        var path = target ?? source;
        try
        {
            var bytes = await _web.ExportAsync(_web.Editor.FormatOf(path));
            if (source != _currentPath) return false;
            await Task.Run(() => AtomicFile.Write(path, stream => stream.Write(bytes)));
            await _web.NotifySavedAsync(path);
            _currentPath = path;
            _webDirty = false;
            UpdateTextEditUi();
            ShowStatus("저장했어요");
            // 인쇄·변환·도장이 저장한 내용을 쓰도록 쪽 보기도 새로 연다.
            await ReloadDocumentAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or TaskCanceledException)
        {
            AskDialog.Tell(Host, "저장하지 못했어요", ex.Message);
            return false;
        }
    }

    /// <summary>편집기를 보고 있을 때의 키. 처리했으면 true. 편집기 안에서 누른 키도 여기로 온다.</summary>
    private bool HandleWebEditorKey(Key key, ModifierKeys modifiers)
    {
        var control = modifiers.HasFlag(ModifierKeys.Control);
        switch (key)
        {
            case Key.S when control: SaveByKey(modifiers); return true;
            case Key.O when control: ShowOpenDialog(); return true;
            case Key.P when control: Print(); return true;
            case Key.PageUp when _kind == MediaKind.Model: Navigate(-1); return true;
            case Key.PageDown when _kind == MediaKind.Model: Navigate(1); return true;
            case Key.F11: RequestFullscreen(); return true;
            case Key.Escape when _fullscreen: RequestFullscreen(); return true;
            default: return Shell?.HandleShortcut(key, modifiers) == true;
        }
    }
}
