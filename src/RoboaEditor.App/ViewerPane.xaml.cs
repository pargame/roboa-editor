using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 파일 하나를 보여 주는 화면. 창(MainWindow)의 탭 하나가 이것 하나이고, 열어 둔 파일의 상태는 모두 여기에 있다.
/// </summary>
public partial class ViewerPane : UserControl
{
    private enum MediaKind { None, Video, Image, Document, Table, Model }

    private const string PlayGlyph = "";
    private const string PauseGlyph = "";
    private const string MuteGlyph = "";
    private static readonly string[] VolumeGlyphs = ["", "", "", ""];
    private static readonly double[] SpeedPresets = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];
    private const double DocumentMargin = 16;
    // PDF 쪽을 사진으로 저장할 때의 배율(1/96인치 기준이라 2배면 192dpi).
    private const double PageExportScale = 2;
    private const int PageExportMaxPixels = 8000;

    private readonly PluginHost _plugins;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _animationTimer;
    private readonly DispatcherTimer _resizeTimer;
    private readonly CancellationTokenSource _closing = new();
    private IVideoBackend? _video;
    private MediaKind _kind = MediaKind.None;
    private string? _currentPath;
    // 여는 중이라 아직 화면에 뜨지 않은 파일. 다 열리면 _currentPath가 되고, 못 열면 버린다.
    // 이전·다음 화살표는 이 파일 기준으로 바로 맞추고, 저장 같은 일은 화면에 떠 있는 _currentPath에 한다.
    private string? _pendingPath;
    private string _defaultStatus = "";
    private int _openVersion;
    private bool _seekDragging;
    private bool _updatingSeek;
    private double _speed = 1.0;
    private bool _muted;
    private bool _fullscreen;
    private bool _released;
    // 만들 때 받았지만 아직 열기 시작하지 않은 파일(OpenInitial).
    private string? _initialPath;
    private bool _shown;
    private IReadOnlyList<AnimationFrame>? _frames;
    private int _frameIndex;
    private IDocument? _document;
    private int _page;
    private int _renderVersion;
    private bool _converting;

    /// <summary>탭에 보일 이름(고친 표는 뒤에 *가 붙는다)이나 열린 파일이 바뀌면 알린다.</summary>
    public event EventHandler? HeaderChanged;

    /// <summary>탭에 보일 이름. 연 파일이 없으면 null.</summary>
    public string? Header => _draft && _header is not null ? DraftMark + _header : _header;

    private string? _header;

    /// <summary>열었거나 여는 중인 파일.</summary>
    public string? FilePath => _pendingPath ?? _initialPath ?? (_kind == MediaKind.None ? null : _currentPath);

    /// <summary>아무것도 열지 않아서, 파일을 열 때 새 탭을 만들지 않고 이 탭에 열어도 되는지.</summary>
    public bool IsEmpty => FilePath is null;

    private MainWindow? Shell => Window.GetWindow(this) as MainWindow;
    private Window Host => Window.GetWindow(this) ?? Application.Current.MainWindow!;

    /// <param name="plugins">이 탭만 쓰는 플러그인 묶음(PluginHost.Fork). 탭을 닫을 때 함께 정리한다.</param>
    public ViewerPane(PluginHost plugins, string? initialPath)
    {
        Themes.EnsureApplied();
        InitializeComponent();
        SetUpMenuBar();
        SetUpPhoto();
        SetUpTableView();
        SetUpZoom();
        _plugins = plugins;

        foreach (var backend in plugins.VideoBackends)
        {
            backend.Volume = VolumeBar.Value;
            backend.Failed += (_, message) => Dispatcher.BeginInvoke(() => ShowStatus(message));
            backend.Clicked += (_, _) => Dispatcher.BeginInvoke(TakeKeyboardFocus);
            backend.Wheel += (_, delta) => Dispatcher.BeginInvoke(() => ChangeVolume(delta * 5));
        }

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _uiTimer.Tick += (_, _) => RefreshVideoUi();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer.Stop();
            StatusText.Text = _busyText ?? _defaultStatus;
        };

        _animationTimer = new DispatcherTimer();
        _animationTimer.Tick += (_, _) => ShowNextFrame();

        // 창 크기를 바꾸는 동안에는 기다렸다가, 멈추면 지금 크기에 맞춰 쪽을 다시 그린다.
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            _ = RenderPageAsync();
        };

        SeekBar.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _seekDragging = true));
        SeekBar.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            _seekDragging = false;
            _video?.Seek(SeekBar.Value, relative: false);
        }));
        SeekBar.ValueChanged += (_, e) =>
        {
            if (_seekDragging) PositionText.Text = FormatTime(e.NewValue);
            else if (!_updatingSeek) _video?.Seek(e.NewValue, relative: false);
        };
        VolumeBar.ValueChanged += (_, e) =>
        {
            foreach (var backend in _plugins.VideoBackends) backend.Volume = e.NewValue;
            UpdateVolumeGlyph();
        };
        UpdateVolumeGlyph();

        PluginInfo.Text = DescribePlugins();
        SetKind(MediaKind.None);

        if (initialPath is not null)
        {
            _initialPath = initialPath;
            _header = Path.GetFileName(initialPath);
            Loaded += (_, _) => OpenInitial();
        }
    }

    private string DescribePlugins()
    {
        var lines = new List<string>();
        lines.Add(_plugins.Plugins.Count == 0
            ? "불러온 플러그인이 없어요"
            : "플러그인: " + string.Join(", ", _plugins.Plugins.Select(p => p.Name)));
        lines.AddRange(_plugins.Failures.Select(f => "불러오지 못함 — " + f));
        return string.Join("\n", lines);
    }

    /// <summary>이 탭에 파일을 연다. 열려 있던 파일은 이 파일로 바뀐다.</summary>
    public void OpenFile(string path) => _ = OpenAsync(path);

    private Task OpenAsync(string path)
    {
        if (!File.Exists(path))
        {
            ShowStatus("파일을 찾을 수 없어요");
            return Task.CompletedTask;
        }
        // 명령줄로 받은 경로는 상대 경로이거나 /로 적혀 있을 수 있다. 같은 폴더의 파일 목록과 견줄 수 있게 맞춰 둔다.
        path = Path.GetFullPath(path);
        if (ConfirmLeave(() => OpenFile(path)) is var leave && leave != Leave.Go)
        {
            if (leave == Leave.Stay) MainWindow.KeepAllEdits();
            return Task.CompletedTask;
        }
        if (OpenerOf(path) is not (not MediaKind.None, { } open))
        {
            ShowStatus($"{Path.GetExtension(path)} 파일을 열 수 있는 플러그인이 없어요");
            OfferUpdateFor(path);
            return Task.CompletedTask;
        }
        // 붙여 넣은 탭에서 다른 파일로 넘어가면 임시 파일은 더 쓰지 않는다.
        if (_temporary is not null && !string.Equals(_temporary, path, StringComparison.OrdinalIgnoreCase))
        {
            PastedFiles.Delete(_temporary);
            _temporary = null;
        }
        return open(path);
    }

    /// <summary>파일의 종류와 여는 방법. 같은 확장자를 여럿이 맡으면 동영상 엔진, 사진 디코더, 문서 엔진, 표, 3D 모델 순서로 고른다. 열 수 없는 파일이면 None이다.</summary>
    private (MediaKind Kind, Func<string, Task>? Open) OpenerOf(string path)
    {
        var extension = Path.GetExtension(path);
        if (_plugins.FindVideo(extension) is { } video)
            return (MediaKind.Video, file =>
            {
                OpenVideo(video, file);
                return Task.CompletedTask;
            });
        if (_plugins.FindImage(extension) is { } image) return (MediaKind.Image, file => OpenImageAsync(image, file));
        if (_plugins.FindDocument(extension) is { } document) return (MediaKind.Document, file => OpenDocumentAsync(document, file));
        if (_plugins.FindTable(extension) is { } table) return (MediaKind.Table, file => OpenTableAsync(table, file));
        if (WebEditor.FindViewer(extension) is { } viewer) return (MediaKind.Model, file => OpenModelAsync(viewer, file));
        return (MediaKind.None, null);
    }

    /// <summary>파일을 열기 시작한다. 이전·다음 화살표를 이 파일 기준으로 바로 맞추고, 이번 열기의 번호를 돌려준다.</summary>
    private int BeginOpen(string path)
    {
        _pendingPath = path;
        UpdateNavigationButtons();
        // 여는 동안에도 탭에 이름이 보이고, 같은 파일을 또 열라고 하면 이 탭을 찾을 수 있게 한다.
        if (_kind == MediaKind.None) SetHeader(Path.GetFileName(path));
        else HeaderChanged?.Invoke(this, EventArgs.Empty);
        return ++_openVersion;
    }

    /// <summary>다 열린 파일을 지금 보는 파일로 삼는다. 화면을 바꾸기 직전에 부른다.</summary>
    private void ShowAsCurrent(string path)
    {
        KeepEdits();
        _pendingPath = null;
        _currentPath = path;
    }

    /// <summary>
    /// 만들 때 받은 파일을 연다. 화면에 붙었고 이 탭이 보일 때 한 번만 연다. 여러 파일을 한꺼번에 탭으로 열면 보이는 탭만 바로 열고
    /// 나머지는 그 탭을 처음 볼 때 열어서, 가려진 탭의 동영상이 소리를 내거나 큰 파일들이 한꺼번에 메모리를 차지하지 않는다.
    /// </summary>
    private void OpenInitial()
    {
        if (_initialPath is not { } path || !_shown || !IsLoaded) return;
        _initialPath = null;
        OpenFile(path);
        if (IsEmpty) SetHeader(null);
    }

    private void SetHeader(string? header)
    {
        _header = header;
        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>열지 못했다고 알리고, 화살표를 화면에 떠 있는 파일 기준으로 되돌린다.</summary>
    private void FailOpen(string message)
    {
        KeepEdits();
        _pendingPath = null;
        UpdateNavigationButtons();
        if (_kind == MediaKind.None) SetHeader(null);
        else HeaderChanged?.Invoke(this, EventArgs.Empty);
        ShowStatus(message);
    }

    private void OpenVideo(IVideoBackend backend, string path)
    {
        _openVersion++;
        if (_video is not null && _video != backend) _video.Stop();
        _video = backend;
        if (VideoSlot.Content != backend.View) VideoSlot.Content = backend.View;
        backend.Speed = _speed;
        backend.IsMuted = _muted;

        ClearImageContent();
        ShowAsCurrent(path);
        SetKind(MediaKind.Video);
        backend.Open(path);
        SetDefaultStatus(DescribeFile(path));
    }

    private static string DescribeFile(string path, params string?[] extras)
    {
        var parts = new List<string> { Path.GetExtension(path).TrimStart('.').ToUpperInvariant() };
        parts.AddRange(extras.OfType<string>());
        var bytes = new FileInfo(path).Length;
        parts.Add(bytes >= 1 << 20 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB");
        return string.Join("  ·  ", parts);
    }

    private async Task OpenImageAsync(IImageDecoder decoder, string path)
    {
        var version = BeginOpen(path);
        var wasEmpty = _kind == MediaKind.None;
        using var busy = BusyOpening(path);
        try
        {
            var (image, frames) = await Task.Run<(ImageSource, IReadOnlyList<AnimationFrame>?)>(() =>
            {
                var animation = (decoder as IAnimatedImageDecoder)?.DecodeAnimation(path);
                return animation is { Count: > 1 } ? (animation[0].Image, animation) : (decoder.Decode(path), null);
            });
            if (version != _openVersion) return;

            _video?.Stop();
            ClearImageContent();
            ShowAsCurrent(path);
            ImageView.Source = image;
            SetKind(MediaKind.Image);
            if (frames is not null && !StampMode) StartAnimation(frames);
            else if (frames is not null) _frames = frames;
            ContinuePhotoMode();
            RefreshPins();
            var size = image is BitmapSource bitmap ? $"{bitmap.PixelWidth} × {bitmap.PixelHeight}" : null;
            SetDefaultStatus(DescribeFile(path, size, frames is null ? null : $"{frames.Count}장면"));
            if (wasEmpty) Motion.FadeIn(PageHost);
        }
        catch (Exception ex)
        {
            if (version == _openVersion) FailOpen($"사진을 열지 못했어요: {ex.Message}");
        }
    }

    private void StartAnimation(IReadOnlyList<AnimationFrame> frames)
    {
        _frames = frames;
        _frameIndex = 0;
        _animationTimer.Interval = frames[0].Delay;
        _animationTimer.Start();
    }

    private void ShowNextFrame()
    {
        if (_frames is not { } frames) return;
        _frameIndex = (_frameIndex + 1) % frames.Count;
        ImageView.Source = frames[_frameIndex].Image;
        _animationTimer.Interval = frames[_frameIndex].Delay;
    }

    /// <summary>사진·문서 화면을 비운다. 다른 파일을 띄우기 직전에 부른다.</summary>
    private void ClearImageContent()
    {
        _animationTimer.Stop();
        _frames = null;
        _document?.Dispose();
        _document = null;
        _renderVersion++;
        ClearPhoto();
        ClearZoom();
        ImageView.Source = null;
        ImageView.Width = ImageView.Height = double.NaN;
        ClearTable();
        ClearStamps();
        ClearTextEdit();
        ClearWebEditor();
        _textFormat = null;
        _paragraphFormat = null;
        _previewFormat = null;
        _readingText = null;
    }

    private async Task OpenDocumentAsync(IDocumentRenderer renderer, string path)
    {
        var version = BeginOpen(path);
        var wasEmpty = _kind == MediaKind.None;
        using var busy = BusyOpening(path);
        try
        {
            var parsing = Task.Run(() => renderer.Open(path));
            var editor = WebEditor.Find(path);
            if (editor is not null) StartWebEditorEarly(editor);
            var document = await parsing;
            var readingText = await ReadForReadingAsync(path);
            if (version != _openVersion)
            {
                document.Dispose();
                return;
            }

            _video?.Stop();
            ClearImageContent();
            ShowAsCurrent(path);
            _document = document;
            _page = 0;
            _textFormat = _plugins.FindText(Path.GetExtension(path));
            _paragraphFormat = _plugins.FindParagraphs(Path.GetExtension(path));
            _previewFormat = _plugins.FindPreview(Path.GetExtension(path));
            _readingText = readingText;
            SetKind(MediaKind.Document);
            SetDefaultStatus(DescribeDocument(path));
            // 편집기가 있는 형식은 편집기로 보여 준다. 다 열릴 때까지 여는 중 화면이 그대로 덮고 있다.
            if (editor is not null && await ShowWebEditorAsync(editor, path, version)) return;
            // 첫 쪽이 그려진 뒤에 나타나게 한다.
            FrameworkElement surface = Reading ? TextEditHost : PageHost;
            if (wasEmpty) surface.Opacity = 0;
            await RenderPageAsync();
            if (wasEmpty) Motion.FadeIn(surface);
        }
        catch (Exception ex)
        {
            if (version == _openVersion) FailOpen($"문서를 열지 못했어요: {ex.Message}");
        }
    }

    /// <summary>지금 쪽을 화면 크기와 DPI, 확대한 배율에 맞춰 그려서 또렷하게 보이게 한다.</summary>
    private async Task RenderPageAsync()
    {
        if (_document is not { } document || Stage.ActualWidth < 1 || Stage.ActualHeight < 1) return;
        var page = _page;
        var version = ++_renderVersion;
        UpdatePageUi();
        try
        {
            var size = await Task.Run(() => document.GetPageSize(page));
            var fit = Math.Max(0.05, Math.Min((Stage.ActualWidth - 2 * DocumentMargin) / size.Width,
                (Stage.ActualHeight - 2 * DocumentMargin) / size.Height));
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var scale = PageRenderScale(size, fit, dpi);
            var image = await Task.Run(() => document.RenderPage(page, scale));
            if (version != _renderVersion) return;
            ImageView.Width = size.Width * fit;
            ImageView.Height = size.Height * fit;
            ImageView.Source = image;
            // 쪽 크기가 같으면 도장 층의 크기 변경 알림이 오지 않으므로 직접 다시 그린다.
            await Dispatcher.InvokeAsync(() =>
            {
                RefreshStamps();
                SettleStage();
            }, DispatcherPriority.Loaded);
        }
        catch (Exception ex)
        {
            if (version == _renderVersion) ShowStatus($"쪽을 그리지 못했어요: {ex.Message}");
        }
    }

    private void GoToPage(int page)
    {
        if (_document is null) return;
        page = Math.Clamp(page, 0, _document.PageCount - 1);
        if (Reading)
        {
            ReadPage(page);
            return;
        }
        if (page == _page) return;
        _page = page;
        _ = RenderPageAsync();
    }

    private void UpdatePageUi()
    {
        var count = _document?.PageCount ?? 0;
        PageText.Text = count == 0 ? "" : $"{_page + 1} / {count}";
        PrevPageButton.IsEnabled = _page > 0;
        NextPageButton.IsEnabled = _page < count - 1;
    }

    private void SetKind(MediaKind kind)
    {
        _kind = kind;
        // 재생 위치는 동영상을 볼 때만 바뀐다.
        _uiTimer.IsEnabled = kind == MediaKind.Video;
        // 구간은 그 파일에 대한 것이므로 다른 파일을 띄우면 닫는다.
        if (ClipMode) ShowClipPanel(false);
        if (kind != MediaKind.Image) ShowPhotoPanel(false);
        RefreshPins();
        if (kind is not (MediaKind.Document or MediaKind.Model) && _webActive) ClearWebEditor();
        VideoSlot.Visibility = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        ImageView.Visibility = kind is MediaKind.Image or MediaKind.Document ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Visibility = kind == MediaKind.None ? Visibility.Visible : Visibility.Collapsed;
        TableHost.Visibility = kind == MediaKind.Table ? Visibility.Visible : Visibility.Collapsed;

        var videoOnly = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement element in new UIElement[]
                 {
                     SeekRow, BackButton, PlayButton, StopButton, ForwardButton, SpeedButton, MuteButton, VolumeBar,
                 })
            element.Visibility = videoOnly;
        var documentOnly = kind == MediaKind.Document ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement element in new UIElement[] { PrevPageButton, PageText, NextPageButton })
            element.Visibility = documentOnly;
        if (!CanStamp && StampMode) ShowStampPanel(false);
        RefreshPins();
        UpdateTextEditUi();

        UpdateNavigationButtons();
        UpdateSaveUi();
        HeaderChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateVolumeGlyph()
    {
        var level = VolumeBar.Value <= 0 ? 0 : VolumeBar.Value < 34 ? 1 : VolumeBar.Value < 67 ? 2 : 3;
        MuteButton.Content = _muted ? MuteGlyph : VolumeGlyphs[level];
    }

    private void RefreshVideoUi()
    {
        if (_kind != MediaKind.Video || _video is null) return;
        var duration = _video.Duration;
        var position = _video.Position;

        _updatingSeek = true;
        SeekBar.Maximum = Math.Max(duration, 1);
        if (ClipMode) LayoutClipBand();
        if (!_seekDragging)
        {
            SeekBar.Value = Math.Min(position, SeekBar.Maximum);
            PositionText.Text = FormatTime(position);
        }
        _updatingSeek = false;

        DurationText.Text = FormatTime(duration);
        PlayButton.Content = _video.IsPaused ? PlayGlyph : PauseGlyph;
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }

    private void TogglePlay()
    {
        if (_frames is not null)
        {
            _animationTimer.IsEnabled = !_animationTimer.IsEnabled;
            ShowStatus(_animationTimer.IsEnabled ? "재생" : "일시정지");
            return;
        }
        if (_kind != MediaKind.Video || _video is null) return;
        _video.IsPaused = !_video.IsPaused;
        RefreshVideoUi();
    }

    private void StopToStart()
    {
        if (_kind != MediaKind.Video || _video is null) return;
        _video.IsPaused = true;
        _video.Seek(0, relative: false);
        RefreshVideoUi();
    }

    private void SeekBy(double seconds)
    {
        if (_kind != MediaKind.Video || _video is null) return;
        _video.Seek(seconds, relative: true);
        ShowStatus(seconds > 0 ? $"{seconds}초 앞으로" : $"{-seconds}초 뒤로");
    }

    private void ChangeVolume(double delta)
    {
        if (_kind != MediaKind.Video) return;
        VolumeBar.Value = Math.Clamp(VolumeBar.Value + delta, 0, 100);
        ShowStatus($"볼륨 {VolumeBar.Value:0}%");
    }

    private void ToggleMute()
    {
        if (_kind != MediaKind.Video) return;
        _muted = !_muted;
        foreach (var backend in _plugins.VideoBackends) backend.IsMuted = _muted;
        UpdateVolumeGlyph();
        ShowStatus(_muted ? "음소거" : "음소거 해제");
    }

    private void SetSpeed(double speed)
    {
        if (_kind != MediaKind.Video) return;
        _speed = Math.Round(Math.Clamp(speed, 0.25, 4.0), 2);
        foreach (var backend in _plugins.VideoBackends) backend.Speed = _speed;
        SpeedButton.Content = $"{_speed:0.##}×";
        ShowStatus($"재생 속도 {_speed:0.##}배");
    }

    private void CycleSpeed()
    {
        var next = SpeedPresets.FirstOrDefault(s => s > _speed + 0.001);
        SetSpeed(next == 0 ? SpeedPresets[0] : next);
    }

    // 이전·다음 파일로 넘길 때 쓰는, 지금 파일이 든 폴더의 같은 종류 파일들.
    private (string Folder, MediaKind Kind, bool Audio, List<string> Files)? _siblings;

    private string? _scanning;

    private string? CurrentFile => _pendingPath ?? (_kind == MediaKind.None ? null : _currentPath);

    /// <summary>같은 폴더에서 이 파일과 같은 종류(동영상/사진/문서)의 파일을 탐색기 순서로 모은다. 폴더가 네트워크에 있거나 크면 오래 걸리므로 뒤에서 부른다.</summary>
    private List<string> FindSiblings(string current)
    {
        if (Path.GetDirectoryName(current) is not { } folder) return [];
        var (kind, audio) = (OpenerOf(current).Kind, IsAudio(current));
        // 확장자마다 한 번만 따져 본다.
        var same = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            return Directory.EnumerateFiles(folder)
                .Where(file =>
                {
                    var extension = Path.GetExtension(file);
                    if (!same.TryGetValue(extension, out var found)) same[extension] = found = OpenerOf(file).Kind == kind && IsAudio(file) == audio;
                    return found;
                })
                .Order(NaturalFileNameComparer.Instance)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>동영상 엔진이 맡는 형식 가운데 음악인지. 이전·다음 파일은 음악과 동영상을 섞지 않는다.</summary>
    private bool IsAudio(string path) =>
        _plugins.FindVideo(Path.GetExtension(path)) is { } engine
        && engine.AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>폴더를 새로 훑어 이전·다음 화살표를 맞춘다. 훑는 동안에는 앞서 훑은 것으로 맞춰 둔다.</summary>
    private async void UpdateNavigationButtons()
    {
        ShowNavigation();
        // 여는 동안과 다 연 뒤에 잇달아 불리므로, 같은 파일로 훑는 중이면 그것을 기다린다.
        if (CurrentFile is not { } current || current == _scanning) return;
        _scanning = current;
        var files = await Task.Run(() => FindSiblings(current));
        if (_scanning == current) _scanning = null;
        if (_released || current != CurrentFile) return;
        _siblings = (Path.GetDirectoryName(current)!, OpenerOf(current).Kind, IsAudio(current), files);
        ShowNavigation();
    }

    private int IndexIn(List<string> files) => files.FindIndex(file => string.Equals(file, CurrentFile, StringComparison.OrdinalIgnoreCase));

    private void ShowNavigation()
    {
        var files = KnownSiblings() ?? [];
        var index = IndexIn(files);
        PrevFileButton.IsEnabled = index > 0;
        NextFileButton.IsEnabled = index >= 0 && index < files.Count - 1;
    }

    private List<string>? KnownSiblings() =>
        CurrentFile is { } current && _siblings is var (folder, kind, audio, files)
        && string.Equals(folder, Path.GetDirectoryName(current), StringComparison.OrdinalIgnoreCase)
        && kind == OpenerOf(current).Kind && audio == IsAudio(current) ? files : null;

    private async void Navigate(int direction)
    {
        // 편집본은 저장하거나 버릴 때까지 그 탭에 둔다.
        if (_draft || CurrentFile is not { } current) return;
        var files = KnownSiblings() ?? await Task.Run(() => FindSiblings(current));
        if (current != CurrentFile) return;
        var index = IndexIn(files);
        // 그사이 지워진 파일은 건너뛴다.
        for (var target = index + direction; index >= 0 && target >= 0 && target < files.Count; target += direction)
        {
            if (!File.Exists(files[target])) continue;
            OpenFile(files[target]);
            return;
        }
        UpdateNavigationButtons();
    }

    // 전체 화면은 창이 맡는다. 창이 바꾸고 나서 모든 탭에 ApplyFullscreen으로 알린다.
    private void RequestFullscreen()
    {
        if (Shell is { } shell) shell.ToggleFullscreen();
    }

    /// <summary>창이 전체 화면에 들어가거나 나올 때 조작 막대를 숨기거나 되돌린다.</summary>
    public void ApplyFullscreen(bool fullscreen)
    {
        _fullscreen = fullscreen;
        ControlBar.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible;
    }

    // 영상 위를 클릭하면 키보드 포커스가 mpv 창으로 넘어가므로 다시 가져온다.
    private void TakeKeyboardFocus() => Shell?.TakeKeyboardFocus();

    /// <summary>이 탭이 골라져 화면에 보일 때 부른다.</summary>
    public void OnShown()
    {
        _shown = true;
        OpenInitial();
    }

    /// <summary>다른 탭으로 넘어가 화면에서 가려질 때 부른다. 보이지 않는 동영상이 소리만 내며 돌지 않게 멈춘다.</summary>
    public void OnHidden()
    {
        _shown = false;
        HideDropHint();
        if (_kind == MediaKind.Video && _video is { IsPaused: false } video)
        {
            video.IsPaused = true;
            RefreshVideoUi();
        }
    }

    private void SetDefaultStatus(string text)
    {
        _defaultStatus = text;
        if (!_statusTimer.IsEnabled && _busyText is null) StatusText.Text = text;
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    public void ShowOpenDialog()
    {
        var video = _plugins.VideoBackends.SelectMany(p => p.Extensions).Distinct().ToList();
        var image = _plugins.ImageDecoders.SelectMany(p => p.Extensions).Distinct().ToList();
        var document = _plugins.DocumentRenderers.SelectMany(p => p.Extensions).Distinct().ToList();
        var table = _plugins.TableFormats.SelectMany(p => p.Extensions).Distinct().ToList();
        var model = WebEditor.All.SelectMany(e => e.Views).Distinct().ToList();
        static string Pattern(IEnumerable<string> extensions) => string.Join(";", extensions.Select(e => "*" + e));

        var filters = new List<string> { $"지원하는 모든 파일|{Pattern(video.Concat(image).Concat(document).Concat(table).Concat(model))}" };
        if (video.Count > 0) filters.Add($"동영상·음악|{Pattern(video)}");
        if (image.Count > 0) filters.Add($"사진|{Pattern(image)}");
        if (document.Count > 0) filters.Add($"문서|{Pattern(document)}");
        if (table.Count > 0) filters.Add($"표|{Pattern(table)}");
        if (model.Count > 0) filters.Add($"3D 모델|{Pattern(model)}");
        filters.Add("모든 파일|*.*");

        var picked = FileDialogs.Open(Host, string.Join("|", filters), folder: Path.GetDirectoryName(_currentPath), many: true);
        if (picked.Length > 0) OpenFromUser(picked);
    }

    /// <summary>
    /// 사용자가 고르거나 끌어다 놓은 파일을 연다. 이 탭이 비어 있으면 여기에, 아니면 새 탭에 열린다(창이 정한다).
    /// 이전·다음 파일로 넘기는 것은 여기로 오지 않고 이 탭에서 바로 바뀐다.
    /// </summary>
    private void OpenFromUser(IReadOnlyList<string> paths)
    {
        if (Shell is { } shell) shell.OpenFiles(paths, this);
        else OpenFile(paths[0]);
    }

    /// <summary>창이 받은 키를 지금 보이는 탭에 넘길 때 부른다.</summary>
    public void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.S && KeyModifiers.Current.HasFlag(ModifierKeys.Control) && SaveByKey(KeyModifiers.Current))
        {
            e.Handled = true;
            return;
        }
        if (HandleZoomKey(e))
        {
            e.Handled = true;
            return;
        }
        // 표에서는 글자·방향키·Enter를 칸 편집에 써야 하므로 표 전용 키만 가로챈다.
        if (_kind == MediaKind.Table)
        {
            if (HandleTableKey(e)) e.Handled = true;
            return;
        }
        // 편집기를 보고 있으면 글자·방향키는 편집기가 쓴다.
        if (_webActive && !StampMode)
        {
            if (HandleWebEditorKey(e.Key == Key.System ? e.SystemKey : e.Key, KeyModifiers.Current)) e.Handled = true;
            return;
        }
        // 글을 고치는 동안에도 글자·방향키는 입력 상자가 써야 한다.
        if (TextEditing)
        {
            if (HandleTextKey(e)) e.Handled = true;
            return;
        }
        // 구간 시간 칸에 쓰는 동안에는 글자·방향키를 그 칸에 맡긴다.
        if (ClipMode && Keyboard.FocusedElement is TextBox && !_automationKey) return;
        if (HandlePhotoKey(e) || HandleStampKey(e))
        {
            e.Handled = true;
            return;
        }
        if (TypingInPhotoPanel) return;
        if (Reading && HandleReadingKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        var video = _kind == MediaKind.Video;
        var document = _kind == MediaKind.Document;
        switch (e.Key)
        {
            case Key.O when KeyModifiers.Current.HasFlag(ModifierKeys.Control): ShowOpenDialog(); break;
            case Key.S when KeyModifiers.Current.HasFlag(ModifierKeys.Control): ShowSaveMenu(); break;
            case Key.P when KeyModifiers.Current.HasFlag(ModifierKeys.Control): Print(); break;
            case Key.V when KeyModifiers.Current.HasFlag(ModifierKeys.Control): PasteFromClipboard(); break;
            case Key.Space: TogglePlay(); break;
            case Key.Left: if (video) SeekBy(-5); else if (document) GoToPage(_page - 1); else Navigate(-1); break;
            case Key.Right: if (video) SeekBy(5); else if (document) GoToPage(_page + 1); else Navigate(1); break;
            case Key.Home when document: GoToPage(0); break;
            case Key.End when document: GoToPage(int.MaxValue); break;
            case Key.Up: ChangeVolume(5); break;
            case Key.Down: ChangeVolume(-5); break;
            case Key.PageUp: Navigate(-1); break;
            case Key.PageDown: Navigate(1); break;
            case Key.F or Key.F11 or Key.Enter: RequestFullscreen(); break;
            case Key.Escape when _fullscreen: RequestFullscreen(); break;
            case Key.Escape when ClipMode: ShowClipPanel(false); break;
            case Key.I when ClipMode: SetClipStartHere(); break;
            case Key.O when ClipMode: SetClipEndHere(); break;
            case Key.M: ToggleMute(); break;
            case Key.OemOpenBrackets: SetSpeed(_speed - 0.25); break;
            case Key.OemCloseBrackets: SetSpeed(_speed + 0.25); break;
            case Key.Back: SetSpeed(1.0); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnStageWheel(object sender, MouseWheelEventArgs e)
    {
        if (PhotoMode) return;
        if (_kind == MediaKind.Image) Navigate(e.Delta > 0 ? -1 : 1);
        // 글 옆 빈 곳에서 굴린 휠은 스크롤 칸이 받지 않아 여기로 온다.
        else if (Reading) ReadingScroll?.ScrollToVerticalOffset(ReadingScroll.VerticalOffset - e.Delta);
        else if (_kind == MediaKind.Document && !TextEditing) GoToPage(_page + (e.Delta > 0 ? -1 : 1));
    }

    private void OnStageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_kind == MediaKind.Image) SettleStage();
        if (_kind != MediaKind.Document) return;
        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        e.Effects = files is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (files is { Length: > 0 }) ShowDropHint(files);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        HideDropHint();
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        e.Handled = true;
        if (TryDropStamps(files, e)) return;
        OpenFromUser(files);
    }

    private void OnOpenClick(object sender, RoutedEventArgs e) => ShowOpenDialog();
    private void OnPrevFileClick(object sender, RoutedEventArgs e) => Navigate(-1);
    private void OnNextFileClick(object sender, RoutedEventArgs e) => Navigate(1);
    private void OnBackClick(object sender, RoutedEventArgs e) => SeekBy(-10);
    private void OnForwardClick(object sender, RoutedEventArgs e) => SeekBy(10);
    private void OnPlayClick(object sender, RoutedEventArgs e) => TogglePlay();
    private void OnStopClick(object sender, RoutedEventArgs e) => StopToStart();
    private void OnSpeedClick(object sender, RoutedEventArgs e) => CycleSpeed();
    private void OnMuteClick(object sender, RoutedEventArgs e) => ToggleMute();
    private void OnPrevPageClick(object sender, RoutedEventArgs e) => GoToPage(_page - 1);
    private void OnNextPageClick(object sender, RoutedEventArgs e) => GoToPage(_page + 1);

    /// <summary>탭을 닫을 때 한 번 부른다. 하던 일을 멈추고 쥐고 있던 파일과 동영상 엔진을 놓는다.</summary>
    public void Release()
    {
        if (_released) return;
        _released = true;
        _uiTimer.Stop();
        _statusTimer.Stop();
        _animationTimer.Stop();
        _resizeTimer.Stop();
        _closing.Cancel();
        _document?.Dispose();
        _web?.Dispose();
        _plugins.Dispose();
        SettleTemporary();
    }
}
