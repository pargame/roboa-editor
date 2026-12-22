using System.Windows.Documents;

namespace RoboaEditor.Core;

/// <summary>
/// 글자로만 된 문서(텍스트, 마크다운)를 고쳐 저장할 수 있는 형식. 문서를 그려 주는 플러그인이 이것도 구현하면 앱이 고치기 화면을 연다.
/// </summary>
public interface ITextDocumentFormat : IPlugin
{
    /// <summary>파일의 글을 통째로 읽는다. 백그라운드 스레드에서 불린다.</summary>
    TextDocument ReadText(string path);

    /// <summary>고친 글을 쓴다. 읽을 때의 인코딩과 줄 끝 모양을 지킨다.</summary>
    void WriteText(TextDocument document, string path);
}

/// <summary>고칠 글과, 다시 쓸 때 형식이 쓰려고 붙여 둔 것(인코딩, 줄 끝 모양). Format은 앱이 들여다보지 않고 그대로 돌려준다.</summary>
public sealed record TextDocument(string Text, object? Format = null);

/// <summary>
/// 고치는 글을 옆에 미리 보여 줄 수 있는 형식(마크다운). ITextDocumentFormat을 구현한 플러그인이 이것도 구현하면
/// 앱이 문서를 쪽 대신 이 미리보기로 이어서 보여 주고, 고치기 화면은 원문과 미리보기로 나눈다.
/// </summary>
public interface ITextPreviewFormat : IPlugin
{
    /// <summary>
    /// 글을 쪽으로 나누지 않은 한 장짜리 문서로 만든다. UI 스레드에서 불린다.
    /// folder는 그림처럼 상대 경로로 적힌 파일을 찾을 기준 폴더다.
    /// </summary>
    FlowDocument BuildPreview(string text, string folder);

    /// <summary>
    /// 고친 글로 미리보기를 고친다. previous는 이 형식이 앞서 만든 미리보기이고, 바뀐 곳만 바꿔 그것을 그대로 돌려주면
    /// 긴 문서도 칠 때마다 통째로 다시 그리지 않아도 된다. 새 문서를 돌려주면 앱이 그것으로 바꾼다.
    /// </summary>
    FlowDocument UpdatePreview(FlowDocument previous, string text, string folder) => BuildPreview(text, folder);
}

/// <summary>
/// 서식이 있는 문서(한글, Word)의 글을 문단 단위로 고쳐 저장할 수 있는 형식. 문단의 글자만 바꾸고 문단 수와 서식, 표·그림은 그대로 둔다.
/// </summary>
public interface IParagraphDocumentFormat : IPlugin
{
    /// <summary>문서의 문단들을 문서에 나오는 차례대로 읽는다(표 안의 문단 포함). 백그라운드 스레드에서 불린다.</summary>
    ParagraphDocument ReadParagraphs(string path);

    /// <summary>
    /// 고친 문단들을 쓴다. 문단 수는 읽었을 때와 같아야 하고, 글자가 달라진 문단만 바꾼다.
    /// 읽은 뒤에 파일이 다른 곳에서 바뀌었으면 InvalidDataException을 던진다.
    /// </summary>
    void WriteParagraphs(ParagraphDocument document, string path);
}

/// <summary>문단마다의 글과, 다시 쓸 때 형식이 쓰려고 붙여 둔 것. Format은 앱이 들여다보지 않고 그대로 돌려준다.</summary>
public sealed record ParagraphDocument(IReadOnlyList<string> Paragraphs, object? Format = null);
