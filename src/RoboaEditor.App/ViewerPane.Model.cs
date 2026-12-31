using System.IO;
using System.Text.Json;
using System.Windows;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App;

/// <summary>
/// 3D 모델(STEP·3MF)을 여는 부분. 읽고 그리고 고르는 일은 모두 웹 화면(web/model-viewer)이 하고, 여기서는 파일을 넘기고 상태 줄을 맞춘다.
/// 보기만 하므로 저장·인쇄·도장은 없다.
/// </summary>
public partial class ViewerPane
{
    private int _modelParts;
    private string? _modelSize;

    private async Task OpenModelAsync(WebEditor viewer, string path)
    {
        var version = BeginOpen(path);
        using var busy = BusyOpening(path);
        try
        {
            if (!WebEditorView.IsAvailable) throw new InvalidOperationException("이 PC에 Microsoft Edge WebView2가 없어요");
            // 이 탭에 한글·Word 편집기가 있었으면 바꿔 띄운다. 못 열면 그 문서는 쪽 보기로 남는다.
            if (_web is not null && _web.Editor != viewer) ClearWebEditor();
            var web = UseWebEditor(viewer);
            // 웹 화면은 WPF 화면 위에 겹쳐 그려지므로, 다 읽을 때까지는 여는 중 화면을 가리지 않게 한 점 크기로 둔다.
            if (!_webActive)
            {
                SetWebEditorDot(true);
                WebEditorSlot.Visibility = Visibility.Visible;
            }
            var shown = await web.ShowAsync(path);
            if (version != _openVersion) return;

            _video?.Stop();
            ClearImageContent();
            ShowAsCurrent(path);
            _webActive = true;
            _modelParts = shown.GetProperty("parts").GetInt32();
            _modelSize = null;
            SetKind(MediaKind.Model);
            UpdateWebEditorSurface();
            DescribeModel(path);
            if (!AutomationTools.SuppressFocus && !_keepFocusAway) web.Focus();
            // 구조가 먼저 뜨고 형상은 읽는 대로 채워진다. 크기는 다 읽은 뒤에 안다.
            _modelSize = await web.FinishAsync();
            if (version == _openVersion) DescribeModel(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version != _openVersion) return;
            if (!_webActive) UpdateWebEditorSurface();
            FailOpen($"3D 모델을 열지 못했어요: {ex.Message}");
        }
    }

    internal async Task<AutomationResult> ReadModelAsync(JsonElement args) =>
        AutomationResult.Ok((await AskModelAsync("read", args)).GetString()!);

    internal async Task<AutomationResult> ViewModelAsync(JsonElement args)
    {
        var shown = await AskModelAsync("look", args);
        return new AutomationResult(shown.GetProperty("text").GetString()!, [shown.GetProperty("image").GetString()!]);
    }

    private Task<JsonElement> AskModelAsync(string method, JsonElement args)
    {
        if (_pendingPath is not null || _webLoading) throw new EditException("아직 파일을 여는 중이에요. 잠시 뒤 다시 불러 주세요");
        if (_kind != MediaKind.Model || !_webActive || _web is not { } web) throw new EditException("보이는 탭이 3D 모델이 아니에요. open_files로 STEP이나 3MF 파일을 먼저 열어 주세요");
        return web.RequestAsync(method, args).WaitAsync(WebRequestTimeout);
    }

    private void DescribeModel(string path) =>
        SetDefaultStatus(DescribeFile(path, _modelParts > 1 ? $"부품 {_modelParts:N0}개" : null, _modelSize));
}
