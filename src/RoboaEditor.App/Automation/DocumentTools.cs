using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RoboaEditor.Core;

namespace RoboaEditor.App.Automation;

/// <summary>
/// AI가 보이는 탭의 문서를 읽고(read_document) 고치고(edit_document) 저장하는(save_document) 도구의 정의와,
/// 형식마다 같은 모양으로 주고받는 인자·결과를 다루는 곳. 실제로 읽고 고치는 일은 탭(ViewerPane.Document.cs)이
/// 형식에 맞는 쪽(TextEdits, TableDocument, 웹 편집기의 연결 페이지)에 맡긴다.
/// </summary>
internal static class DocumentTools
{
    /// <summary>한 번에 돌려주는 문단·줄 수의 기본값.</summary>
    public const int DefaultCount = 200;

    /// <summary>PDF를 한 번에 읽는 쪽 수의 기본값. 쪽마다 글자를 알아보느라 1~2초 걸린다.</summary>
    public const int DefaultPages = 20;

    /// <summary>도구가 기다려 주는 시간 안에 읽을 수 있는 쪽 수.</summary>
    private const int MaxPages = 40;

    /// <summary>한 번에 돌려주는 글자 수가 이만큼을 넘으면 끊고, 이어서 읽을 자리를 알려 준다.</summary>
    public const int MaxChars = 40_000;

