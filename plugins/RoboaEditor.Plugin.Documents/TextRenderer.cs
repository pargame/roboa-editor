using System.IO;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>일반 텍스트 파일을 A4 쪽으로 나눠 그리고, 글을 고쳐 저장할 수 있게 한다. 인코딩은 BOM, UTF-8, CP949 순서로 알아낸다.</summary>
public sealed class TextRenderer : IDocumentRenderer, ITextDocumentFormat
{
    public string Name => "텍스트 문서 읽기";

    public IReadOnlyCollection<string> Extensions { get; } = [".txt", ".toml"];

    public IDocument Open(string path)
    {
        var sections = MarkdownReader.ReadPlain(path);
        if (sections.Count == 0) throw new InvalidDataException("문서에 본문이 없어요");
        return new LaidOutDocument(sections);
    }

    public TextDocument ReadText(string path) => TextFile.Read(path);

    public void WriteText(TextDocument document, string path) => TextFile.Write(document, path);
}
