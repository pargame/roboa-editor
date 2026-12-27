using System.Text.Json;
using System.Windows.Controls;
using RoboaEditor.App.Automation;

namespace RoboaEditor.Tests;

// AI 연동이 메뉴를 고를 때, 다른 파일에서 열었던 메뉴가 남아 그 항목이 대신 눌리면 안 된다.
public static class AutomationMenuTests
{
    private const string Label = "시험 항목";

    // 화면에는 보이지 않게 띄운다.
    private static ContextMenu Open(Action picked)
    {
        var item = new MenuItem { Header = Label };
        item.Click += (_, _) => picked();
        var menu = new ContextMenu { Opacity = 0, Items = { item } };
        menu.IsOpen = true;
        return menu;
    }

    private static void Run(string tool, object args)
    {
        var result = AutomationTools.Execute(tool, JsonSerializer.SerializeToElement(args));
        Check.True(!result.IsError, result.Text);
    }

    public static void 항목을_고르면_메뉴가_닫혀_다음_메뉴의_항목이_눌린다()
    {
        var picked = new List<string>();
        foreach (var file in new[] { "앞", "뒤" })
        {
            ContextMenu? menu = null;
            UiThread.Run(() => menu = Open(() => picked.Add(file)));
            Run("click", new { target = Label });
            UiThread.Run(() => Check.True(!menu!.IsOpen, $"{file} 메뉴가 닫히지 않았어요"));
        }
        Check.Equal("앞, 뒤", string.Join(", ", picked));
    }

    public static void 고르지_않고_다른_일을_하면_열어_둔_메뉴가_닫힌다()
    {
        ContextMenu? menu = null;
        UiThread.Run(() => menu = Open(() => { }));
        Run("tab", new { action = "new" });
        UiThread.Run(() => Check.True(!menu!.IsOpen, "메뉴가 닫히지 않았어요"));
        Check.True(AutomationTools.Execute("click", JsonSerializer.SerializeToElement(new { target = Label })).IsError, "닫힌 메뉴의 항목을 눌렀어요");
    }
}
