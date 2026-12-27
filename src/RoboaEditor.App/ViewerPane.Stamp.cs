using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rectangle = System.Windows.Shapes.Rectangle;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 문서·사진 위에 도장, 서명, 로고 같은 그림을 얹는 기능. 얹은 그림은 원본 파일을 건드리지 않고,
/// 저장할 때 쪽마다 그림으로 그려 합친 뒤 문서는 PDF로, 사진은 PNG·JPG·PDF로 따로 저장한다.
/// </summary>
public partial class ViewerPane
{
    // 처음 놓을 때 쪽 너비에 대한 도장 너비. A4에서 약 38mm로, 흔한 도장 크기다.
    private const double DefaultStampWidth = 0.18;
    private const double MinimumStampPixels = 12;

    private readonly List<PlacedStamp> _stamps = [];
    private readonly Dictionary<string, StampImage> _stampImages = new(StringComparer.OrdinalIgnoreCase);
    // 모든 쪽에 넣은 도장은 보이는 쪽마다 하나씩 그린다.
    private readonly Dictionary<(PlacedStamp Stamp, int Page), FrameworkElement> _stampElements = [];
    private PlacedStamp? _selectedStamp;
    private bool _stampsDirty;
    private bool _updatingStampEditor;

    // 끌어서 옮기거나 크기를 바꾸는 중인 도장과 시작할 때의 값
    private PlacedStamp? _draggingStamp;
    private bool _resizingStamp;
    private Point _dragStart;
    private Rect _dragBounds;
    private Size _dragPage;

    private bool StampMode => StampPanel.Visibility == Visibility.Visible;
    private bool CanStamp => _kind is MediaKind.Image or MediaKind.Document;

    /// <summary>도장 패널을 열거나 닫는다. 도장은 저장된 파일에 찍으므로 고친 내용이 있으면 먼저 저장할지 묻고, 저장한 뒤에는 retry(없으면 패널 열기)를 부른다.</summary>
    private void ShowStampPanel(bool show, Action? retry = null)
    {
        if (show)
        {
            retry ??= () => ShowStampPanel(true);
            if (!CanStamp || StampMode || !SavedFirst("내용에 도장을 넣어요", retry) || !PhotoSettled(retry)) return;
        }
        if (show) ShowPhotoPanel(false);
        StampPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RefreshPins();
        // 편집기로 보던 문서는 도장을 넣는 동안 쪽 보기로 바꾼다.
        if (_webActive)
        {
            UpdateWebEditorSurface();
            UpdateTextEditUi();
        }
        else if (_readingText is not null) UpdateTextEditUi();
        // 도장 층은 도장 모드에서만 빈 곳 클릭(고른 것 풀기)을 받는다.
        StampLayer.Background = show ? Brushes.Transparent : null;
        if (show)
        {
            // 움직이는 그림은 지금 장면에 찍도록 멈춘다.
            if (_frames is not null) _animationTimer.Stop();
            StampSaveText.Text = _kind == MediaKind.Document ? "도장 찍은 PDF로 저장" : "도장 찍은 그림 저장";
            LoadStampGallery();
        }
        else SelectStamp(null);
        RefreshStamps();
    }

