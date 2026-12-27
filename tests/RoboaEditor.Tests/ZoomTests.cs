using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClosedXML.Excel;
using RoboaEditor.App;
using RoboaEditor.Core;
using RoboaEditor.Plugin.Documents;
using RoboaEditor.Plugin.Excel;

namespace RoboaEditor.Tests;

// Ctrl+휠·Ctrl+=·Ctrl+0 확대와, 쪽을 이어 붙인 문서를 휠로 스크롤하는 것. 보이지 않는 창에 화면을 얹어 같은 이벤트를 일으킨다.
public static class ZoomTests
{
    private sealed class Screen(ViewerPane pane)
    {
        public ViewerPane Pane => pane;
        public Grid Stage => (Grid)pane.FindName("Stage");
        public FrameworkElement PageHost => (FrameworkElement)pane.FindName("PageHost");
        public DataGrid Table => (DataGrid)pane.FindName("TableView");
        public string Status => ((TextBlock)pane.FindName("StatusText")).Text;
        public double Zoom => PageHost.RenderTransform.Value.M11;
        public int Page => (int)typeof(ViewerPane).GetField("_page", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pane)!;
        public string? CurrentFile => (string?)typeof(ViewerPane).GetProperty("CurrentFile", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!.GetValue(pane);
        public PageStrip Pages => (PageStrip)pane.FindName("Pages");
        public double Top => PageHost.RenderTransform.Value.OffsetY;
        // 첫 쪽을 그린 그림의 너비. 아직 그리지 않았으면 0이다.
        public int RenderedWidth => Drawn(0)?.PixelWidth ?? 0;

        public BitmapSource? Drawn(int page) => Pages.Children.OfType<Image>()
            .FirstOrDefault(image => Canvas.GetTop(image) == Pages.Page(page).Top)?.Source as BitmapSource;

        /// <summary>미끄러지는 움직임과 다시 그리기가 끝나기를 기다린다.</summary>
        public void Rest() => Until(() => !((DispatcherTimer)Field("_resizeTimer")!).IsEnabled && Field("_glideTo") is null && !Pages.DrawingView);

        private object? Field(string name) => typeof(ViewerPane).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pane);

        public void Wheel(int delta, bool ctrl = false)
        {
            using var held = ctrl ? KeyModifiers.Hold(ModifierKeys.Control) : null;
            var e = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            Stage.RaiseEvent(e);
            if (e.Handled) return;
            Stage.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        }

        public bool Key(Key key)
        {
            using var held = KeyModifiers.Hold(ModifierKeys.Control);
            return pane.PressKey(key);
        }

