using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RoboaEditor.App;
using RoboaEditor.Core;
using RoboaEditor.Plugin.Documents;

namespace RoboaEditor.Tests;

// 마크다운은 쪽으로 끊지 않고 이어서 스크롤하고, 도장을 넣을 때만 보던 자리의 쪽을 보여 준다.
public static class ReadingTests
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    private sealed class Screen(ViewerPane pane)
    {
        public T Part<T>(string name) => (T)pane.FindName(name);
        public int Page => (int)typeof(ViewerPane).GetField("_page", Hidden)!.GetValue(pane)!;
        public bool Reading => Part<Grid>("TextEditHost").IsVisible && !Part<TextBox>("TextEditBox").IsVisible;
        public ScrollViewer Scroll => Below(Part<DependencyObject>("TextPreview")).OfType<ScrollViewer>().First();
        public object? Call(string method, params object[] arguments) => typeof(ViewerPane).GetMethod(method, Hidden)!.Invoke(pane, arguments);

        public void Press(Key key)
        {
            Check.True(pane.PressKey(key), $"{key}를 받지 않았어요");
            Settle();
        }

        public void Settle()
        {
            pane.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        public void Until(Func<bool> done, string what)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!done())
            {
                Check.True(DateTime.UtcNow < until, $"{what}: 기다려도 되지 않았어요");
                Settle();
                Thread.Sleep(10);
            }
        }

        private static IEnumerable<DependencyObject> Below(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (var deeper in Below(child)) yield return deeper;
            }
        }
    }

    private static void On(Action<Screen, string> work)
    {
        var path = Path.Combine(Path.GetTempPath(), $"roboa-{Guid.NewGuid():N}.md");
        File.WriteAllText(path, string.Join("\n\n", Enumerable.Range(1, 200).Select(i => $"{i}번째 문단")));
        try
        {
            UiThread.Run(() =>
            {
                var plugins = new PluginHost();
                var renderer = new MarkdownRenderer();
                ((List<IPlugin>)typeof(PluginHost).GetField("_plugins", Hidden)!.GetValue(plugins)!).Add(renderer);
                var pane = new ViewerPane(plugins, null);
                using var source = new HwndSource(new HwndSourceParameters("reading-test") { Width = 1000, Height = 700, WindowStyle = 0 }) { RootVisual = pane };
                pane.Measure(new Size(1000, 700));
                pane.Arrange(new Rect(0, 0, 1000, 700));
                var screen = new Screen(pane);
                var opening = (Task)screen.Call("OpenDocumentAsync", renderer, path)!;
                screen.Until(() => opening.IsCompleted, "열기");
                opening.GetAwaiter().GetResult();
                screen.Until(() => screen.Scroll.ScrollableHeight > 3000, "문서 배치");
                work(screen, path);
                pane.Release();
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    public static void 마크다운은_쪽_단추_없이_이어서_스크롤한다() => On((screen, _) =>
    {
        Check.True(screen.Reading, "이어 보기가 아니에요");
        Check.True(!screen.Part<Button>("NextPageButton").IsVisible, "쪽 단추가 보여요");
        var margin = (screen.Part<FrameworkElement>("TextPreview").ActualWidth - screen.Part<FlowDocumentScrollViewer>("TextPreview").Document.PageWidth) / 2;
        Check.True(margin > 50 && Math.Abs(screen.Scroll.Padding.Left - margin) < 20, $"가운데에 놓이지 않았어요: {screen.Scroll.Padding.Left}, {margin}");
        screen.Press(Key.Down);
        Check.True(screen.Scroll.VerticalOffset is > 0 and < 100, $"한 줄 내린 자리 {screen.Scroll.VerticalOffset}");
        var before = screen.Scroll.VerticalOffset;
        // 글 옆 빈 곳에서 굴려도 스크롤한다.
        screen.Part<Grid>("TextEditHost").RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        screen.Settle();
        Check.Equal(before + 120, screen.Scroll.VerticalOffset);
        // 글 위에서 굴린 휠은 스크롤 칸이 스스로 받는다.
        before = screen.Scroll.VerticalOffset;
        ((UIElement)screen.Scroll.Content).RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        screen.Settle();
        Check.True(screen.Scroll.VerticalOffset > before, "글 위에서 휠이 먹지 않았어요");
        screen.Press(Key.End);
        Check.True(screen.Scroll.VerticalOffset >= screen.Scroll.ScrollableHeight - 1, "끝으로 가지 않았어요");
        Check.True(screen.Page > 0, "보는 자리의 쪽을 따라가지 않았어요");
        screen.Press(Key.Home);
        Check.Equal(0.0, screen.Scroll.VerticalOffset);
        Check.Equal(0, screen.Page);
    });

    public static void 도장을_넣는_동안에는_보던_자리의_쪽을_보여_준다() => On((screen, _) =>
    {
        screen.Press(Key.End);
        var (page, offset) = (screen.Page, screen.Scroll.VerticalOffset);
        screen.Call("ShowStampPanel", true, null!);
        screen.Settle();
        Check.True(!screen.Reading && screen.Part<Button>("NextPageButton").IsVisible, "쪽 보기로 바뀌지 않았어요");
        Check.Equal(page, screen.Page);
        Check.True(screen.Part<Image>("ImageView").Source is BitmapSource, "쪽을 그리지 않았어요");
        screen.Call("ShowStampPanel", false, null!);
        screen.Settle();
        Check.True(screen.Reading, "이어 보기로 돌아오지 않았어요");
        Check.True(Math.Abs(screen.Scroll.VerticalOffset - offset) < 2, $"보던 자리 {offset} → {screen.Scroll.VerticalOffset}");
    });

    public static void 고치고_저장한_글을_이어_보기로_보여_준다() => On((screen, path) =>
    {
        var starting = (Task)screen.Call("SetTextEditingAsync", true)!;
        screen.Until(() => starting.IsCompleted, "고치기 시작");
        Check.True(screen.Part<TextBox>("TextEditBox").IsVisible, "원문이 보이지 않아요");
        screen.Part<TextBox>("TextEditBox").Text = "새 글";
        Check.True((bool)screen.Call("SaveText", path)!, "저장하지 못했어요");
        var ending = (Task)screen.Call("SetTextEditingAsync", false)!;
        screen.Until(() => ending.IsCompleted, "고치기 끝");
        Check.True(screen.Reading, "이어 보기로 돌아오지 않았어요");
        var document = screen.Part<FlowDocumentScrollViewer>("TextPreview").Document;
        Check.Equal("새 글", new System.Windows.Documents.TextRange(document.ContentStart, document.ContentEnd).Text.Trim());
    });
}
