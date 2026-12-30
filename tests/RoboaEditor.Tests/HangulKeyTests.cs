using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Interop;
using RoboaEditor.App;
using RoboaEditor.Core;

namespace RoboaEditor.Tests;

// 한글 입력 상태에서 누른 글자 키(Key.ImeProcessed)도 보기 단축키로 받는지.
public static class HangulKeyTests
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "MarkImeProcessed")]
    private static extern void MarkImeProcessed(KeyEventArgs e);

    private static void Press(Key key, bool taken) => UiThread.Run(() =>
    {
        var pane = new ViewerPane(new PluginHost(), null);
        using var source = new HwndSource(new HwndSourceParameters("hangul-key-test") { Width = 400, Height = 300, WindowStyle = 0 }) { RootVisual = pane };
        try
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            MarkImeProcessed(e);
            Check.Equal(Key.ImeProcessed, e.Key);
            pane.HandleKey(e);
            Check.True(e.Handled == taken, taken ? $"{key}를 받지 않았어요" : $"단축키가 아닌 {key}를 가로챘어요");
        }
        finally
        {
            pane.Release();
        }
    });

    public static void 한글_상태에서도_글자_단축키를_받는다()
    {
        foreach (var key in new[] { Key.F, Key.M }) Press(key, taken: true);
    }

    public static void 단축키가_아닌_글자는_그대로_둔다() => Press(Key.A, taken: false);
}