    private void LoadStampGallery()
    {
        StampGallery.Children.Clear();
        foreach (var file in StampLibrary.Files())
        {
            var thumbnail = LoadThumbnail(file);
            if (thumbnail is null) continue;
            var tile = new Border
            {
                Width = 76,
                Height = 76,
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF6)),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(2),
                Cursor = Cursors.Hand,
                ToolTip = $"{Path.GetFileName(file)} · 누르면 지금 쪽에 놓아요",
                Child = new Image { Source = thumbnail, Margin = new Thickness(8), Stretch = Stretch.Uniform },
            };
            tile.MouseEnter += (_, _) => tile.BorderBrush = (Brush)FindResource("AccentBrush");
            tile.MouseLeave += (_, _) => tile.BorderBrush = Brushes.Transparent;
            tile.MouseLeftButtonUp += (_, _) => PlaceStamp(file);
            var remove = new MenuItem { Header = "목록에서 빼기" };
            remove.Click += (_, _) =>
            {
                try { StampLibrary.Remove(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowStatus($"빼지 못했어요: {ex.Message}"); }
                LoadStampGallery();
            };
            tile.ContextMenu = new ContextMenu { Items = { remove } };
            StampGallery.Children.Add(tile);
        }
        StampEmptyText.Visibility = StampGallery.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static BitmapImage? LoadThumbnail(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(file);
            image.DecodePixelWidth = 128;
            // 파일을 잡고 있지 않도록 바로 읽어 들인다.
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UriFormatException)
        {
            return null;
        }
    }

    private void OnStampAddClick(object sender, RoutedEventArgs e)
    {
        var extensions = _plugins.ImageDecoders.SelectMany(p => p.Extensions).Distinct().Select(x => "*" + x);
        string? first = null;
        foreach (var file in FileDialogs.Open(Host, $"그림|{string.Join(";", extensions)}", "도장·서명·로고 그림 고르기", many: true))
        {
            try
            {
                if (LoadStampImage(file) is null) throw new NotSupportedException("그림으로 읽을 수 없어요");
                var saved = StampLibrary.Add(file);
                first ??= saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                ShowStatus($"{Path.GetFileName(file)}을(를) 추가하지 못했어요: {ex.Message}");
            }
        }
        LoadStampGallery();
        if (first is not null) PlaceStamp(first);
    }

    /// <summary>끌어다 놓은 파일 가운데 지금 화면에 도장으로 넣을 그림. 도장을 넣을 수 없는 화면이면 비어 있다.</summary>
    private List<string> StampImagesIn(string[] files) =>
        CanStamp && (StampMode || _kind == MediaKind.Document)
            ? files.Where(f => _plugins.FindImage(Path.GetExtension(f)) is not null).ToList()
            : [];

    /// <summary>
    /// 끌어다 놓은 파일이 그림이고 도장을 넣을 수 있는 상태(문서를 보는 중이거나 도장 패널이 열림)면 놓은 자리에 도장으로 놓는다.
    /// 처리했으면 true를 돌려주고, 아니면 파일을 여는 원래 동작에 맡긴다.
    /// </summary>
    private bool TryDropStamps(string[] files, DragEventArgs e)
    {
        var images = StampImagesIn(files);
        if (images.Count == 0) return false;

        // 패널을 열면 쪽 크기가 바뀌므로, 놓은 자리는 미리 그 쪽과 쪽 크기에 대한 비율로 바꿔 둔다.
        var point = e.GetPosition(StampLayer);
        var page = PagesShown ? Pages.PageAt(point.Y) : StampPage;
        // 이어 보기에서는 놓은 자리가 쪽의 자리와 맞지 않으므로 쪽 가운데에 놓는다.
        Point? center = !Reading && StampBounds(page) is { Width: > 0, Height: > 0 } bounds && bounds.Contains(point)
            ? new Point((point.X - bounds.X) / bounds.Width, (point.Y - bounds.Y) / bounds.Height)
            : null;
        DropStamps(images, center, center is null ? null : page);
        return true;
    }

    private void DropStamps(List<string> images, Point? center, int? page)
    {
        if (!StampMode) ShowStampPanel(true, () => DropStamps(images, center, page));
        if (!StampMode) return;
        for (var n = 0; n < images.Count; n++)
        {
            try
            {
                if (LoadStampImage(images[n]) is null) throw new NotSupportedException("그림으로 읽을 수 없어요");
                var saved = StampLibrary.Add(images[n]);
                // 여러 장을 한꺼번에 놓으면 겹치지 않게 조금씩 비껴 놓는다.
                PlaceStamp(saved, center is { } c ? new Point(c.X + n * 0.03, c.Y + n * 0.03) : null, page);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                ShowStatus($"{Path.GetFileName(images[n])}을(를) 도장으로 넣지 못했어요: {ex.Message}");
            }
        }
        LoadStampGallery();
    }

    private StampImage? LoadStampImage(string path)
    {
        if (_stampImages.TryGetValue(path, out var cached)) return cached;
        try
        {
            var decoded = _plugins.FindImage(Path.GetExtension(path))?.Decode(path) as BitmapSource;
            if (decoded is null) return null;
            if (!decoded.IsFrozen) decoded.Freeze();
            return _stampImages[path] = new StampImage(path, decoded);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>도장을 새로 놓을 쪽. 사진은 0이다.</summary>
    private int StampPage => _kind == MediaKind.Document ? _page : 0;

    /// <summary>도장 층에서 그 쪽(사진은 전체)이 차지하는 자리. 아직 화면에 없으면 비어 있다.</summary>
    private Rect StampBounds(int page) =>
        _kind != MediaKind.Document ? new Rect(0, 0, StampLayer.ActualWidth, StampLayer.ActualHeight)
        : PagesShown ? Pages.Page(page)
        : Rect.Empty;

    /// <summary>
    /// 그림을 도장으로 놓는다. center는 쪽 크기에 대한 비율로 준 가운데 자리이고, 없으면 쪽 가운데에 놓는다. page가 없으면 지금 쪽에 놓는다.
    /// </summary>
    private void PlaceStamp(string file, Point? center = null, int? page = null)
    {
        var bounds = StampBounds(page ?? StampPage);
        if (!CanStamp || bounds.IsEmpty || bounds.Width < 1 || LoadStampImage(file) is not { } image)
        {
            if (CanStamp) ShowStatus("그림을 열지 못했어요");
            return;
        }
        var aspect = image.Original.PixelHeight / (double)Math.Max(1, image.Original.PixelWidth);
        var pageAspect = bounds.Width / bounds.Height;
        var height = DefaultStampWidth * aspect * pageAspect;
        var stamp = new PlacedStamp(image)
        {
            Page = page ?? StampPage,
            Width = DefaultStampWidth,
            X = (center?.X ?? 0.5) - DefaultStampWidth / 2,
            Y = Math.Max(center is null ? 0 : -height / 2, (center?.Y ?? 0.5) - height / 2),
            // 투명한 부분이 없는 그림(스캔한 도장, 사진으로 찍은 서명 등)은 배경을 지우고 시작한다.
            RemoveBackground = !HasTransparency(image.Original),
        };
        _stamps.Add(stamp);
        _stampsDirty = true;
        SelectStamp(stamp);
        ShowStatus("끌어서 자리를 잡고, 오른쪽 아래 모서리로 크기를 맞추세요");
    }

    // 투명도를 담을 수 있는 픽셀 형식. 팔레트 그림은 팔레트에 투명색이 있을 수 있다.
    private static readonly PixelFormat[] AlphaFormats =
    [
        PixelFormats.Bgra32, PixelFormats.Pbgra32, PixelFormats.Rgba64, PixelFormats.Prgba64,
        PixelFormats.Rgba128Float, PixelFormats.Prgba128Float,
        PixelFormats.Indexed1, PixelFormats.Indexed2, PixelFormats.Indexed4, PixelFormats.Indexed8,
    ];

    private static bool HasTransparency(BitmapSource image)
    {
        if (!AlphaFormats.Contains(image.Format)) return false;
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] < 250) return true;
        return false;
    }

    private void SelectStamp(PlacedStamp? stamp)
    {
        _selectedStamp = stamp;
        StampEditor.Visibility = stamp is null ? Visibility.Collapsed : Visibility.Visible;
        if (stamp is not null)
        {
            _updatingStampEditor = true;
            StampBackgroundCheck.IsChecked = stamp.RemoveBackground;
            StampLevelSlider.Value = stamp.BackgroundLevel;
            StampLevelRow.IsEnabled = stamp.RemoveBackground;
            StampAllPagesCheck.IsChecked = stamp.AllPages;
            StampAllPagesCheck.IsEnabled = _kind == MediaKind.Document && (_document?.PageCount ?? 1) > 1;
            StampOpacitySlider.Value = stamp.Opacity * 100;
            StampRotationSlider.Value = stamp.Rotation;
            _updatingStampEditor = false;
        }
        RefreshStamps();
    }

    /// <summary>보이는 쪽에 놓인 도장을 다시 그린다. 보이는 쪽이나 쪽 크기가 바뀔 때 부른다.</summary>
    private void RefreshStamps()
    {
        StampLayer.Children.Clear();
        _stampElements.Clear();
        if (!CanStamp || _stamps.Count == 0) return;
        var (first, last) = _kind == MediaKind.Document ? _pagesInView : (0, 0);
        for (var page = first; page <= last; page++)
        {
            var bounds = StampBounds(page);
            if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) continue;
            // 쪽 밖으로 나간 부분은 저장할 때처럼 잘려 보인다.
            var layer = new Canvas { Width = bounds.Width, Height = bounds.Height, ClipToBounds = true };
            Canvas.SetLeft(layer, bounds.X);
            Canvas.SetTop(layer, bounds.Y);
            StampLayer.Children.Add(layer);
            foreach (var stamp in _stamps.Where(s => s.IsOn(page)))
            {
                var element = BuildStampElement(stamp, page);
                _stampElements[(stamp, page)] = element;
                layer.Children.Add(element);
                LayoutStamp(stamp, page, element);
            }
        }
    }

    private FrameworkElement BuildStampElement(PlacedStamp stamp, int page)
    {
        var selected = StampMode && stamp == _selectedStamp;
        var frame = new Grid
        {
            Background = Brushes.Transparent,
            RenderTransformOrigin = new Point(0.5, 0.5),
            IsHitTestVisible = StampMode,
            Cursor = Cursors.SizeAll,
        };
        frame.Children.Add(new Image { Source = stamp.Source, Stretch = Stretch.Fill, Opacity = stamp.Opacity });
        if (selected)
        {
            var accent = (Brush)FindResource("AccentBrush");
            frame.Children.Add(new Rectangle
            {
                Stroke = accent,
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 3],
                Margin = new Thickness(-3),
                IsHitTestVisible = false,
            });
            var handle = new Border
            {
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, -9, -9),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = accent,
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(7),
                Cursor = Cursors.SizeNWSE,
                ToolTip = "끌어서 크기 바꾸기",
            };
            handle.MouseLeftButtonDown += (_, e) => BeginStampDrag(stamp, page, handle, e, resize: true);
            handle.MouseMove += (_, e) => ContinueStampDrag(e);
            handle.MouseLeftButtonUp += (_, e) => EndStampDrag(handle, e);
            frame.Children.Add(handle);
        }
        frame.MouseLeftButtonDown += (_, e) => BeginStampDrag(stamp, page, frame, e, resize: false);
        frame.MouseMove += (_, e) => ContinueStampDrag(e);
        frame.MouseLeftButtonUp += (_, e) => EndStampDrag(frame, e);
        return frame;
    }

    /// <summary>도장을 지금 값에 맞춰 다시 놓는다. 여러 쪽에 보이면 모두 바꾼다.</summary>
    private void LayoutStamp(PlacedStamp stamp)
    {
        foreach (var ((owner, page), element) in _stampElements)
            if (owner == stamp) LayoutStamp(stamp, page, element);
    }

    private void LayoutStamp(PlacedStamp stamp, int page, FrameworkElement element)
    {
        var size = StampBounds(page).Size;
        var bounds = stamp.Bounds(size.Width, size.Height);
        element.Width = Math.Max(1, bounds.Width);
        element.Height = Math.Max(1, bounds.Height);
        element.RenderTransform = new RotateTransform(stamp.Rotation);
        Canvas.SetLeft(element, bounds.X);
        Canvas.SetTop(element, bounds.Y);
        if (element is Grid grid && grid.Children.Count > 0 && grid.Children[0] is Image image)
        {
            image.Source = stamp.Source;
            image.Opacity = stamp.Opacity;
        }
    }

    private void BeginStampDrag(PlacedStamp stamp, int page, FrameworkElement captureTarget, MouseButtonEventArgs e, bool resize)
    {
        if (!StampMode) return;
        e.Handled = true;
        if (stamp != _selectedStamp)
        {
            SelectStamp(stamp);
            // 새로 그린 요소로 이어서 끌 수 있게 바뀐 요소를 붙잡는다.
            captureTarget = _stampElements.GetValueOrDefault((stamp, page)) ?? captureTarget;
        }
        _draggingStamp = stamp;
        _resizingStamp = resize;
        _dragStart = e.GetPosition(StampLayer);
        _dragPage = StampBounds(page).Size;
        _dragBounds = stamp.Bounds(_dragPage.Width, _dragPage.Height);
        captureTarget.CaptureMouse();
    }

    private void ContinueStampDrag(MouseEventArgs e)
    {
        if (_draggingStamp is not { } stamp || e.LeftButton != MouseButtonState.Pressed) return;
        double width = _dragPage.Width, height = _dragPage.Height;
        var point = e.GetPosition(StampLayer);
        var delta = point - _dragStart;
        if (_resizingStamp)
        {
            // 비율을 지키며 가로·세로 중 더 많이 끈 쪽을 따른다.
            var aspect = _dragBounds.Height / Math.Max(1, _dragBounds.Width);
            var grow = Math.Max(delta.X, delta.Y / Math.Max(0.01, aspect));
            var newWidth = Math.Clamp(_dragBounds.Width + grow, MinimumStampPixels, width * 1.5);
            stamp.Width = newWidth / width;
        }
        else
        {
            stamp.X = Math.Clamp((_dragBounds.X + delta.X) / width, -_dragBounds.Width / width * 0.9, 0.98);
            stamp.Y = Math.Clamp((_dragBounds.Y + delta.Y) / height, -_dragBounds.Height / height * 0.9, 0.98);
        }
        _stampsDirty = true;
        LayoutStamp(stamp);
        e.Handled = true;
    }

    private void EndStampDrag(FrameworkElement captureTarget, MouseButtonEventArgs e)
    {
        if (_draggingStamp is null) return;
        _draggingStamp = null;
        captureTarget.ReleaseMouseCapture();
        // 끄는 동안 화면이 옮겨 갔으면 새로 보이는 쪽의 도장도 그린다.
        RefreshStamps();
        e.Handled = true;
    }

    private void OnStampLayerMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!StampMode) return;
        SelectStamp(null);
        e.Handled = true;
    }

    private void OnStampLayerSizeChanged(object sender, SizeChangedEventArgs e) => RefreshStamps();

    private void OnStampOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingStampEditor || _selectedStamp is not { } stamp) return;
        stamp.RemoveBackground = StampBackgroundCheck.IsChecked == true;
        StampLevelRow.IsEnabled = stamp.RemoveBackground;
        stamp.AllPages = StampAllPagesCheck.IsChecked == true;
        if (!stamp.AllPages) stamp.Page = StampPage;
        _stampsDirty = true;
        RefreshStamps();
    }

    private void OnStampSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingStampEditor || _selectedStamp is not { } stamp) return;
        stamp.Opacity = StampOpacitySlider.Value / 100;
        stamp.Rotation = StampRotationSlider.Value;
        _stampsDirty = true;
        LayoutStamp(stamp);
    }

    /// <summary>지우는 정도를 바꾸면 그 단계로 배경을 다시 지운 그림으로 바꿔 그린다.</summary>
    private void OnStampLevelChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingStampEditor || _selectedStamp is not { } stamp) return;
        var level = (int)Math.Round(StampLevelSlider.Value);
        if (level == stamp.BackgroundLevel) return;
        stamp.BackgroundLevel = level;
        _stampsDirty = true;
        RefreshStamps();
    }

    private void DeleteSelectedStamp()
    {
        if (_selectedStamp is not { } stamp) return;
        _stamps.Remove(stamp);
        _stampsDirty = _stamps.Count > 0;
        SelectStamp(null);
        if (_readingText is not null) UpdateTextEditUi();
    }

    private void OnStampDeleteClick(object sender, RoutedEventArgs e) => DeleteSelectedStamp();
    /// <summary>고치기 단추. 누를 때마다 글 고치기를 시작하거나 끝낸다.</summary>

    /// <summary>도장 단추. 누를 때마다 도장 패널을 열거나 닫는다.</summary>

    private void OnStampCloseClick(object sender, RoutedEventArgs e) => ShowStampPanel(false);
    private void OnStampSaveClick(object sender, RoutedEventArgs e) => _ = SaveStampedAsync();

    /// <summary>도장 모드에서 쓰는 키. 도장을 골랐으면 방향키는 쪽 넘기기 대신 도장을 1픽셀(Shift는 10픽셀)씩 옮긴다.</summary>
    private bool HandleStampKey(KeyEventArgs e)
    {
        if (!StampMode) return false;
        var selected = _selectedStamp;
        var step = KeyModifiers.Current.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Delete when selected is not null:
                DeleteSelectedStamp();
                return true;
            case Key.Escape:
                if (selected is not null) SelectStamp(null);
                else ShowStampPanel(false);
                return true;
            case Key.Left or Key.Right or Key.Up or Key.Down when selected is not null && StampBounds(selected.AllPages ? StampPage : selected.Page) is { Width: > 0 } bounds:
                var dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                var dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                selected.X += dx / bounds.Width;
                selected.Y += dy / bounds.Height;
                _stampsDirty = true;
                LayoutStamp(selected);
                return true;
            default:
                return false;
        }
    }

    private void ClearStamps()
    {
        _stamps.Clear();
        _stampsDirty = false;
        _selectedStamp = null;
        _draggingStamp = null;
        StampEditor.Visibility = Visibility.Collapsed;
        StampLayer.Children.Clear();
        _stampElements.Clear();
    }

    /// <summary>도장을 찍어 저장한다. 문서는 PDF로, 사진은 PNG·JPG·PDF 중 고른 형식으로 저장한다.</summary>
    private async Task<bool> SaveStampedAsync()
    {
        if (_currentPath is not { } source || _converting) return false;
        if (_stamps.Count == 0)
        {
            ShowStatus("넣은 도장이 없어요. 오른쪽 목록에서 그림을 눌러 넣어 주세요");
            return false;
        }
        // 저장하는 동안 도장을 옮겨도 저장 결과가 바뀌지 않도록 지금 상태를 떠 둔다.
        var stamps = _stamps.Select(s => s.Copy()).ToList();

        if (_kind == MediaKind.Document && _plugins.FindDocument(Path.GetExtension(source)) is { } renderer)
        {
            if (AskSavePath(source, ".pdf", "PDF 문서", "-도장") is not { } output) return false;
            return await RunConversionAsync("도장 찍은 PDF를 만드는 중", "PDF를 만들지 못했어요", async (progress, token) =>
            {
                try
                {
                    using var document = await Task.Run(() => renderer.Open(source), token);
                    using var writer = new PdfWriter(output);
                    for (var i = 0; i < document.PageCount; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var page = i;
                        var size = document.GetPageSize(page);
                        var scale = Math.Min(PageExportScale, PageExportMaxPixels / Math.Max(size.Width, size.Height));
                        var image = await Task.Run(() => document.RenderPage(page, scale), token);
                        var onPage = stamps.Where(s => s.IsOn(page)).ToList();
                        var composed = onPage.Count == 0 ? image : StampImaging.Compose(image, onPage);
                        var jpeg = await Task.Run(() => ImageFiles.EncodeJpeg(composed), token);
                        writer.AddJpegPage(jpeg, composed.PixelWidth, composed.PixelHeight, size);
                        progress.Report((i + 1.0) / document.PageCount);
                    }
                }
                catch
                {
                    File.Delete(output);
                    throw;
                }
                _stampsDirty = false;
                return $"저장했어요: {Path.GetFileName(output)}";
            });
        }

        if (_kind == MediaKind.Image && ImageView.Source is BitmapSource picture)
        {
            var folder = Path.GetDirectoryName(source)!;
            var suggested = ImageFiles.UniquePath(Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + "-도장.png"));
            if (FileDialogs.Save(Host, suggested, "PNG 사진|*.png|JPG 사진|*.jpg|PDF 문서|*.pdf") is not { } output) return false;
            return await RunConversionAsync("도장 찍은 그림을 저장하는 중", "저장하지 못했어요", async (_, token) =>
            {
                var composed = StampImaging.Compose(picture, stamps);
                await Task.Run(() =>
                {
                    if (Path.GetExtension(output).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        using var writer = new PdfWriter(output);
                        writer.AddJpegPage(ImageFiles.EncodeJpeg(composed), composed.PixelWidth, composed.PixelHeight);
                    }
                    else ImageFiles.Save(composed, output);
                }, token);
                _stampsDirty = false;
                return $"저장했어요: {Path.GetFileName(output)}";
            });
        }
        return false;
    }
}
