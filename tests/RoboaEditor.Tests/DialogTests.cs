using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using RoboaEditor.App;

namespace RoboaEditor.Tests;

// 앱이 띄우는 창은 모두 한 바탕(Dialogs)에서 나와야 모양이 갈리지 않는다.
public static class DialogTests
{
    public static void 본_창_말고_모든_창은_AppWindow를_물려받는다()
    {
        var strays = typeof(AppWindow).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Window)) && !t.IsSubclassOf(typeof(AppWindow)) && t != typeof(AppWindow) && t != typeof(MainWindow))
            .Select(t => t.Name);
        Check.Equal("", string.Join(", ", strays));
    }

    public static void Windows의_묻는_창과_파일_창은_Dialogs에서만_부른다()
    {
        var app = Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "src", "RoboaEditor.App");
        var calls = new Regex(@"\bMessageBox\.Show\(|\bnew (OpenFileDialog|SaveFileDialog|OpenFolderDialog|PrintDialog)\b");
        var strays = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(app, file))
            .Where(file => !file.StartsWith("obj") && !file.StartsWith("bin") && !file.StartsWith("Dialogs") && calls.IsMatch(File.ReadAllText(Path.Combine(app, file))));
        Check.Equal("", string.Join(", ", strays));
    }

    // 업데이트 안내는 새 버전을 받을 때만 떠서 평소에 볼 일이 없고, 여기서 잘못되면 업데이트가 막힌다.
    public static void 업데이트_안내_창을_그릴_수_있다() => UiThread.Run(() =>
    {
        var card = (FrameworkElement)new UpdateWindow(new Version(9, 9, 9), default).Content;
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        card.Arrange(new Rect(card.DesiredSize));
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Check.True(card.ActualWidth >= 340 && card.ActualHeight > 60, $"창 크기 {card.ActualWidth} × {card.ActualHeight}");
    });

    private static string Here([CallerFilePath] string path = "") => path;
}
