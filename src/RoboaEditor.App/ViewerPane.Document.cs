using System.IO;
using System.Text.Json;
using RoboaEditor.App.Automation;
using RoboaEditor.Core;

namespace RoboaEditor.App;

// AI 연동(Automation/DocumentTools)이 이 탭의 문서를 읽고 고치고 저장하는 곳. 형식마다 사람이 고칠 때와 같은 길을 탄다:
// 표는 TableEditor, 텍스트·마크다운은 글 고치기 입력 상자, 한글·Word는 웹 편집기. 그래서 실행 취소와 저장 여부 표시도
// 사람이 고친 것과 똑같이 된다. 보던 탭은 건드리지 않고 편집본 탭(ViewerPane.Draft.cs)에서 고친다.
public partial class ViewerPane
{
    private static readonly TimeSpan WebRequestTimeout = TimeSpan.FromSeconds(60);

    private enum DocumentSurface { Table, Web, Text, Pages }

    /// <summary>지금 탭에서 읽고 고칠 수 있는 문서가 무엇인지. 없으면 이유를 알려 준다.</summary>
    /// <param name="reading">읽기만 할 때 true. 고칠 수 없는 문서(PDF)도 받는다.</param>
    private (DocumentSurface Surface, string Path) AutomationDocument(bool reading = false)
    {
        if (_pendingPath is not null || _webLoading) throw new EditException("아직 파일을 여는 중이에요. 잠시 뒤 다시 불러 주세요");
        if (_currentPath is not { } path || _kind == MediaKind.None) throw new EditException("이 탭에 열린 문서가 없어요. open_files로 먼저 열어 주세요");
        if (_kind == MediaKind.Table && _table is not null) return (DocumentSurface.Table, path);
        if (_kind == MediaKind.Document && _webActive && _web is not null) return (DocumentSurface.Web, path);
        if (_kind == MediaKind.Document && _textFormat is not null) return (DocumentSurface.Text, path);
        if (reading && _kind == MediaKind.Document && _document is IReadableDocument) return (DocumentSurface.Pages, path);
        throw new EditException(_kind == MediaKind.Document
            ? $"{Path.GetExtension(path)} 문서는 고칠 수 없어요. 한글(hwp·hwpx)·Word(docx)·마크다운·텍스트·CSV·엑셀만 돼요. PDF는 read_document로 읽고 screenshot으로 볼 수만 있어요"
            : _kind == MediaKind.Image ? "사진은 view_image로 보고 edit_image로 고쳐 주세요"
            : _kind == MediaKind.Model ? "3D 모델은 read_model로 읽고 view_model로 봐 주세요. 고칠 수는 없어요"
            : "동영상은 문서가 아니라서 읽거나 고칠 수 없어요");
    }

    internal async Task<string> ReadDocumentAsync(JsonElement args)
    {
        var (surface, path) = AutomationDocument(reading: true);
        var title = Path.GetFileName(path);
        switch (surface)
        {
            case DocumentSurface.Table:
                CommitTableInput();
                await FinishRecalculateAsync();
                return TableDocument.Read(_table!, _sheet, title, args);
            case DocumentSurface.Web:
                var result = await _web!.RequestAsync("read", args).WaitAsync(WebRequestTimeout);
                return DocumentTools.RenderRead(title, result, DocumentTools.Text(args, "find"));
            case DocumentSurface.Pages:
                var pages = (IReadableDocument)_document!;
                return await Task.Run(() => DocumentTools.ReadPages(pages, title, args), _closing.Token);
            default:
                var format = _textFormat!;
                var text = _textDocument is not null ? TextEditBox.Text : (await Task.Run(() => format.ReadText(path))).Text;
                return TextEdits.Read(text, title, args);
        }
    }

    internal async Task<string> EditDocumentAsync(JsonElement edits)
    {
        _ = AutomationDocument();
        // 틀린 모양은 어느 형식이든 여기서 먼저 걸러 낸다.
        _ = DocumentTools.Edits(edits).Count();
        return await EditAsync(pane => pane.ApplyEditsAsync(edits));
    }

    private async Task<string> ApplyEditsAsync(JsonElement edits)
    {
        var (surface, path) = AutomationDocument();
        switch (surface)
        {
            case DocumentSurface.Table:
            {
                CommitTableInput();
                var (notes, touched) = TableDocument.Edit(_table!, _sheet, edits);
                if (touched is not null) ShowSheet(touched);
                return DocumentTools.Done(notes, false, _draft);
            }
            case DocumentSurface.Web:
            {
                if (StampMode) throw new EditException("도장을 넣는 중에는 문서를 고칠 수 없어요. 도장 패널을 닫고 다시 불러 주세요");
                var web = _web!;
                var result = await web.RequestAsync("edit", edits).WaitAsync(WebRequestTimeout);
                if (_web == web && path == _currentPath && !_webDirty)
                {
                    _webDirty = true;
                    UpdateTextEditUi();
                }
                return DocumentTools.RenderEdit(result, _draft);
            }
            default:
            {
                if (_textDocument is null) await SetTextEditingAsync(true);
                if (_textDocument is null || path != _currentPath) throw new EditException($"글 고치기를 시작하지 못했어요. {StatusText.Text}".TrimEnd());
                var before = TextEditBox.Text;
                var plan = TextEdits.Build(before, edits);
                // 줄 수가 달라지는 고치기가 있으면 줄 번호가 밀린다.
                var moved = plan.Changes.Any(c => c.Text.Contains('\n') || before.AsSpan(c.Start, c.Length).Contains('\n'));
                // 뒤에서부터 바꿔 앞쪽 자리가 밀리지 않게 하고, 한 묶음으로 넣어 실행 취소 한 번에 되돌아가게 한다.
                TextEditBox.BeginChange();
                try
                {
                    for (var i = plan.Changes.Count - 1; i >= 0; i--)
                    {
                        TextEditBox.Select(plan.Changes[i].Start, plan.Changes[i].Length);
                        TextEditBox.SelectedText = plan.Changes[i].Text;
                    }
                    TextEditBox.Select(plan.Changes.Count > 0 ? plan.Changes[0].Start : 0, 0);
                }
                finally
                {
                    TextEditBox.EndChange();
                }
                if (_previewFormat is not null) RefreshTextPreview();
                return DocumentTools.Done(plan.Notes, moved, _draft);
            }
        }
    }

    internal async Task<string> SaveDocumentAsync()
    {
        var (_, path) = AutomationDocument();
        CommitTableInput();
        if (EditedFile?.IsDirty() != true) return "고친 내용이 없어서 저장하지 않았어요";
        // 붙여 넣은 탭은 원본이 없으므로 대화 상자 없이 문서 폴더에 저장한다.
        var saved = _temporary is not null && EditedFile is { } edits && TemporarySavePath(Path.GetExtension(path)) is { } target
            ? await SaveAsync(edits, target)
            : await SaveAsync(SaveTo.Original);
        // 다른 이름으로 저장했으면 파일이 바뀌어 있다.
        return saved ? $"저장했어요: {_currentPath ?? path}" : throw new EditException($"저장하지 않았어요. {StatusText.Text}".TrimEnd());
    }
}
