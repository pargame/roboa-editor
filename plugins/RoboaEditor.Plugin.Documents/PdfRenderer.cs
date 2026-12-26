using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using RoboaEditor.Core;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace RoboaEditor.Plugin.Documents;

/// <summary>
/// Windows에 들어 있는 PDF 엔진(Windows.Data.Pdf)으로 PDF를 쪽마다 그린다. Illustrator 파일(.ai)도 저장할 때 "PDF 호환 파일 만들기"를
/// 켜 두면(기본값) 안이 PDF라서 같은 엔진으로 연다.
/// </summary>
public sealed class PdfRenderer : IDocumentRenderer
{
    public string Name => "Windows PDF 엔진";

    public IReadOnlyCollection<string> Extensions { get; } = [".pdf", ".ai"];

    public IDocument Open(string path)
    {
        if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) && !HoldsPdf(path))
            throw new InvalidDataException("PDF 내용 없이 저장된 Illustrator 파일이에요. Illustrator에서 \"PDF 호환 파일 만들기\"를 켜고 다시 저장하면 열 수 있어요");
        return PdfPages.Open(path);
    }

    // PDF 표시는 맨 앞이 아니라 앞부분 어딘가에 있어도 된다.
    private static bool HoldsPdf(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[1024];
        var read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return head.AsSpan(0, read).IndexOf("%PDF-"u8) >= 0;
    }
}

/// <summary>PDF를 Windows PDF 엔진으로 열어 쪽마다 그린다.</summary>
internal sealed class PdfPages(PdfDocument pdf) : IReadableDocument
{
    // 글자를 알아볼 때 그리는 크기(긴 변, 픽셀). 이보다 작으면 작은 글씨를 자주 틀린다.
    private const double ReadingPixels = 3000;

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<int, string> _texts = new();
    private readonly Lazy<OcrEngine> _reader = new(() =>
        OcrEngine.TryCreateFromLanguage(new Language("ko")) ?? OcrEngine.TryCreateFromUserProfileLanguages()
        ?? throw new InvalidOperationException("이 PC의 Windows에 글자 인식 기능이 없어요. Windows 설정의 언어에서 한국어를 추가하면 돼요"));

    public static PdfPages Open(string path) => Load(() =>
    {
        var file = StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask().GetAwaiter().GetResult();
        return PdfDocument.LoadFromFileAsync(file).AsTask().GetAwaiter().GetResult();
    });

    /// <summary>메모리에 있는 PDF를 연다. 파일을 쥐고 있지 않으므로 읽은 파일은 바로 지워도 된다.</summary>
    public static PdfPages Open(byte[] data) => Load(() =>
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(data);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            writer.FlushAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }
        return PdfDocument.LoadFromStreamAsync(stream).AsTask().GetAwaiter().GetResult();
    });

    private static PdfPages Load(Func<PdfDocument> load)
    {
        try
        {
            return new PdfPages(load());
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8007052B))
        {
            throw new InvalidOperationException("암호가 걸린 PDF는 열 수 없어요", ex);
        }
    }

    public int PageCount => (int)pdf.PageCount;

    public Size GetPageSize(int index)
    {
        lock (_gate)
        {
            using var page = pdf.GetPage((uint)index);
            return new Size(page.Size.Width, page.Size.Height);
        }
    }

    // Windows PDF 엔진은 그림만 주고 글은 주지 않아, 그린 쪽을 Windows 글자 인식으로 읽는다.
    public string ReadPage(int index) => _texts.GetOrAdd(index, i =>
    {
        var size = GetPageSize(i);
        using var stream = Render(i, Math.Min(ReadingPixels, OcrEngine.MaxImageDimension) / Math.Max(size.Width, size.Height));
        var decoder = global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
        using var bitmap = decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask().GetAwaiter().GetResult();
        return string.Join('\n', _reader.Value.RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult().Lines.Select(line => line.Text));
    });

    public BitmapSource RenderPage(int index, double scale)
    {
        using var stream = Render(index, scale);
        var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(stream.AsStream(), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        frame.Freeze();
        return frame;
    }

    private InMemoryRandomAccessStream Render(int index, double scale)
    {
        var stream = new InMemoryRandomAccessStream();
        lock (_gate)
        {
            using var page = pdf.GetPage((uint)index);
            var options = new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
                DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale)),
                BackgroundColor = global::Windows.UI.Color.FromArgb(255, 255, 255, 255),
            };
            page.RenderToStreamAsync(stream, options).AsTask().GetAwaiter().GetResult();
        }
        stream.Seek(0);
        return stream;
    }

    public void Dispose()
    {
    }
}
