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

// Ctrl+휠·Ctrl+=·Ctrl+0 확대와, 확대한 쪽을 휠로 옮기다 쪽 끝에서 넘기는 것. 보이지 않는 창에 화면을 얹어 같은 이벤트를 일으킨다.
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
        public int RenderedWidth => ((BitmapSource)((Image)pane.FindName("ImageView")).Source).PixelWidth;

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
        screen.Until(() => screen.Pane.FindName("ImageView") is Image { Source: BitmapSource });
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

    public static void 확대한_쪽은_휠로_내려가다_끝에서_다음_쪽의_처음으로_넘어간다() => Text(screen =>
    {
        screen.Until(() => screen.Pane.FindName("ImageView") is Image { Source: BitmapSource });
        screen.Wheel(120, ctrl: true);
        screen.Wheel(120, ctrl: true);
        screen.Wheel(120, ctrl: true);
        var top = screen.PageHost.RenderTransform.Value.OffsetY;
        screen.Wheel(-120);
        Check.True(screen.PageHost.RenderTransform.Value.OffsetY < top, "휠로 내려가지 않았어요");
        Check.Equal(0, screen.Page);
        for (var i = 0; i < 50 && screen.Page == 0; i++) screen.Wheel(-120);
        Check.Equal(1, screen.Page);
        screen.Until(() => !((DispatcherTimer)typeof(ViewerPane).GetField("_resizeTimer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(screen.Pane)!).IsEnabled);
        screen.Until(() => Math.Abs(screen.PageHost.TranslatePoint(new Point(), screen.Stage).Y) < 1);
        Check.True(screen.Zoom > 1.7, "쪽을 넘기면서 배율이 풀렸어요");
        // 확대하지 않았으면 휠은 예전처럼 쪽을 넘긴다.
        screen.Key(Key.D0);
        screen.Wheel(120);
        Check.Equal(0, screen.Page);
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
