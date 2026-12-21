using System.IO;
using RoboaEditor.Core;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// 예전 한글 문서(.hwp)를 HWPX로 바꾼다. 바꾸는 일은 공개 HWP 엔진 rhwp(MIT 라이선스)의 명령줄 도구가 하고,
/// 이 도구는 앱에 넣지 않고 처음 필요할 때 한 번 내려받는다(<see cref="RhwpTool"/>).
/// </summary>
public sealed class HwpxConverter : IDocumentConverter
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);

    public string Name => "한글 문서 HWPX로 바꾸기 (rhwp)";

    public IReadOnlyCollection<string> Extensions { get; } = [".hwp"];

    public string TargetExtension => ".hwpx";

    public string TargetName => "한글 문서(HWPX)";

    public async Task ConvertAsync(string source, string output, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        // 도구를 받는 데가 대부분의 시간이라 진행률은 받는 비율로 알린다.
        var tool = await RhwpTool.EnsureAsync(progress, cancellationToken);
        var temp = Path.Combine(Path.GetTempPath(), $"roboa-editor-{Guid.NewGuid():N}.hwpx");
        try
        {
            // --verify: 바꾼 파일을 다시 읽어 원본과 내용이 다르면 실패로 끝난다(종료 코드 3).
            var (exit, error) = await RhwpTool.RunAsync(tool, ["export-hwpx", source, temp, "--verify", "--json"], RunTimeout, cancellationToken);
            if (exit != 0 || !File.Exists(temp))
                throw new InvalidDataException(exit == 3 ? "바꾼 결과가 원본과 달라서 저장하지 않았어요" : error);
            AtomicFile.Write(output, stream =>
            {
                using var converted = File.OpenRead(temp);
                converted.CopyTo(stream);
            });
            progress?.Report(1);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