    public static IEnumerable<JsonObject> Definitions()
    {
        yield return AutomationTools.Tool("read_document",
            "보이는 탭의 문서 내용을 글로 읽습니다. 한글·Word 문서는 문단마다 ref(p3, 표 안은 p3.t1.r2c1.p1 등)와 글을, " +
            "텍스트·마크다운은 줄마다 ref(L3)와 글을, CSV·엑셀은 칸 값(수식은 '수식 ⇒ 결과')을 돌려줍니다. " +
            $"PDF는 쪽마다 그림에서 글자를 알아보고 읽어 틀린 글자가 섞일 수 있고, from과 count는 쪽 번호와 쪽 수(기본 {DefaultPages}, 최대 {MaxPages})입니다. " +
            "긴 문서는 나눠서 주고 이어서 읽을 from(표는 range)을 알려 주며, find를 주면 그 글이 든 문단·칸만 줍니다.",
            new JsonObject
            {
                ["from"] = new JsonObject { ["type"] = "integer", ["description"] = "읽기 시작할 문단·줄 번호(1부터)" },
                ["count"] = new JsonObject { ["type"] = "integer", ["description"] = $"읽을 문단·줄 수(기본 {DefaultCount})" },
                ["find"] = new JsonObject { ["type"] = "string", ["description"] = "이 글이 든 문단·줄·칸만 읽기" },
                ["sheet"] = new JsonObject { ["type"] = "string", ["description"] = "표: 시트 이름이나 번호(기본은 보이는 시트)" },
                ["range"] = new JsonObject { ["type"] = "string", ["description"] = "표: 읽을 범위(예: A1:H50)" },
            });
        yield return AutomationTools.Tool("edit_document",
            "보이는 탭의 문서를 고칩니다. 보던 탭은 그대로 두고 고친 편집본을 저장하지 않은 채 새 탭으로 띄우며, 편집본이 보이는 동안에는 거기에 이어서 고칩니다. edits를 한 번에 적용하고 하나라도 틀리면 아무것도 바꾸지 않으며, 실행 취소 한 번으로 되돌아갑니다. " +
            "파일에 저장하지는 않습니다. ref는 마지막 read_document가 준 것을 쓰고, 문단을 넣거나 지운 뒤에는 다시 읽습니다. " +
            "문서(한글·Word·텍스트) op: replace{find,with,ref?,all?} 글자 찾아 바꾸기(여러 군데면 all이나 ref 필요), set_text{ref,text} 문단 글 바꾸기, " +
            "insert{ref?,where?:before|after,text} 문단 넣기(ref 없으면 맨 끝), delete{ref} 문단 지우기, " +
            "format{ref,find?,bold?,italic?,underline?,strike?,size?,color?,font?,align?} 서식 바꾸기(한글·Word만, find를 주면 문단 안 그 글자만). " +
            "한글·Word 문서의 표 행·열(ref는 그 표 칸 안 문단, 다른 op와 나눠 보내기): insert_rows{ref,where?:before|after 기본 after,count?,values? 새 행들의 칸 값 [[..]]}, delete_rows{ref,count?}, " +
            "insert_columns{ref,where?,count?}(Word는 표 맨 앞·맨 끝만), delete_columns{ref,count?}. 한글은 본문에 놓인 표만 됩니다. " +
            "표(CSV·엑셀) op는 적힌 순서대로 적용: set_cells{cell,values|value,sheet?}, replace{find,with,all?,sheet?}, " +
            "insert_rows·delete_rows{row,count?,sheet?}, insert_columns·delete_columns{column,count?,sheet?}. " +
            "엑셀만: format{range,bold?,italic?,underline?,strike?,size?,font?,color?,fill?,align?,vertical?,wrap?,number_format? 예 #,##0,border?:all|outside|top|bottom|left|right|none,clear?,sheet?}, " +
            "merge·unmerge{range,sheet?}, sort{range 제목 줄은 빼고,column,descending?,sheet?}, column_width{column,width 픽셀,sheet?}, add_sheet{name}, rename_sheet{sheet,name}, delete_sheet{sheet}.",
            new JsonObject
            {
                ["edits"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["op"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["enum"] = new JsonArray("replace", "set_text", "insert", "delete", "format", "set_cells",
                                    "insert_rows", "delete_rows", "insert_columns", "delete_columns",
                                    "merge", "unmerge", "sort", "column_width", "add_sheet", "rename_sheet", "delete_sheet"),
                            },
                            ["ref"] = new JsonObject { ["type"] = "string" },
                            ["find"] = new JsonObject { ["type"] = "string" },
                            ["with"] = new JsonObject { ["type"] = "string" },
                            ["all"] = new JsonObject { ["type"] = "boolean" },
                            ["text"] = new JsonObject { ["type"] = "string" },
                            ["where"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("before", "after") },
                            ["bold"] = new JsonObject { ["type"] = "boolean" },
                            ["italic"] = new JsonObject { ["type"] = "boolean" },
                            ["underline"] = new JsonObject { ["type"] = "boolean" },
                            ["strike"] = new JsonObject { ["type"] = "boolean" },
                            ["size"] = new JsonObject { ["type"] = "number", ["description"] = "글자 크기(pt)" },
                            ["color"] = new JsonObject { ["type"] = "string", ["description"] = "글자 색(#RRGGBB)" },
                            ["font"] = new JsonObject { ["type"] = "string", ["description"] = "글꼴 이름" },
                            ["align"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("left", "center", "right", "justify", "general") },
                            ["range"] = new JsonObject { ["type"] = "string", ["description"] = "표의 범위(예: A1:C10)" },
                            ["fill"] = new JsonObject { ["type"] = "string", ["description"] = "칸 바탕색(#RRGGBB, 지우려면 none)" },
                            ["vertical"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("top", "center", "bottom") },
                            ["wrap"] = new JsonObject { ["type"] = "boolean" },
                            ["number_format"] = new JsonObject { ["type"] = "string", ["description"] = "엑셀 표시 형식(일반은 빈 글자)" },
                            ["border"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("all", "outside", "top", "bottom", "left", "right", "none") },
                            ["clear"] = new JsonObject { ["type"] = "boolean", ["description"] = "있던 서식을 모두 지우고 나서 바꾸기" },
                            ["descending"] = new JsonObject { ["type"] = "boolean" },
                            ["width"] = new JsonObject { ["type"] = "integer" },
                            ["name"] = new JsonObject { ["type"] = "string", ["description"] = "시트 이름" },
                            ["sheet"] = new JsonObject { ["type"] = "string" },
                            ["cell"] = new JsonObject { ["type"] = "string", ["description"] = "값을 넣기 시작할 칸(예: B2)" },
                            ["values"] = new JsonObject { ["type"] = "array", ["description"] = "행들의 배열(예: [[\"이름\",3],[\"합계\",\"=SUM(B1:B2)\"]])", ["items"] = new JsonObject { ["type"] = "array" } },
                            ["value"] = new JsonObject { ["description"] = "칸 하나에 넣을 값" },
                            ["row"] = new JsonObject { ["type"] = "integer" },
                            ["column"] = new JsonObject { ["type"] = "string" },
                            ["count"] = new JsonObject { ["type"] = "integer" },
                        },
                        ["required"] = new JsonArray("op"),
                    },
                },
            }, "edits");
        yield return AutomationTools.Tool("save_document",
            "보이는 탭에서 고친 문서(편집본)를 원래 파일에 원래 형식으로 저장합니다. 사용자가 저장하라고 했을 때만 씁니다. 다른 이름을 물어야 하는 형식(.xls 등)이면 파일 저장 창이 뜨니 set_text와 click으로 답합니다.",
            new JsonObject());
    }

    public static bool Handles(string tool) => tool is "read_document" or "edit_document" or "save_document";

    public static Task<string> RunAsync(ViewerPane pane, string tool, JsonElement args) => tool switch
    {
        "read_document" => pane.ReadDocumentAsync(args),
        "edit_document" => pane.EditDocumentAsync(args.ValueKind == JsonValueKind.Object && args.TryGetProperty("edits", out var edits) ? edits : default),
        _ => pane.SaveDocumentAsync(),
    };

    // ---- 인자 읽기

    public static IEnumerable<JsonElement> Edits(JsonElement edits)
    {
        if (edits.ValueKind != JsonValueKind.Array || edits.GetArrayLength() == 0) throw new EditException("edits에 고칠 것을 하나 이상 적어 주세요");
        foreach (var edit in edits.EnumerateArray())
            yield return edit.ValueKind == JsonValueKind.Object ? edit : throw new EditException("edits의 항목은 {\"op\": …} 모양이어야 해요");
    }

    public static string? Text(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    public static int? Number(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed) ? parsed : null;
    }

    public static bool Flag(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    // ---- 웹 편집기(한글, Word)의 연결 페이지가 돌려준 결과를 글로 옮기기

    /// <summary>read의 결과 { kind, total, from, to, next, items: [{ ref, text, note }] }.</summary>
    public static string RenderRead(string title, JsonElement result, string? find)
    {
        var items = result.GetProperty("items");
        var head = new StringBuilder($"{title} · 본문 문단 {result.GetProperty("total").GetInt32()}개");
        if (find is not null) head.Append($" · \"{find}\" 글이 든 문단 {items.GetArrayLength()}개");
        else if (items.GetArrayLength() > 0) head.Append($" · p{result.GetProperty("from").GetInt32()}~p{result.GetProperty("to").GetInt32()}");
        if (result.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.Number) head.Append($" · 이어서 읽으려면 from={next.GetInt32()}");
        var body = new StringBuilder();
        foreach (var item in items.EnumerateArray())
        {
            body.Append(item.GetProperty("ref").GetString()).Append('\t');
            if (item.TryGetProperty("note", out var note) && note.GetString() is { Length: > 0 } text) body.Append('[').Append(text).Append("] ");
            body.Append(Escape(item.GetProperty("text").GetString() ?? "")).Append('\n');
        }
        return $"{head}\n{body}".TrimEnd('\n');
    }

    /// <summary>쪽마다 글자를 알아보며 읽는다. 글이 길거나 쪽이 많으면 끊고 이어서 읽을 쪽을 알려 준다.</summary>
    public static string ReadPages(IReadableDocument document, string title, JsonElement args)
    {
        var total = document.PageCount;
        var from = Number(args, "from") ?? 1;
        if (from < 1 || from > total) throw new EditException($"from은 1~{total}쪽 안에서 적어 주세요");
        var end = Math.Min(total, from + Math.Clamp(Number(args, "count") ?? DefaultPages, 1, MaxPages) - 1);
        var find = Text(args, "find");
        var body = new StringBuilder();
        var page = from;
        for (; page <= end && body.Length < MaxChars; page++)
        {
            var text = document.ReadPage(page - 1);
            if (find is not null && !text.Contains(find, StringComparison.CurrentCultureIgnoreCase)) continue;
            body.Append(PageText(page, text));
        }
        var head = new StringBuilder($"{title} · {total}쪽 · {from}~{page - 1}쪽을 읽음(글자 인식이라 틀린 글자가 있을 수 있음)");
        if (find is not null) head.Append($" · \"{find}\" 글이 든 쪽만");
        if (page <= total) head.Append($" · 이어서 읽으려면 from={page}");
        return $"{head}\n{body}".TrimEnd('\n');
    }

    public static string PageText(int page, string text) => $"[{page}쪽]\n{text}\n\n";

    /// <summary>edit의 결과 { notes: [..], restructured }.</summary>
    public static string RenderEdit(JsonElement result, bool draft)
    {
        var notes = result.GetProperty("notes").EnumerateArray().Select(n => n.GetString() ?? "").ToList();
        return Done(notes, result.TryGetProperty("restructured", out var moved) && moved.ValueKind == JsonValueKind.True, draft);
    }

    public static string Done(IReadOnlyList<string> notes, bool restructured, bool draft) =>
        $"{string.Join("\n", notes)}\n{Unsaved(draft)}"
        + (restructured ? " 문단·줄 번호가 바뀌었으니 ref를 더 쓰려면 read_document로 다시 읽어 주세요." : "");

    /// <summary>고친 것이 아직 파일에 저장되지 않았음을 AI에게 알리는 글.</summary>
    public static string Unsaved(bool draft) => draft
        ? "고친 편집본이 새 탭에 보여요. 원본 파일은 그대로이고 아직 저장하지 않았어요."
        : "보던 탭에서 고쳤고 아직 저장하지 않았어요.";

    // 문단 안의 줄 바꿈과 탭은 한 줄에 담기도록 \n, \t로 적는다.
    private static string Escape(string text) => text.Replace("\r", "").Replace("\n", "\\n").Replace("\t", "\\t");
}