        public void Until(Func<bool> done)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!done())
            {
                if (DateTime.UtcNow > until) throw new TimeoutException("기다리는 상태가 되지 않았어요");
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }
        }
    }

    private static void On(string extension, Action<string> write, Func<ViewerPane, string, Task> open, Action<Screen> work)
    {
        var path = Path.Combine(Path.GetTempPath(), $"roboa-{Guid.NewGuid():N}{extension}");
        write(path);
        try
        {
            Show(new PluginHost(), pane => open(pane, path), work);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Show(PluginHost plugins, Func<ViewerPane, Task> open, Action<Screen> work) => UiThread.Run(() =>
    {
        var pane = new ViewerPane(plugins, null);
        // 보이지 않는 창. 키 처리와 마우스 자리 계산에 화면 출처가 있어야 한다.
        using var source = new HwndSource(new HwndSourceParameters("zoom-test") { Width = 1000, Height = 700, WindowStyle = 0 })
        {
            RootVisual = pane,
        };
        pane.Measure(new Size(1000, 700));
        pane.Arrange(new Rect(0, 0, 1000, 700));
        var opening = open(pane);
        var screen = new Screen(pane);
        screen.Until(() => opening.IsCompleted);
        opening.GetAwaiter().GetResult();
        pane.UpdateLayout();
        work(screen);
    });

    private static Task Invoke(ViewerPane pane, string method, params object[] arguments) =>
        (Task)typeof(ViewerPane).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(pane, arguments)!;

    private static void Text(Action<Screen> work) => On(".txt",
        path => File.WriteAllLines(path, Enumerable.Range(1, 400).Select(i => $"{i}번째 줄")),
        (pane, path) => Invoke(pane, "OpenDocumentAsync", new TextRenderer(), path), work);

    public static void 문서는_Ctrl_휠로_커지고_확대한_배율로_다시_그린다() => Text(screen =>
    {
        screen.Until(() => screen.RenderedWidth > 0);
        var fitted = screen.RenderedWidth;
        screen.Wheel(120, ctrl: true);
        screen.Wheel(120, ctrl: true);
        Check.True(screen.Zoom is > 1.4 and < 1.5, $"배율 {screen.Zoom}");
        Check.Equal("배율 147%", screen.Status);
        screen.Until(() => screen.RenderedWidth > fitted * 1.4);
        Check.True(screen.Key(Key.D0), "Ctrl+0을 받지 않았어요");
        Check.Equal(1.0, screen.Zoom);
        screen.Until(() => screen.RenderedWidth == fitted);
        Check.True(screen.Key(Key.OemPlus), "Ctrl+=를 받지 않았어요");
        Check.Equal(1.25, Math.Round(screen.Zoom, 2));
    });

    public static void 휠은_쪽에서_끊기지_않고_이어서_내려간다() => Text(screen =>
    {
        screen.Rest();
        var top = screen.Top;
        screen.Wheel(-120);
        screen.Rest();
        Check.True(Math.Abs(top - 120 - screen.Top) < 1, $"휠 한 칸에 {top} → {screen.Top}");
        Check.Equal(0, screen.Page);
        // 미끄러지는 중에 더 굴린 만큼도 빠짐없이 간다.
        for (var i = 0; i < 5; i++) screen.Wheel(-120);
        Check.Equal(1, screen.Page);
        screen.Rest();
        Check.True(Math.Abs(top - 720 - screen.Top) < 1, $"휠 여섯 칸에 {top} → {screen.Top}");
        for (var i = 0; i < 20; i++) screen.Wheel(120);
        screen.Rest();
        Check.Equal(top, screen.Top);
        Check.Equal(0, screen.Page);
    });

    public static void 확대한_쪽도_배율을_지키며_다음_쪽으로_이어진다() => Text(screen =>
    {
        for (var i = 0; i < 3; i++) screen.Wheel(120, ctrl: true);
        var zoom = screen.Zoom;
        for (var i = 0; i < 50 && screen.Page == 0; i++) screen.Wheel(-120);
        Check.Equal(1, screen.Page);
        screen.Rest();
        Check.Equal(zoom, screen.Zoom);
        // 원래 크기로 돌아가도 보던 쪽에 남는다.
        screen.Key(Key.D0);
        Check.Equal(1, screen.Page);
    });

    public static void 보지_않은_쪽을_미리_그려_둔다() => Text(screen =>
    {
        screen.Until(() => screen.Drawn(1) is not null && screen.Drawn(2) is not null);
        Check.Equal(0, screen.Page);
        var gap = screen.Pages.Page(1).Top - screen.Pages.Page(0).Bottom;
        Check.True(gap is > 0 and <= 4, $"쪽 사이가 {gap}만큼 벌어졌어요");
    });

    public static void 쪽_단추와_키는_쪽을_화면_가운데에_맞춘다() => Text(screen =>
    {
        screen.Rest();
        var count = (int)screen.Pane.AutomationState()["pageCount"]!;
        void Centered(int page)
        {
            screen.Rest();
            Check.Equal(page, screen.Page);
            var bounds = screen.Pages.Page(page);
            var center = screen.Top + bounds.Top + bounds.Height / 2;
            Check.True(Math.Abs(center - screen.Stage.ActualHeight / 2) <= 1, $"{page + 1}쪽의 가운데가 {center}에 있어요");
        }
        screen.Pane.PressKey(Key.Right);
        screen.Pane.PressKey(Key.Right);
        Centered(2);
        screen.Pane.PressKey(Key.Left);
        Centered(1);
        screen.Pane.PressKey(Key.End);
        Centered(count - 1);
        Check.Equal(count, screen.Pane.GoToPageNumber(999));
        // 창 크기가 바뀌어도 보던 쪽에 남는다.
        screen.Pane.Measure(new Size(700, 500));
        screen.Pane.Arrange(new Rect(0, 0, 700, 500));
        screen.Pane.UpdateLayout();
        Centered(count - 1);
        screen.Pane.PressKey(Key.Home);
        Centered(0);
    });

    public static void 모든_쪽에_넣은_도장은_함께_보이는_쪽마다_나온다() => Text(screen =>
    {
        var picture = Path.Combine(Path.GetTempPath(), $"roboa-{Guid.NewGuid():N}.png");
        var image = BitmapSource.Create(20, 10, 96, 96, PixelFormats.Gray8, null, new byte[200], 20);
        image.Freeze();
        var pane = screen.Pane;
        var hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var stamp = new PlacedStamp(new StampImage(picture, image)) { Page = 1, Width = 0.2, X = 0.4, Y = 0.1 };
        ((List<PlacedStamp>)typeof(ViewerPane).GetField("_stamps", hidden)!.GetValue(pane)!).Add(stamp);
        var layer = (Canvas)pane.FindName("StampLayer");
        List<double> Shown() => layer.Children.OfType<Canvas>().Where(page => page.Children.Count > 0).Select(Canvas.GetTop).ToList();

        void Refresh() => typeof(ViewerPane).GetMethod("RefreshStamps", hidden)!.Invoke(pane, null);
        pane.GoToPageNumber(1);
        Refresh();
        screen.Wheel(-120);
        screen.Wheel(-120);
        screen.Rest();
        Check.Equal(screen.Pages.Page(1).Top, Shown().Single());
        stamp.AllPages = true;
        Refresh();
        Check.Equal(2, Shown().Count);
    });

    private sealed class Drawings(int count, Size size) : IDocument
    {
        public int PageCount => count;
        public Size GetPageSize(int index) => size;

        public BitmapSource RenderPage(int index, double scale)
        {
            if (index == 1) throw new InvalidDataException("깨진 쪽");
            var (width, height) = ((int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale));
            var image = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            image.Freeze();
            return image;
        }

        public void Dispose() { }
    }

    public static void 긴_문서는_정한_메모리_안에서만_미리_그린다() => UiThread.Run(() =>
    {
        var strip = new PageStrip();
        var failures = 0;
        var drawing = typeof(PageStrip).GetField("_drawing", BindingFlags.NonPublic | BindingFlags.Instance)!;
        strip.Failed += _ => failures++;
        strip.Load(new Drawings(500, new Size(800, 1100)), Enumerable.Repeat(new Size(800, 1100), 500).ToList());
        strip.Arrange(new Size(1600, 1100), 1);
        void Look(int page) => strip.Look(strip.Page(page).Top, strip.Page(page).Bottom);
        void Settle()
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            while ((bool)drawing.GetValue(strip)!)
            {
                if (DateTime.UtcNow > until) throw new TimeoutException("미리 그리기가 끝나지 않아요");
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(5);
            }
        }
        long Bytes() => strip.Children.OfType<Image>().Sum(image => ((BitmapSource)image.Source).PixelWidth * (long)((BitmapSource)image.Source).PixelHeight * 4);

        Look(0);
        Settle();
        Check.True(strip.Children.Count is > 20 and < 60, $"미리 그린 쪽 {strip.Children.Count}개");
        Check.True(Bytes() <= 128 * 1024 * 1024, $"그림이 {Bytes()}바이트를 써요");
        // 못 그린 쪽이 있어도 나머지는 그리고, 같은 쪽을 거듭 해 보지 않는다.
        Check.Equal(1, failures);
        Look(400);
        Settle();
        Check.True(Bytes() <= 128 * 1024 * 1024, $"옮겨 간 뒤 그림이 {Bytes()}바이트를 써요");
        Check.True(strip.Children.OfType<Image>().All(image => Canvas.GetTop(image) > strip.Page(300).Top), "멀어진 쪽을 버리지 않았어요");
        strip.Clear();
    });

    public sealed class BlankImages : IImageDecoder
    {
        public string Name => "빈 사진";
        public IReadOnlyCollection<string> Extensions => [".png"];

        public ImageSource Decode(string path)
        {
            var image = BitmapSource.Create(2000, 1500, 96, 96, PixelFormats.Gray8, null, new byte[2000 * 1500], 2000);
            image.Freeze();
            return image;
        }
    }

    public static void 사진은_휠로_다른_파일로_넘어가지_않고_화살표로만_넘어간다()
    {
        var folder = Directory.CreateTempSubdirectory("roboa-wheel-").FullName;
        try
        {
            var files = Enumerable.Range(1, 3).Select(i => Path.Combine(folder, $"{i}.png")).ToArray();
            foreach (var file in files) File.WriteAllBytes(file, []);
            Show(PluginHost.Create(new PluginHost.Found([typeof(BlankImages)], [])), pane => Invoke(pane, "OpenAsync", files[1]), screen =>
            {
                var next = (Button)screen.Pane.FindName("NextFileButton");
                screen.Until(() => next.IsEnabled);
                screen.Wheel(-120);
                screen.Wheel(120);
                screen.Wheel(120);
                Check.Equal(files[1], screen.CurrentFile);
                screen.Wheel(120, ctrl: true);
                Check.True(screen.Zoom > 1.2, "Ctrl+휠로 커지지 않았어요");
                var top = screen.PageHost.RenderTransform.Value.OffsetY;
                for (var i = 0; i < 20; i++) screen.Wheel(-120);
                Check.True(screen.PageHost.RenderTransform.Value.OffsetY < top, "확대한 사진이 휠로 내려가지 않았어요");
                Check.Equal(files[1], screen.CurrentFile);
                screen.Pane.PressKey(Key.Right);
                screen.Until(() => screen.CurrentFile == files[2]);
                screen.Pane.PressKey(Key.Left);
                screen.Until(() => screen.CurrentFile == files[1]);
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    public static void 표는_Ctrl_휠로_키우고_Ctrl_더하기는_행_추가로_남긴다() => On(".xlsx",
        path =>
        {
            using var book = new XLWorkbook();
            book.AddWorksheet("시트").Cell("A1").Value = "값";
            book.SaveAs(path);
        },
        (pane, path) => Invoke(pane, "OpenTableAsync", new ExcelFormat(), path),
        screen =>
        {
            screen.Wheel(120, ctrl: true);
            Check.True(screen.Table.LayoutTransform.Value.M11 is > 1.2 and < 1.22, "표가 커지지 않았어요");
            screen.Key(Key.OemPlus);
            Check.True(screen.Table.LayoutTransform.Value.M11 is > 1.2 and < 1.22, "Ctrl+=로 배율이 바뀌었어요");
            screen.Key(Key.D0);
            Check.Equal(1.0, screen.Table.LayoutTransform.Value.M11);
        });
}
