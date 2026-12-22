using System.IO;
using System.Windows;

namespace RoboaEditor.App;

/// <summary>
/// 3D 모델(STEP)을 여는 부분. 읽고 그리고 고르는 일은 모두 웹 화면(web/model-viewer)이 하고, 여기서는 파일을 넘기고 상태 줄을 맞춘다.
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
            if (!Automation.AutomationTools.SuppressFocus) web.Focus();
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

    private void DescribeModel(string path) =>
        SetDefaultStatus(DescribeFile(path, _modelParts > 1 ? $"부품 {_modelParts:N0}개" : null, _modelSize));
}
