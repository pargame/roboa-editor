using System.Text.Json;
using RoboaEditor.App;
using RoboaEditor.App.Automation;
using RoboaEditor.Core;

namespace RoboaEditor.Tests;

// AI 연동의 read_document·edit_document가 텍스트와 표를 읽고 고치는 규칙.
public static class DocumentToolsTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string EditText(string text, string edits) => TextEdits.Apply(text, TextEdits.Build(text, Json(edits)));

    private static string Refused(Action act)
    {
        try
        {
            act();
        }
        catch (EditException ex)
        {
            return ex.Message;
        }
        throw new CheckFailed("거절해야 하는데 받아들였어요");
    }

    private static TableEditor Table(params string[][] rows) => new(new TableFile
    {
        Sheets = [new TableSheet { Name = "t", Rows = rows.Select(r => r.ToList()).ToList() }],
    });

    public static void 텍스트는_줄_번호를_붙여_읽고_길면_이어_읽을_자리를_알려_준다()
    {
        var text = "하나\n둘\n셋\n넷\n";
        Check.Equal("a.txt · 4줄 · L1~L4\nL1\t하나\nL2\t둘\nL3\t셋\nL4\t넷", TextEdits.Read(text, "a.txt", Json("{}")));
        Check.Equal("a.txt · 4줄 · L2~L3 · 이어서 읽으려면 from=4\nL2\t둘\nL3\t셋", TextEdits.Read(text, "a.txt", Json("""{"from":2,"count":2}""")));
        Check.True(TextEdits.Read(text, "a.txt", Json("""{"find":"셋"}""")).EndsWith("L3\t셋", StringComparison.Ordinal));
    }

    private sealed class Pages(params string[] texts) : IReadableDocument
    {
        public int PageCount => texts.Length;
        public System.Windows.Size GetPageSize(int index) => new(1, 1);
        public System.Windows.Media.Imaging.BitmapSource RenderPage(int index, double scale) => throw new NotSupportedException();
        public string ReadPage(int index) => texts[index];
        public void Dispose() { }
    }

    public static void PDF는_쪽_번호로_읽고_이어_읽을_쪽을_알려_준다()
    {
        const string note = "(글자 인식이라 틀린 글자가 있을 수 있음)";
        using var pages = new Pages("하나", "둘", "셋");
        Check.Equal($"a.pdf · 3쪽 · 1~3쪽을 읽음{note}\n[1쪽]\n하나\n\n[2쪽]\n둘\n\n[3쪽]\n셋", DocumentTools.ReadPages(pages, "a.pdf", Json("{}")));
        Check.Equal($"a.pdf · 3쪽 · 2~2쪽을 읽음{note} · 이어서 읽으려면 from=3\n[2쪽]\n둘", DocumentTools.ReadPages(pages, "a.pdf", Json("""{"from":2,"count":1}""")));
        Check.True(DocumentTools.ReadPages(pages, "a.pdf", Json("""{"find":"셋"}""")).EndsWith("글이 든 쪽만\n[3쪽]\n셋", StringComparison.Ordinal));
        Check.True(Refused(() => DocumentTools.ReadPages(pages, "a.pdf", Json("""{"from":4}"""))).Contains("1~3쪽", StringComparison.Ordinal));
        using var longPages = new Pages(new string('가', DocumentTools.MaxChars), "둘");
        Check.True(DocumentTools.ReadPages(longPages, "a.pdf", Json("{}")).Contains("from=2", StringComparison.Ordinal));
    }

    public static void 텍스트의_고치기는_모두_고치기_전_줄_번호로_읽고_한_번에_적용한다()
    {
        var edited = EditText("하나\r\n둘\r\n셋", """
            [{"op":"set_text","ref":"L1","text":"일"},
             {"op":"insert","ref":"L2","text":"둘 반"},
             {"op":"insert","ref":"L2","where":"before","text":"하나 반"},
             {"op":"delete","ref":"L3"},
             {"op":"insert","text":"끝"}]
            """);
        // 줄 끝 글자는 원래 쓰던 것(CRLF)을 따른다.
        Check.Equal("일\r\n하나 반\r\n둘\r\n둘 반\r\n끝", edited);
    }

    public static void 찾아_바꾸기는_여러_군데면_all이_있어야_하고_ref로_줄을_좁힐_수_있다()
    {
        var text = "사과와 배\n사과 둘";
        Check.True(Refused(() => EditText(text, """[{"op":"replace","find":"사과","with":"귤"}]""")).Contains("2군데", StringComparison.Ordinal));
        Check.Equal("귤와 배\n귤 둘", EditText(text, """[{"op":"replace","find":"사과","with":"귤","all":true}]"""));
        Check.Equal("사과와 배\n귤 둘", EditText(text, """[{"op":"replace","find":"사과","with":"귤","ref":"L2"}]"""));
        Check.True(Refused(() => EditText(text, """[{"op":"replace","find":"감","with":"귤"}]""")).Contains("찾지 못했어요", StringComparison.Ordinal));
    }

    public static void 텍스트에서_틀린_고치기는_이유를_알리고_거절한다()
    {
        var text = "하나\n둘";
        Check.True(Refused(() => EditText(text, """[{"op":"set_text","ref":"L9","text":"x"}]""")).Contains("L1~L2", StringComparison.Ordinal));
        Check.True(Refused(() => EditText(text, """[{"op":"format","ref":"L1","bold":true}]""")).Contains("서식이 없어요", StringComparison.Ordinal));
        // 같은 줄을 지우면서 고치는 것처럼 서로 겹치는 고치기는 받지 않는다.
        Check.True(Refused(() => EditText(text, """[{"op":"delete","ref":"L1"},{"op":"set_text","ref":"L1","text":"x"}]""")).Contains("L1", StringComparison.Ordinal));
        Check.True(Refused(() => EditText(text, "[]")).Contains("하나 이상", StringComparison.Ordinal));
    }

    public static void 표는_칸_이름으로_값을_넣고_행과_열을_넣고_뺀다()
    {
        var table = Table(["이름", "값"], ["가", "1"]);
        var (notes, touched) = TableDocument.Edit(table, table.Sheets[0], Json("""
            [{"op":"set_cells","cell":"A3","values":[["나",2],["다",true]]},
             {"op":"set_cells","cell":"C1","value":"비고"},
             {"op":"insert_rows","row":2},
             {"op":"delete_columns","column":"B"},
             {"op":"replace","find":"가","with":"가나"}]
            """));
        Check.Equal(5, notes.Count);
        Check.True(ReferenceEquals(table.Sheets[0], touched));
        Check.Rows([["이름", "비고"], ["", ""], ["가나", ""], ["나", ""], ["다", ""]], table.Snapshot().Sheets[0].Rows);

        // 한 번 부른 고치기는 실행 취소 한 번으로 모두 되돌아간다.
        table.Undo();
        Check.Rows([["이름", "값"], ["가", "1"]], table.Snapshot().Sheets[0].Rows);
    }

    public static void 표_고치기가_하나라도_틀리면_아무것도_바꾸지_않는다()
    {
        var table = Table(["a", "b"]);
        table.Sheets[0].SetCell(0, 0, "먼저 고친 것");
        var message = Refused(() => TableDocument.Edit(table, table.Sheets[0], Json("""
            [{"op":"set_cells","cell":"B1","value":"x"},{"op":"delete_rows","row":9}]
            """)));
        Check.True(message.Contains("2번째", StringComparison.Ordinal));
        Check.Rows([["먼저 고친 것", "b"]], table.Snapshot().Sheets[0].Rows);
        // 거절된 고치기는 실행 취소 기록에도 남지 않아서, 실행 취소는 그 전에 사람이 고친 것을 되돌린다.
        table.Undo();
        Check.Rows([["a", "b"]], table.Snapshot().Sheets[0].Rows);
    }

    public static void 서식을_담지_못하는_표에서는_서식_고치기를_거절한다()
    {
        var table = Table(["a", "b"]);
        Check.True(Refused(() => TableDocument.Edit(table, table.Sheets[0], Json("""[{"op":"format","range":"A1","bold":true}]"""))).Contains("CSV", StringComparison.Ordinal));
        Check.True(!table.CanUndo);
    }

    public static void 묶어서_고치다_실패하면_그때까지_고친_것을_되돌린다()
    {
        var table = Table(["a", "b"]);
        try
        {
            table.Batch(() =>
            {
                table.Sheets[0].SetCell(0, 0, "x");
                throw new InvalidOperationException("중간에 실패");
            });
        }
        catch (InvalidOperationException)
        {
        }
        Check.Rows([["a", "b"]], table.Snapshot().Sheets[0].Rows);
        Check.True(!table.CanUndo);
    }

    public static void 표는_범위와_찾는_글로_좁혀_읽는다()
    {
        var table = Table(["이름", "값"], ["가", "1"], ["나", "2"]);
        Check.Equal("t.csv · 3행 × 2열 · A1:B3\n\tA\tB\n1\t이름\t값\n2\t가\t1\n3\t나\t2", TableDocument.Read(table, table.Sheets[0], "t.csv", Json("{}")));
        Check.Equal("t.csv · 3행 × 2열 · B2:B3\n\tB\n2\t1\n3\t2", TableDocument.Read(table, table.Sheets[0], "t.csv", Json("""{"range":"B2:B3"}""")));
        Check.True(TableDocument.Read(table, table.Sheets[0], "t.csv", Json("""{"find":"나"}""")).EndsWith("A3\t나", StringComparison.Ordinal));
    }

    public static void 문서_도구_세_개가_도구_목록에_들어_있다()
    {
        var names = AutomationTools.Definitions().Select(tool => tool!["name"]!.GetValue<string>()).ToList();
        foreach (var name in new[] { "read_document", "edit_document", "save_document" }) Check.True(names.Contains(name), name);
    }
}
