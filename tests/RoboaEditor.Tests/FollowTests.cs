using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClosedXML.Excel;
using RoboaEditor.App;
using RoboaEditor.Core;
using RoboaEditor.Plugin.Documents;
using RoboaEditor.Plugin.Excel;

namespace RoboaEditor.Tests;

// 보고 있는 파일을 다른 프로그램이 바꾸면 보던 자리를 지키면서 새 내용을 보여 준다.
public static class FollowTests
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
    // 바뀐 것을 두 번 견준 뒤에 갱신하므로, 갱신하지 않는지는 그보다 오래 지켜본다.
    private static readonly TimeSpan LongEnough = TimeSpan.FromSeconds(2);

    private sealed class Screen(ViewerPane pane, string path)
    {
        public string Path => path;
        public TextBox Source => (TextBox)pane.FindName("TextEditBox");
        public bool Unsaved => pane.HasUnsavedChanges;
        public string Status => ((TextBlock)pane.FindName("StatusText")).Text;
        public ScrollViewer PreviewScroll => Below((DependencyObject)pane.FindName("TextPreview")).OfType<ScrollViewer>().First();
        public TableSheetEditor Sheet => Field<TableSheetEditor>("_sheet");
        public TableEditor Table => Field<TableEditor>("_table");
        public (int Row, int Column) Cell => ((int, int))Call("CurrentPosition")!;
        public string Preview
        {
            get
            {
                var document = ((FlowDocumentScrollViewer)pane.FindName("TextPreview")).Document;
                return new TextRange(document.ContentStart, document.ContentEnd).Text;
            }
        }

        public T Field<T>(string name) => (T)typeof(ViewerPane).GetField(name, Hidden)!.GetValue(pane)!;
        public object? Call(string method, params object[] arguments) => typeof(ViewerPane).GetMethod(method, Hidden)!.Invoke(pane, arguments);

        public void Wait(Task task)
        {
            Until(() => task.IsCompleted, "일 끝내기");
            task.GetAwaiter().GetResult();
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
                Check.True(DateTime.UtcNow < until, $"{what}: 기다려도 되지 않았어요 ({Status})");
                Settle();
                Thread.Sleep(10);
            }
        }

        public void Watch(TimeSpan time)
        {
            var until = DateTime.UtcNow + time;
            while (DateTime.UtcNow < until)
            {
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

    private static void On(IPlugin plugin, string extension, Action<string> write, Action<Screen> work)
    {
        var path = Path.Combine(Path.GetTempPath(), $"roboa-{Guid.NewGuid():N}{extension}");
        write(path);
        try
        {
            UiThread.Run(() =>
            {
                var plugins = new PluginHost();
                ((List<IPlugin>)typeof(PluginHost).GetField("_plugins", Hidden)!.GetValue(plugins)!).Add(plugin);
                var pane = new ViewerPane(plugins, null);
                using var source = new HwndSource(new HwndSourceParameters("follow-test") { Width = 1000, Height = 700, WindowStyle = 0 }) { RootVisual = pane };
                pane.Measure(new Size(1000, 700));
                pane.Arrange(new Rect(0, 0, 1000, 700));
                var screen = new Screen(pane, path);
                pane.OnShown();
                screen.Wait((Task)screen.Call("OpenAsync", path)!);
                try
                {
                    work(screen);
                }
                finally
                {
                    pane.Release();
                }
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Paragraphs(string last) => string.Join("\n\n", Enumerable.Range(1, 200).Select(i => $"{i}번째 문단").Append(last));

    private static void OnMarkdown(Action<Screen> work) =>
        On(new MarkdownRenderer(), ".md", path => File.WriteAllText(path, Paragraphs("처음")), work);

    private static void WriteBook(string path, string value)
    {
        using var book = new XLWorkbook();
        book.AddWorksheet("앞").Cell("A1").Value = "앞";
        var sheet = book.AddWorksheet("뒤");
        for (var row = 1; row <= 100; row++) sheet.Cell(row, 1).Value = row;
        sheet.Cell("B60").Value = value;
        book.SaveAs(path);
    }

    public static void 보던_자리를_지키면서_바뀐_글을_보여_준다() => OnMarkdown(screen =>
    {
        screen.Until(() => screen.PreviewScroll.ScrollableHeight > 3000, "문서 배치");
        screen.PreviewScroll.ScrollToVerticalOffset(1500);
        screen.Settle();
        var offset = screen.PreviewScroll.VerticalOffset;
        File.WriteAllText(screen.Path, Paragraphs("밖에서 바꾼 글"));
        screen.Until(() => screen.Preview.Contains("밖에서 바꾼 글"), "갱신");
        screen.Settle();
        Check.True(offset > 1000 && Math.Abs(screen.PreviewScroll.VerticalOffset - offset) < 2, $"보던 자리 {offset} → {screen.PreviewScroll.VerticalOffset}");
    });

    public static void 저장하지_않은_글도_밖에서_바뀐_글로_바꾸고_실행_취소로_되찾는다() => OnMarkdown(screen =>
    {
        screen.Wait((Task)screen.Call("SetTextEditingAsync", true)!);
        screen.Source.Text = "치던 글";
        Check.True(screen.Unsaved, "고친 것으로 치지 않았어요");
        File.WriteAllText(screen.Path, "밖에서 바꾼 글");
        screen.Until(() => screen.Source.Text == "밖에서 바꾼 글", "갱신");
        Check.True(!screen.Unsaved, "저장할 것이 남았어요");
        screen.Source.Undo();
        Check.Equal("치던 글", screen.Source.Text);
        Check.True(screen.Unsaved, "되찾은 글을 고친 것으로 치지 않았어요");
    });

    public static void 직접_저장했거나_시각만_바뀌었으면_갱신하지_않는다() => OnMarkdown(screen =>
    {
        screen.Wait((Task)screen.Call("SetTextEditingAsync", true)!);
        screen.Source.Text = "저장한 글";
        screen.Wait((Task)screen.Call("SaveDocumentAsync")!);
        screen.Source.Text = "치던 글";
        screen.Watch(LongEnough);
        Check.Equal("치던 글", screen.Source.Text);
        File.SetLastWriteTimeUtc(screen.Path, DateTime.UtcNow.AddMinutes(1));
        screen.Watch(LongEnough);
        Check.Equal("치던 글", screen.Source.Text);
        Check.True(screen.Unsaved, "저장할 것이 사라졌어요");
    });

    public static void 표는_보던_시트와_칸을_지키고_깨진_파일이면_보던_표를_둔다() => On(new ExcelFormat(), ".xlsx", path => WriteBook(path, "처음"), screen =>
    {
        screen.Call("ShowSheet", screen.Table.Sheets[1]);
        screen.Settle();
        screen.Call("SelectCell", 59, 1);
        screen.Settle();
        screen.Sheet.SetCell(0, 0, "고친 칸");
        Check.True(screen.Unsaved, "고친 것으로 치지 않았어요");

        File.WriteAllText(screen.Path, "깨진 파일");
        screen.Until(() => screen.Status.Contains("열지 못했어요"), "깨진 파일 알림");
        Check.Equal("고친 칸", screen.Sheet.Rows[0].Cells[0]);

        WriteBook(screen.Path, "밖에서 바꾼 칸");
        screen.Until(() => screen.Sheet.Rows.Count > 59 && screen.Sheet.Rows[59].Cells[1] == "밖에서 바꾼 칸", "갱신");
        screen.Until(() => screen.Status.Contains("갱신했어요"), "갱신 알림");
        Check.Equal("뒤", screen.Sheet.Name);
        Check.Equal((59, 1), screen.Cell);
        Check.Equal("1", screen.Sheet.Rows[0].Cells[0]);
        Check.True(!screen.Unsaved, "저장할 것이 남았어요");
    });

    // 쪽이 pages장인 가장 작은 PDF.
    private static void WritePdf(string path, int pages)
    {
        var objects = new List<string>
        {
            "<</Type/Catalog/Pages 2 0 R>>",
            $"<</Type/Pages/Count {pages}/Kids[{string.Join(' ', Enumerable.Range(3, pages).Select(i => $"{i} 0 R"))}]>>",
        };
        objects.AddRange(Enumerable.Repeat("<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 300]>>", pages));
        var text = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(text.Length);
            text.Append($"{i + 1} 0 obj{objects[i]}endobj\n");
        }
        var table = text.Length;
        text.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append($"{offset:D10} 00000 n \n");
        text.Append($"trailer<</Size {objects.Count + 1}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF");
        File.WriteAllText(path, text.ToString());
    }

    public static void PDF를_보는_동안에도_다른_프로그램이_저장할_수_있고_보던_쪽을_지킨다() => On(new PdfRenderer(), ".pdf", path => WritePdf(path, 6), screen =>
    {
        screen.Call("GoToPage", 3, false);
        screen.Settle();
        Check.Equal(3, screen.Field<int>("_page"));
        WritePdf(screen.Path, 8);
        screen.Until(() => screen.Field<IDocument>("_document").PageCount == 8, "갱신");
        screen.Settle();
        Check.Equal(3, screen.Field<int>("_page"));
    });
}
