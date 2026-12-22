using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RoboaEditor.App.Photo;

/// <summary>
/// 고치는 중인 사진 한 장과 그 실행 취소 기록. 사람이 고친 것과 AI가 고친 것이 같은 기록에 쌓인다.
/// 화면 스레드에서 쓰고, 픽셀을 고치는 일만 뒤에서 한다.
/// </summary>
internal sealed class PhotoEditor(BitmapSource original)
{
    // 기록은 사진을 통째로 들고 있으므로 이만큼을 넘으면 오래된 것부터 버린다.
    private const long HistoryBytes = 800L << 20;
    private const int HistoryMinimum = 3;

    // Layout은 자리나 크기를 바꿀 때마다 새로 매기는 번호다. 번호가 같으면 사진에서 짚어 둔 자리가 그대로 맞는다.
    private sealed record Version(BitmapSource Image, int Layout);

    private readonly List<Version> _undo = [];
    private readonly List<Version> _redo = [];
    private readonly SemaphoreSlim _turn = new(1, 1);
    private Version _now = new(original, 0);
    private int _layouts;
    private BitmapSource _saved = original;

    public BitmapSource Original { get; } = original;
    public BitmapSource Current => _now.Image;
    public int Layout => _now.Layout;
    public bool IsDirty => Current != _saved;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public event Action? Changed;

    /// <summary>고치기들을 차례로 적용하고 무엇을 했는지 돌려준다. 하나라도 안 되면 아무것도 바꾸지 않고, 실행 취소는 한 번에 된다.</summary>
    public async Task<IReadOnlyList<string>> ApplyAsync(IReadOnlyList<PhotoStep> steps)
    {
        await _turn.WaitAsync();
        try
        {
            var before = _now;
            var after = await RunAsync(() => steps.Aggregate(Pixels.From(before.Image), (image, step) => step.Apply(image)).ToBitmap());
            _undo.Add(before);
            _redo.Clear();
            Trim();
            Show(new Version(after, steps.Any(s => s.Moves) ? ++_layouts : before.Layout));
            return steps.Select(s => s.Note).ToList();
        }
        finally
        {
            _turn.Release();
        }
    }

    public bool Undo() => Step(_undo, _redo);

    public bool Redo() => Step(_redo, _undo);

    /// <summary>처음 연 사진으로 되돌린다. 이것도 실행 취소할 수 있다.</summary>
    public bool Reset()
    {
        if (Current == Original) return false;
        _undo.Add(_now);
        _redo.Clear();
        Show(new Version(Original, 0));
        return true;
    }

    /// <summary>saved가 파일에 저장되었다고 적는다. 저장하는 사이에 더 고쳤으면 그것은 저장하지 않은 것으로 남는다.</summary>
    public void MarkSaved(BitmapSource saved)
    {
        _saved = saved;
        Changed?.Invoke();
    }

    private bool Step(List<Version> from, List<Version> to)
    {
        // 뒤에서 고치는 중이면 그것이 끝난 다음 모습이 무엇인지 아직 모른다.
        if (from.Count == 0 || _turn.CurrentCount == 0) return false;
        to.Add(_now);
        var next = from[^1];
        from.RemoveAt(from.Count - 1);
        Show(next);
        return true;
    }

    private void Show(Version version)
    {
        _now = version;
        Changed?.Invoke();
    }

    private void Trim()
    {
        static long Size(Version version) => version.Image.PixelWidth * (long)version.Image.PixelHeight * 4;
        while (_undo.Count > HistoryMinimum && _undo.Sum(Size) > HistoryBytes) _undo.RemoveAt(0);
    }

    /// <summary>글씨와 도형을 그리는 WPF는 STA 스레드가 있어야 하므로, 화면을 멈추지 않게 따로 하나 만들어 돌린다.</summary>
    public static Task<T> RunAsync<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(work());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true, Name = "사진 편집" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}

/// <summary>고친 사진을 파일로 저장한다.</summary>
internal static class PhotoFile
{
    /// <summary>저장할 수 있는 형식. HEIC·WebP처럼 여기 없는 형식으로 연 사진은 다른 형식의 새 파일로 저장한다.</summary>
    public static readonly string[] Writable = [".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff"];

    public static bool CanWrite(string path) => Writable.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>투명한 곳을 담을 수 있는 형식인지.</summary>
    public static bool KeepsClear(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".tif" or ".tiff";

    /// <summary>원본 옆에 저장할 새 이름. 원본 형식으로 쓸 수 없거나 투명한 곳이 사라지게 되면 투명한 곳이 있을 때 PNG, 없으면 JPG로 한다.</summary>
    public static string SuggestPath(string source, BitmapSource image)
    {
        var extension = CanWrite(source) ? Path.GetExtension(source) : "";
        var clear = new Lazy<bool>(() => Pixels.From(image).HasTransparency());
        if (extension == "" || (!KeepsClear(extension) && clear.Value)) extension = clear.Value ? ".png" : ".jpg";
        return ImageFiles.UniquePath(Path.Combine(Path.GetDirectoryName(source)!, $"{Path.GetFileNameWithoutExtension(source)}-편집{extension}"));
    }

    /// <summary>
    /// 사진을 저장한다. 다 쓴 다음에 바꿔 끼우므로 도중에 실패해도 있던 파일이 깨지지 않는다.
    /// JPG끼리면 찍은 날짜·위치 같은 정보를 source에서 옮기고, 방향은 이미 바로 세워 두었으므로 그대로 보라고 적는다.
    /// </summary>
    public static void Save(BitmapSource image, string path, string source, int quality = ImageFiles.JpegQuality)
    {
        BitmapEncoder encoder = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) },
            ".png" => new PngBitmapEncoder(),
            ".bmp" => new BmpBitmapEncoder(),
            ".tif" or ".tiff" => new TiffBitmapEncoder { Compression = TiffCompressOption.Zip },
            var other => throw new NotSupportedException($"{other} 형식으로는 저장할 수 없어요. jpg, png, bmp, tif로 저장해 주세요"),
        };
        var opaque = encoder is JpegBitmapEncoder or BmpBitmapEncoder;
        encoder.Frames.Add(BitmapFrame.Create(opaque ? ImageFiles.FlattenOnWhite(image) : image, null, encoder is JpegBitmapEncoder ? Metadata(source) : null, null));
        var draft = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = File.Create(draft)) encoder.Save(stream);
            File.Move(draft, path, true);
        }
        finally
        {
            if (File.Exists(draft)) File.Delete(draft);
        }
    }

    private static BitmapMetadata? Metadata(string source)
    {
        if (!Path.GetExtension(source).StartsWith(".jp", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using var stream = File.OpenRead(source);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            if ((frame.Metadata as BitmapMetadata)?.Clone() is not { } metadata) return null;
            if (metadata.ContainsQuery("System.Photo.Orientation")) metadata.SetQuery("System.Photo.Orientation", (ushort)1);
            return metadata;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException
                                       or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // 정보를 읽지 못하는 사진도 그림은 저장한다.
            return null;
        }
    }
}
