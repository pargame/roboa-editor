using System.ComponentModel;
using System.IO;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// 한글 문서(HWP 5.0, HWPX)를 쪽으로 나눠 그린다. 받아 둔 rhwp가 있으면 rhwp가 한글처럼 쪽을 나눠 그린 PDF를 보여 주고,
/// 없거나 실패하면 문서를 직접 읽어 WPF로 쪽을 나눈다. 직접 그릴 때는 수식·도형을 빼고 쪽 경계와 글꼴이 원본과 다를 수 있으며,
/// 그동안 rhwp를 백그라운드에서 받아 두어 다음에 열 때부터 쓴다.
/// </summary>
public sealed class HwpRenderer : IDocumentRenderer
{
    private static readonly TimeSpan RhwpTimeout = TimeSpan.FromMinutes(1);

    public string Name => "한글 문서 읽기";

    public IReadOnlyCollection<string> Extensions { get; } = [".hwp", ".hwpx"];

    /// <summary>false면 rhwp를 쓰지도 받지도 않고 직접 그린다.</summary>
    public bool UseRhwp { get; init; } = true;

    public IDocument Open(string path)
    {
        if (UseRhwp)
        {
            if (RhwpTool.ReadyExe is { } tool && RenderWithRhwp(tool, path) is { } pdf) return PdfPages.Open(pdf);
            RhwpTool.Prepare();
        }
        var sections = Path.GetExtension(path).Equals(".hwpx", StringComparison.OrdinalIgnoreCase)
            ? HwpxReader.Read(path)
            : HwpReader.Read(path);
        if (sections.Count == 0) throw new InvalidDataException("문서에 본문이 없어요");
        return new LaidOutDocument(sections);
    }

    /// <summary>rhwp로 문서 전체를 PDF로 그려 그 내용을 돌려준다. 그리지 못하면 null.</summary>
    private static byte[]? RenderWithRhwp(string tool, string path)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"roboa-editor-{Guid.NewGuid():N}.pdf");
        try
        {
            var (exit, _) = RhwpTool.RunAsync(tool, ["export-pdf", path, "-o", temp, "--backend", "direct", "--json"], RhwpTimeout, CancellationToken.None)
                .GetAwaiter().GetResult();
            return exit == 0 && File.Exists(temp) ? File.ReadAllBytes(temp) : null;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or Win32Exception)
        {
            return null;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
