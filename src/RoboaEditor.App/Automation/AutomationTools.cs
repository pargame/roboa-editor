using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RoboaEditor.App.Automation;

/// <summary>AI 연동 도구 하나를 실행한 결과. 그림은 PNG를 base64로 담는다.</summary>
internal sealed record AutomationResult(string Text, IReadOnlyList<string> Images, bool IsError = false)
{
    /// <summary>그림(base64)의 형식. 화면은 PNG, 사진은 JPEG로 담는다.</summary>
    public static string MimeOf(string image) => image.StartsWith("/9j/", StringComparison.Ordinal) ? "image/jpeg" : "image/png";

    public static AutomationResult Ok(string text) => new(text, []);
    public static AutomationResult Fail(string text) => new(text, [], true);
}

/// <summary>
/// AI가 앱을 다루는 도구들. 화면 위의 실제 마우스·키보드는 전혀 쓰지 않고, 앱 안에서 단추를 누르고 글을 넣고 창을 그림으로 떠서 돌려준다.
/// 앱 프로세스에서 돌고, 도구 목록(Definitions)은 MCP 서버도 그대로 내보낸다.
/// </summary>
internal static class AutomationTools
{
    // 단추를 누른 뒤 앱이 할 일을 마칠 때까지 기다려 주는 가장 긴 시간. 넘으면 아직 하는 중이라고 알리고 돌아간다.
    private static readonly TimeSpan ActionWait = TimeSpan.FromSeconds(2.5);
    // 대화 상자의 단추를 눌렀는데 창이 닫히지도 새 창이 뜨지도 않을 때 기다려 보는 시간.
    private static readonly TimeSpan DialogSettle = TimeSpan.FromMilliseconds(400);
    // 한 일이 끝났는지, 대화 상자가 떴는지 살피는 간격.
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(15);
    // 대화 상자가 아닌 창(인쇄 미리보기 등)이 떠서 일이 끝나지 않는 것으로 보기까지 기다리는 시간.
    private static readonly TimeSpan ModalWait = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DocumentWait = TimeSpan.FromSeconds(90);
    private const string MenuPrefix = "menu:";
    private const int MaxTextLength = 200;

    /// <summary>AI 연동이 백그라운드에 켠 앱이면 true. 사람의 화면과 분리된 데스크톱에서 돌아서 사람에게는 보이지 않는다.</summary>
    public static bool LaunchedForAutomation { get; set; }

    private static int _running;

    /// <summary>지금 실행하는 도구를 앱 안 AI 채팅이 불렀는지. 화면 스레드로 넘어가도 이어진다.</summary>
    public static readonly AsyncLocal<bool> FromChat = new();

    /// <summary>
    /// 지금 창을 앞으로 올리거나 포커스를 가져가면 안 되는지. 사람이 켠 앱에서 도구를 실행하는 중이면 true여서,
    /// 사람이 다른 창에서 하던 일을 방해하지 않는다. 백그라운드 앱은 포커스가 사람의 화면과 따로 놀아서 막을 것이 없다.
    /// </summary>
    public static bool SuppressFocus => !LaunchedForAutomation && Volatile.Read(ref _running) > 0;

    public static JsonArray Definitions() =>
    [
        Tool("get_state", "열린 창과 탭, 보이는 탭이 무엇을 보여 주고 무엇을 하는 중인지(파일, 종류, 쪽, 재생 위치, 고치는 중인지, 저장 안 한 내용, 상태 줄 글)와 떠 있는 대화 상자를 JSON으로 알려 줍니다.",
            new JsonObject()),
        Tool("screenshot", "앱의 창을 그림으로 떠서 돌려줍니다. 열린 메뉴와 대화 상자도 따로 함께 뜹니다. 화면을 가리거나 마우스를 쓰지 않습니다.",
            new JsonObject()),
        Tool("open_files", "파일을 엽니다. 사람이 열 때처럼 빈 탭이면 그 자리에, 아니면 새 탭에 엽니다.",
            new JsonObject { ["paths"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "열 파일의 전체 경로" } },
            "paths"),
        Tool("list_controls", "지금 누르거나 쓸 수 있는 단추·메뉴·입력 칸·대화 상자 단추를 알려 줍니다. 각 항목의 id나 label을 click·set_text의 target으로 씁니다. 창 메뉴 항목은 'menu:이름'으로 나옵니다.",
            new JsonObject()),
        Tool("click", "단추·켜고 끄는 단추·메뉴 항목·대화 상자 단추를 누릅니다. target은 list_controls의 id(예: NextFileButton) 또는 label(예: 다음 파일 (PageDown)), 창 메뉴는 'menu:열기', 'menu:테마/다크'처럼 씁니다. 누른 결과로 저장할지 묻는 창 같은 것이 뜨면 그렇다고 알려 주니 list_controls로 보고 다시 click으로 답합니다.",
            new JsonObject { ["target"] = new JsonObject { ["type"] = "string" } }, "target"),
        Tool("set_text", "입력 칸에 글을 넣습니다. target은 입력 칸의 id 또는 label이고, 대화 상자의 파일 이름 칸도 됩니다. submit이 true면 넣은 뒤 Enter를 누른 것처럼 확정합니다.",
            new JsonObject
            {
                ["target"] = new JsonObject { ["type"] = "string" },
                ["text"] = new JsonObject { ["type"] = "string" },
                ["submit"] = new JsonObject { ["type"] = "boolean" },
            }, "target", "text"),
        Tool("press_key", "보이는 창에 키를 누릅니다. key는 WPF 키 이름(Space, Left, Right, Up, Down, Home, End, PageUp, PageDown, Escape, Delete, F, M, I, O, Z 등)이고, 조합 키는 'Ctrl+Z', 'Ctrl+Shift+Tab', 'Shift+Right'처럼 +로 잇습니다(Ctrl, Shift, Alt). 사람이 키보드로 누른 것과 같이 창 단축키(Ctrl+Tab 탭 넘기기, Ctrl+T 새 탭, Ctrl+W 탭 닫기)부터 보고 보이는 탭에 넘깁니다.",
            new JsonObject { ["key"] = new JsonObject { ["type"] = "string" } }, "key"),
        Tool("set_value", "슬라이더 값을 바꿉니다. target은 list_controls에 slider로 나온 것의 id나 label(예: SeekBar 재생 위치(초), VolumeBar 볼륨, StampOpacitySlider 도장 투명도)이고, value는 list_controls에 나온 범위 안의 수입니다. 범위를 넘으면 끝 값으로 맞춥니다.",
            new JsonObject
            {
                ["target"] = new JsonObject { ["type"] = "string" },
                ["value"] = new JsonObject { ["type"] = "number" },
            }, "target", "value"),
        Tool("go_to_page", "보이는 탭의 문서를 그 쪽으로 넘깁니다. page는 1부터 셉니다(get_state의 page·pageCount와 같은 번호). 쪽 수를 넘으면 마지막 쪽으로 갑니다. 이어서 보여 주는 마크다운은 그 쪽쯤 되는 자리로 스크롤합니다.",
            new JsonObject { ["page"] = new JsonObject { ["type"] = "integer" } }, "page"),
        Tool("stamp", "보이는 탭(문서·사진)의 도장을 다룹니다. list는 도장 목록의 그림 이름(gallery)과 놓은 도장(placed)을 보여 주고, add는 image 그림을 지금 쪽 가운데에 놓으며(주면 x·y·width 같은 값도 바로 맞춤), set은 index 도장의 값을 바꾸고, delete는 지웁니다. "
                + "image는 gallery의 이름이나 그림 파일의 전체 경로이고, 경로로 준 그림은 도장 목록에도 들어갑니다. "
                + "x·y는 도장 왼쪽 위 모서리, width는 도장 너비이고 모두 쪽(사진) 크기에 대한 비율(0~1)입니다. 높이는 그림 비율을 따릅니다. "
                + "rotation은 기울기(-45~45도), opacity는 투명도(0.1~1), allPages는 모든 쪽의 같은 자리에 찍기, removeBackground는 배경 지우기, backgroundLevel은 지우는 정도(-10~10, 0이 자동)입니다. set에서 주지 않은 값은 그대로 둡니다.",
            new JsonObject
            {
                ["action"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("list", "add", "set", "delete") },
                ["image"] = new JsonObject { ["type"] = "string", ["description"] = "add에서 놓을 그림" },
                ["index"] = new JsonObject { ["type"] = "integer", ["description"] = "list의 index(0부터). set·delete에 필요합니다" },
                ["x"] = new JsonObject { ["type"] = "number" },
                ["y"] = new JsonObject { ["type"] = "number" },
                ["width"] = new JsonObject { ["type"] = "number" },
                ["rotation"] = new JsonObject { ["type"] = "number" },
                ["opacity"] = new JsonObject { ["type"] = "number" },
                ["allPages"] = new JsonObject { ["type"] = "boolean" },
                ["removeBackground"] = new JsonObject { ["type"] = "boolean" },
                ["backgroundLevel"] = new JsonObject { ["type"] = "integer" },
            }, "action"),
        Tool("tab", "탭을 고르거나(select), 새로 만들거나(new), 닫습니다(close). index는 get_state의 탭 번호(0부터)입니다. 저장 안 한 탭을 닫으면 저장할지 묻는 창이 뜹니다.",
            new JsonObject
            {
                ["action"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("select", "new", "close") },
                ["index"] = new JsonObject { ["type"] = "integer" },
            }, "action"),
        .. DocumentTools.Definitions(),
        .. PhotoTools.Definitions(),
        .. ModelTools.Definitions(),
    ];

    internal static JsonObject Tool(string name, string description, JsonObject properties, params string[] required)
    {
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Length > 0) schema["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray());
        return new JsonObject { ["name"] = name, ["description"] = description, ["inputSchema"] = schema };
    }

    /// <summary>앱 안 AI 채팅에는 주지 않는 도구. 채팅에서 고친 것은 편집본으로 띄우기만 하고 저장은 사용자가 단추로 한다.</summary>
    public static bool IsSaving(string tool) => tool is "save_document" or "save_image";

    // 채팅이 저장 단추를 대신 눌러 저장하지 못하게 한다. "다른 형식으로 저장"처럼 새 파일을 만드는 일은 막지 않는다.
    private static bool SavesForUser(string? label) => label is not null
        && (label == "저장" || label.StartsWith("저장 (", StringComparison.Ordinal) || label is "저장하고 계속" or "저장 안 함" or "저장 안 하고 계속" or "그대로 저장" or "덮어쓰기" or "원본에 덮어쓰기" or "다른 이름으로 저장" or "원본에 저장" or "새 파일로 저장" or "버리기" or "편집본 버리기");

    private const string UserSaves = "저장하거나 편집본을 버리는 것은 사용자가 직접 해요. 아래쪽 단추로 할 수 있다고 알려 주세요";

    /// <summary>도구를 실행한다. 앱의 UI 스레드가 아닌 스레드에서 부른다.</summary>
    public static AutomationResult Execute(string tool, JsonElement args)
    {
        if (FromChat.Value && IsSaving(tool)) return AutomationResult.Fail(UserSaves);
        Interlocked.Increment(ref _running);
        try
        {
            return tool switch
            {
                "get_state" => GetState(),
                "screenshot" => Screenshot(),
                "open_files" => OpenFiles(args),
                "list_controls" => ListControls(),
                "click" => Click(String(args, "target")),
                "set_text" => SetText(String(args, "target"), String(args, "text"), args.TryGetProperty("submit", out var s) && s.ValueKind == JsonValueKind.True),
                "press_key" => PressKey(String(args, "key")),
                "set_value" => SetValue(String(args, "target"), Number(args, "value") ?? throw new ArgumentException("value 값이 필요해요")),
                "go_to_page" => GoToPage(Number(args, "page") is { } page ? (int)Math.Round(page) : throw new ArgumentException("page 값이 필요해요")),
                "stamp" => Stamp(String(args, "action"), args),
                _ when DocumentTools.Handles(tool) => AwaitOnUI(
                    () => ActiveWindow() is { } window ? DocumentTools.RunAsync(window.ActivePane, tool, args) : throw new EditException("열린 창이 없어요"),
                    DocumentWait),
                _ when PhotoTools.Handles(tool) => AwaitOnUI(
                    () => ActiveWindow() is { } window ? PhotoTools.RunAsync(window.ActivePane, tool, args) : throw new EditException("열린 창이 없어요"),
                    DocumentWait),
                _ when ModelTools.Handles(tool) => AwaitOnUI(
                    () => ActiveWindow() is { } window ? ModelTools.RunAsync(window.ActivePane, tool, args) : throw new EditException("열린 창이 없어요"),
                    DocumentWait),
                "tab" => Tab(String(args, "action"), args.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n : null),
                _ => AutomationResult.Fail($"모르는 도구예요: {tool}"),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return AutomationResult.Fail(ex.Message);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    private static string String(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new ArgumentException($"{name} 값이 필요해요");

    private static double? Number(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static bool? Flag(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;

    private const string Closed = "창이 모두 닫혀서 앱을 끝냈어요.";

    // 마지막 창이 닫히면 앱이 끝나는데, 그 사이에도 도구 호출이 들어올 수 있다.
    private static bool Closing => Application.Current is not { } app || app.Dispatcher.HasShutdownStarted;

    private static Dispatcher UI => Application.Current?.Dispatcher ?? throw new InvalidOperationException("앱이 꺼지는 중이에요. 다시 불러 주세요");

    private static T OnUI<T>(Func<T> work) => UI.Invoke(work, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(10));

    private const string AnswerDialog = "list_controls로 단추와 입력 칸을 보고 click·set_text로 답해 주세요.";

    /// <summary>
    /// UI 스레드에 일을 맡기고, 그 일로 앱이 하게 된 것(파일 열기 등)까지 끝나기를 기다린다.
    /// 사람의 답을 기다리는 창이 뜨면 바로 그 창을 알려 준다.
    /// </summary>
    /// <param name="target">누르거나 값을 넣을 것. 이것이 든 메뉴와 펼침 창만 열어 두고 나머지는 닫는다.</param>
    private static AutomationResult RunOnUI(Action work, string done, FrameworkElement? target = null)
    {
        // Windows 대화 상자가 떠 있으면 사람도 그 뒤의 앱을 다루지 못한다.
        if (DialogWindows().Count > 0) return AutomationResult.Fail($"먼저 답해야 하는 창이 있어서 하지 않았어요. {DialogNotice()}");
        // 앞서 시킨 일(인쇄 준비처럼 오래 걸리는 것)을 아직 하는 중이면, 이번 일과 상관없는 그 일까지 기다리지 않는다.
        var alreadyWorking = Asked(() => Windows().Any(w => w.ActivePane.IsWorking));
        // 이미 떠 있던 창의 단추를 누르는 일이면, 그 창이 닫히기 전이라고 또 떴다고 알리지 않는다.
        var asking = AskDialog.Open;
        Exception? failure = null;
        var operation = UI.BeginInvoke(() =>
        {
            try
            {
                CloseMenus(target);
                work();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex; }
        }, DispatcherPriority.Normal);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var finished = false;
        while (clock.Elapsed < ActionWait)
        {
            if (!finished)
            {
                finished = operation.Wait(Poll) == DispatcherOperationStatus.Completed;
                if (failure is not null) return AutomationResult.Fail($"{done}에 실패했어요: {failure.Message}");
            }
            else if (alreadyWorking || Quiet()) return AutomationResult.Ok(done);
            if (Closing) return AutomationResult.Ok($"{done}. {Closed}");
            if (DialogNotice(asking) is { } notice) return AutomationResult.Ok($"{done}. {notice}");
            // 인쇄 미리보기처럼 대화 상자가 아닌 창이 떠서 일이 끝나지 않는 것이면 더 기다리지 않는다.
            if (!finished && clock.Elapsed > ModalWait && BlockedByWindow() && DialogWindows().Count == 0)
                return AutomationResult.Ok($"{done}. 창이 떠서 답을 기다리고 있어요. {AnswerDialog}");
        }
        return AutomationResult.Ok(finished ? $"{done}. 아직 하는 중이에요. 조금 뒤 get_state로 확인해 주세요." : $"{done}. 아직 끝나지 않았어요. 조금 뒤 get_state로 확인해 주세요.");
    }

    /// <summary>
    /// 열려 있는 메뉴와 펼침 창을 닫는다. keep이 든 것은 남긴다. 메뉴는 마우스를 쥐고 있어야 바깥을 누르거나 항목을 골랐을 때
    /// 스스로 닫히는데, AI 연동은 마우스를 쓰지 않아 그대로 남는다. 남은 메뉴의 항목은 메뉴를 열 때의 파일을 다룬다.
    /// </summary>
    private static void CloseMenus(FrameworkElement? keep = null)
    {
        foreach (var root in PresentationSource.CurrentSources.OfType<PresentationSource>().Select(s => s.RootVisual).OfType<FrameworkElement>().ToList())
        {
            if (root.Parent is not Popup popup || (keep is not null && root.IsAncestorOf(keep))) continue;
            if (popup.Child is ContextMenu menu) menu.IsOpen = false;
            else if (!popup.StaysOpen) popup.SetCurrentValue(Popup.IsOpenProperty, false);
        }
    }

    /// <summary>
    /// 앱이 할 일을 다 마쳤는지. 메뉴 항목은 메뉴를 닫고 화면을 다시 그린 뒤에야 할 일을 하므로, 그렇게 미뤄 둔 일이
    /// 다 돈 뒤(Background 차례)에 보이는 탭이 파일을 열거나 저장하는 중인지, 파일을 고르는 창을 띄우는 중인지 본다. 잠깐 안에 알 수 없으면 false.
    /// </summary>
    private static bool Quiet()
    {
        var check = UI.InvokeAsync(() => !FileDialogs.Showing && !Windows().Any(w => w.ActivePane.IsWorking), DispatcherPriority.Background);
        if (check.Wait(Poll) != DispatcherOperationStatus.Completed)
        {
            check.Abort();
            return false;
        }
        if (!check.Result) Thread.Sleep(Poll);
        return check.Result;
    }

    /// <summary>앱이 띄운 창이 닫히기를 기다리느라 하던 일이 멈춰 있는지. UI 스레드가 바빠서 잠깐 안에 알 수 없으면 false.</summary>
    private static bool BlockedByWindow() => Asked(() => System.Windows.Interop.ComponentDispatcher.IsThreadModal);

    /// <summary>UI 스레드에 바로 물어본다. UI 스레드가 바빠서 잠깐 안에 답하지 못하면 false.</summary>
    private static bool Asked(Func<bool> question)
    {
        var check = UI.InvokeAsync(question, DispatcherPriority.Send);
        if (check.Wait(Poll) == DispatcherOperationStatus.Completed) return check.Result;
        check.Abort();
        return false;
    }

    /// <summary>답을 기다리는 대화 상자가 떠 있으면 그것을 알리는 글. 기다리는 동안 자주 부르므로 창 제목만 읽는다.</summary>
    private static string? DialogNotice(AskDialog? known = null)
    {
        if (AskDialog.Open is { } asked && asked != known) return $"답을 기다리는 창이 떴어요: {asked.Question}. click으로 단추를 눌러 답해 주세요.";
        var dialogs = DialogWindows();
        return dialogs.Count == 0 ? null : $"답을 기다리는 창이 떴어요: {string.Join(", ", dialogs.Select(NativeMethods.WindowTitle))}. {AnswerDialog}";
    }

    /// <summary>
    /// UI 스레드에서 도는 비동기 일(문서 읽기·고치기·저장)을 끝까지 기다려 그 결과 글을 돌려준다.
    /// 저장할지 묻는 창처럼 사람의 답을 기다리는 창이 떠서 멈췄으면 그 창을 알려 준다.
    /// </summary>
    private static AutomationResult AwaitOnUI(Func<Task<string>> work, TimeSpan timeout) =>
        AwaitOnUI(async () => AutomationResult.Ok(await work()), timeout);

    private static AutomationResult AwaitOnUI(Func<Task<AutomationResult>> work, TimeSpan timeout)
    {
        var task = UI.InvokeAsync(work, DispatcherPriority.Normal).Task.Unwrap();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (!task.Wait(Poll))
            {
                if (DialogNotice() is { } notice) return AutomationResult.Ok(notice);
                if (clock.Elapsed > timeout) return AutomationResult.Fail("시간이 너무 오래 걸려서 기다리기를 그만뒀어요. 조금 뒤 get_state로 확인해 주세요");
            }
            return task.Result;
        }
        catch (AggregateException ex)
        {
            return AutomationResult.Fail(ex.InnerException is TimeoutException ? "편집기가 답하지 않아요. 조금 뒤 다시 불러 주세요" : (ex.InnerException ?? ex).Message);
        }
    }

    /// <summary>
    /// 대화 상자의 단추를 누른 뒤, 그 창이 닫히고 앱이 이어서 할 일을 마치거나 다른 창이 뜰 때까지 기다린다.
    /// 누른 결과로 알림 창(이름이 올바르지 않음, 덮어쓸지 등)이 이어서 뜨면 그 글까지 알려 준다.
    /// </summary>
    private static string AfterDialogAnswer(Func<Task> answer, IntPtr answered)
    {
        var before = DialogWindows();
        var press = answer();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < ActionWait)
        {
            if (Closing) return " " + Closed;
            var now = DialogWindows();
            if (now.Any(hwnd => !before.Contains(hwnd)) || AskDialog.Open is not null) break;
            if (press.IsFaulted) throw press.Exception!.GetBaseException();
            if (!now.Contains(answered) ? Quiet() : press.IsCompleted && clock.Elapsed > DialogSettle) break;
            Thread.Sleep(Poll);
        }
        if (AskDialog.Open is not null) return $" {DialogNotice()}";
        var after = Win32Dialogs();
        return after.Count == 0 ? "" : " 떠 있는 창: " + string.Join("; ", after.Select(d =>
            $"\"{d.Title}\" {string.Join(" ", d.Controls.Where(c => c.Type == "text").Select(c => c.Name))}".Trim()));
    }

    /// <summary>
    /// 대화 상자의 단추를 누른다. AI 연동으로 켠 앱의 창은 활성 창이 아니라서 UI 자동화의 누르기가 듣지 않으므로,
    /// 창이 있는 단추는 눌렸다는 알림을 대화 상자에 직접 보낸다. 그렇지 않은 단추는 UI 자동화로 누르는데, 단추가 덮어쓸지
    /// 묻는 창 같은 것을 또 띄우면 그 창이 닫힐 때까지 돌아오지 않으므로 따로 돌린다.
    /// </summary>
    private static Task Press(AutomationElement button)
    {
        var hwnd = new IntPtr(button.Current.NativeWindowHandle);
        var parent = hwnd == IntPtr.Zero ? IntPtr.Zero : NativeMethods.GetParent(hwnd);
        var id = parent == IntPtr.Zero ? 0 : NativeMethods.GetDlgCtrlID(hwnd);
        return id != 0 ? Command(parent, id, hwnd) : Task.Run(() => ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke());
    }

    private static Task Command(IntPtr dialog, int id, IntPtr button) =>
        NativeMethods.PostMessage(dialog, NativeMethods.WmCommand, id, button)
            ? Task.CompletedTask
            : Task.FromException(new InvalidOperationException("대화 상자가 단추 누르기를 받지 않았어요"));

    private static IEnumerable<MainWindow> Windows() => Application.Current.Windows.OfType<MainWindow>();

    private static MainWindow? ActiveWindow() =>
        Windows().FirstOrDefault(w => w.IsActive) ?? Windows().FirstOrDefault();

    // 읽는 쪽이 AI라서 들여쓰지 않고 한글도 그대로 적는다.
    private static readonly JsonSerializerOptions StateJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static AutomationResult GetState()
    {
        var state = OnUI(() =>
        {
            var windows = new JsonArray();
            foreach (var window in Windows())
            {
                var (panes, active) = window.TabsForAutomation();
                var tabs = new JsonArray();
                for (var i = 0; i < panes.Count; i++)
                    tabs.Add(new JsonObject { ["index"] = i, ["title"] = panes[i].Header ?? "새 탭", ["file"] = panes[i].FilePath, ["unsaved"] = panes[i].HasUnsavedChanges });
                windows.Add(new JsonObject
                {
                    ["active"] = window == ActiveWindow(),
                    ["fullscreen"] = window.WindowStyle == WindowStyle.None,
                    ["tabs"] = tabs,
                    ["activeTab"] = active,
                    ["activeTabState"] = active >= 0 ? JsonSerializer.SerializeToNode(panes[active].AutomationState()) : null,
                });
            }
            return new JsonObject { ["version"] = AppInfo.Version.ToString(), ["background"] = LaunchedForAutomation, ["windows"] = windows };
        });
        var dialogs = Win32Dialogs().Select(d => d.Title).ToList();
        if (AskDialog.Open is { } asked) dialogs.Add(asked.Question);
        if (dialogs.Count > 0) state["dialogs"] = new JsonArray(dialogs.Select(d => (JsonNode)d).ToArray());
        return AutomationResult.Ok(state.ToJsonString(StateJson));
    }

    private static AutomationResult Screenshot()
    {
        var images = WindowCapture.CaptureProcessWindows();
        return images.Count == 0
            ? AutomationResult.Fail("뜰 창이 없어요")
            : new AutomationResult($"창 {images.Count}개를 떴어요(첫 번째가 앱 창, 나머지는 메뉴나 대화 상자예요).", images);
    }

    private static AutomationResult OpenFiles(JsonElement args)
    {
        if (!args.TryGetProperty("paths", out var list) || list.ValueKind != JsonValueKind.Array) return AutomationResult.Fail("paths 값이 필요해요");
        var paths = list.EnumerateArray().Select(p => p.GetString()).OfType<string>().ToList();
        var missing = paths.Where(p => !File.Exists(p)).ToList();
        if (missing.Count > 0) return AutomationResult.Fail($"없는 파일이에요: {string.Join(", ", missing)}");
        return RunOnUI(() => ActiveWindow()?.OpenFiles(paths), $"{paths.Count}개를 열었어요");
    }

    private static AutomationResult Tab(string action, int? index)
    {
        return action switch
        {
            "new" => RunOnUI(() => ActiveWindow()?.NewTab(), "새 탭을 만들었어요"),
            "select" or "close" when index is { } i && !OnUI(() => ActiveWindow() is { } window && i >= 0 && i < window.TabsForAutomation().Panes.Count)
                => AutomationResult.Fail($"{i}번 탭이 없어요"),
            // 뒤에 있던 탭은 처음 보일 때 파일을 열기 시작하므로, 다 열릴 때까지 기다렸다가 돌아간다.
            "select" when index is { } i => RunOnUI(() => ActiveWindow()?.SelectTabAt(i), $"{i}번 탭을 보여 줘요"),
            "close" when index is { } i => RunOnUI(() => ActiveWindow()?.CloseTabAt(i), $"{i}번 탭을 닫았어요"),
            _ => AutomationResult.Fail("action은 select·new·close 가운데 하나이고, select·close에는 index가 필요해요"),
        };
    }

    private static AutomationResult PressKey(string name)
    {
        // "Ctrl+Shift+Tab"처럼 조합 키를 +로 이은 것. 마지막이 누를 키다.
        var parts = name.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return AutomationResult.Fail("key 값이 필요해요");
        var modifiers = ModifierKeys.None;
        foreach (var part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                default: return AutomationResult.Fail($"모르는 조합 키예요: {part}. Ctrl, Shift, Alt만 쓸 수 있어요");
            }
        }
        if (!Enum.TryParse<Key>(parts[^1], ignoreCase: true, out var key)) return AutomationResult.Fail($"모르는 키예요: {parts[^1]}");
        // 채팅이 Ctrl+S로 저장하지 못하게 한다. 저장은 사용자가 단추로 한다.
        if (FromChat.Value && key == Key.S && modifiers.HasFlag(ModifierKeys.Control)) return AutomationResult.Fail(UserSaves);
        var label = string.Concat(modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "", modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "",
            modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "", key);
        var handled = false;
        var done = $"{label} 키를 눌렀어요";
        var result = RunOnUI(() => handled = ActiveWindow()?.PressKey(key, modifiers) == true, done);
        // 창이 떴다거나 아직 하는 중이라는 말이 붙었으면 키가 한 일이 있는 것이다.
        return handled || result.Text != done ? result : AutomationResult.Ok($"{label} 키를 눌렀지만 지금은 하는 일이 없었어요");
    }

    private static AutomationResult SetValue(string target, double value)
    {
        var slider = OnUI(() => CollectControls().FirstOrDefault(c => c.Type == "slider" && Matches(c, target))?.Element as Slider);
        if (slider is null) return AutomationResult.Fail($"슬라이더 \"{target}\"를 찾지 못했어요. list_controls로 id나 label을 확인해 주세요");
        if (!OnUI(() => slider.IsEnabled)) return AutomationResult.Fail($"\"{target}\"는 지금 바꿀 수 없어요");
        double applied = 0;
        return RunNamed(() =>
        {
            // 사람이 끌어서 놓은 것과 같이 값만 바꾸면, 그 값을 따라 앱이 할 일(재생 위치 옮기기 등)은 슬라이더의 값 바뀜 처리가 한다.
            slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
            applied = slider.Value;
        }, "슬라이더 값 바꾸기", () => $"\"{target}\" 값을 {applied:0.##}(으)로 바꿨어요", slider);
    }

    private static AutomationResult GoToPage(int page)
    {
        var shown = 0;
        return RunNamed(() => shown = ActiveWindow() is { } window ? window.ActivePane.GoToPageNumber(page) : throw new EditException("열린 창이 없어요"),
            "쪽 넘기기", () => $"{shown}쪽으로 넘겼어요");
    }

    /// <summary>
    /// RunOnUI처럼 일을 맡기되, 실패하면 "{action}에 실패했어요"로 알리고 성공하면 일을 마친 뒤의 값으로 지은 done 글을 앞에 둔다.
    /// </summary>
    private static AutomationResult RunNamed(Action work, string action, Func<string> done, FrameworkElement? target = null)
    {
        var result = RunOnUI(work, action, target);
        return result.IsError ? result : result with { Text = done() + result.Text[action.Length..] };
    }

    private static AutomationResult Stamp(string action, JsonElement args)
    {
        ViewerPane Pane() => ActiveWindow()?.ActivePane ?? throw new EditException("열린 창이 없어요");
        int Index() => Number(args, "index") is { } i ? (int)Math.Round(i) : throw new ArgumentException("index 값이 필요해요");
        switch (action)
        {
            case "list":
                return AutomationResult.Ok(JsonSerializer.Serialize(OnUI(() => Pane().StampStates()), new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
            case "add":
                var image = String(args, "image");
                var added = -1;
                return RunNamed(() => Change(added = Pane().AddStamp(image)), "도장 놓기", () => $"{added}번 도장으로 놓았어요");
            case "set":
                var index = Index();
                return RunNamed(() => Change(index), "도장 바꾸기", () => $"{index}번 도장을 바꿨어요. 바뀐 값은 list로 확인할 수 있어요");
            case "delete":
                var removed = Index();
                return RunNamed(() => Pane().RemoveStamp(removed), "도장 지우기", () => $"{removed}번 도장을 지웠어요. 뒤의 도장은 번호가 하나씩 당겨져요");
            default:
                return AutomationResult.Fail("action은 list·add·set·delete 가운데 하나예요");
        }

        void Change(int index) => Pane().ChangeStamp(index, Number(args, "x"), Number(args, "y"), Number(args, "width"), Number(args, "rotation"),
            Number(args, "opacity"), Flag(args, "allPages"), Flag(args, "removeBackground"),
            Number(args, "backgroundLevel") is { } level ? (int)Math.Round(level) : null);
    }

    // ---- 단추·입력 칸 찾기

    /// <summary>앱 안의 단추·입력 칸 하나. Element는 UI 스레드에서만 만진다.</summary>
    private sealed record Control(FrameworkElement Element, string Type, string? Id, string? Label, bool Enabled, bool? Checked, string? Value);

    /// <summary>보이는 모든 앱 창과 팝업(열린 메뉴 포함)에서 누르거나 쓸 수 있는 것을 모은다. UI 스레드에서 부른다.</summary>
    private static List<Control> CollectControls()
    {
        var found = new List<Control>();
        foreach (var source in PresentationSource.CurrentSources.OfType<PresentationSource>())
        {
            if (source.RootVisual is not FrameworkElement root || !root.IsVisible) continue;
            // 답을 기다리는 창이 떠 있으면 사람도 그 뒤의 창을 누르지 못한다.
            if (AskDialog.Open is { } asked && root != asked) continue;
            // 닫은 메뉴와 펼침 창은 사라지는 움직임이 끝날 때까지 잠깐 화면에 남아 있다.
            if (root.Parent is Popup { IsOpen: false }) continue;
            Walk(root, found);
        }
        return found;
    }

    private static void Walk(DependencyObject node, List<Control> found)
    {
        if (node is FrameworkElement { IsVisible: false }) return;
        // 앱 안 AI 채팅이 부른 도구에는 채팅 창 자신을 보이지 않는다. 자기 입력 칸에 쓰거나 멈춤 단추를 누르지 않게 한다.
        if (node is Agent.ChatPanel && FromChat.Value) return;
        switch (node)
        {
            case MenuItem item:
                found.Add(new Control(item, "menuitem", NameOf(item), TextOf(item.Header), item.IsEnabled, item.IsCheckable ? item.IsChecked : null, null));
                break;
            case ToggleButton toggle:
                found.Add(new Control(toggle, toggle is CheckBox ? "checkbox" : "toggle", NameOf(toggle), LabelOf(toggle), toggle.IsEnabled, toggle.IsChecked, null));
                break;
            case ButtonBase button:
                found.Add(new Control(button, "button", NameOf(button), LabelOf(button), button.IsEnabled, null, null));
                break;
            case TextBox box:
                found.Add(new Control(box, "textbox", NameOf(box), box.ToolTip as string, box.IsEnabled && !box.IsReadOnly, null, Shorten(box.Text)));
                return;
            case Slider slider:
                found.Add(new Control(slider, "slider", NameOf(slider), slider.ToolTip as string, slider.IsEnabled, null,
                    $"{slider.Value:0.##} ({slider.Minimum:0.##}~{slider.Maximum:0.##})"));
                return;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i), found);
    }

    private static string? NameOf(FrameworkElement element) => string.IsNullOrEmpty(element.Name) ? null : element.Name;

    private static string? LabelOf(ContentControl control) => TextOf(control.Content) ?? control.ToolTip as string;

    /// <summary>머리글·내용에 든 글자. 아이콘 글꼴의 그림 글자(사용자 정의 영역)는 뺀다.</summary>
    private static string? TextOf(object? content)
    {
        var parts = new List<string>();
        void Add(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var clean = new string(text.Where(c => c < '' || c > '').ToArray()).Trim();
            if (clean.Length > 0) parts.Add(clean);
        }
        void Visit(object? node)
        {
            switch (node)
            {
                case string text: Add(text); break;
                case TextBlock block: Add(block.Text); break;
                case Panel panel: foreach (var child in panel.Children) Visit(child); break;
                case Decorator { Child: { } child }: Visit(child); break;
                case ContentControl control: Visit(control.Content); break;
            }
        }
        Visit(content);
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static string? Shorten(string? text) => text is null ? null : text.Length <= MaxTextLength ? text : text[..MaxTextLength] + "…";

    private static bool Matches(Control control, string target) =>
        string.Equals(control.Id, target, StringComparison.OrdinalIgnoreCase) || string.Equals(control.Label, target, StringComparison.OrdinalIgnoreCase);

    private static AutomationResult ListControls()
    {
        // Windows 대화 상자가 떠 있으면 그 뒤의 앱은 누를 수 없으므로 대화 상자만 알린다.
        var dialogs = Win32Dialogs();
        var lines = dialogs.Count > 0 ? [] : OnUI(() =>
        {
            var list = CollectControls().Select(c =>
                $"- {c.Type} id={c.Id ?? "-"} label={c.Label ?? "-"}{(c.Enabled ? "" : " (꺼짐)")}{(c.Checked is { } on ? on ? " [켜짐]" : " [꺼짐]" : "")}{(c.Value is null ? "" : $" 값={c.Value}")}")
                .ToList();
            if (AskDialog.Open is { } asked) list.Insert(0, $"답을 기다리는 창: {asked.Question}");
            else if (ActiveWindow() is { } window)
                foreach (var label in MenuLabels(window.BuildMenuItems(), "")) list.Add($"- menu label={MenuPrefix}{label}");
            return list;
        });
        foreach (var dialog in dialogs)
        {
            lines.Add($"대화 상자 \"{dialog.Title}\":");
            foreach (var (type, name) in dialog.Controls) lines.Add($"  - {type} label={name}");
        }
        return AutomationResult.Ok(string.Join("\n", lines));
    }

    private static IEnumerable<string> MenuLabels(IEnumerable<System.Windows.Controls.Control> items, string prefix)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            if (TextOf(item.Header) is not { } label || !item.IsEnabled) continue;
            if (item.Items.Count > 0)
                foreach (var child in MenuLabels(item.Items.OfType<System.Windows.Controls.Control>(), $"{prefix}{label}/")) yield return child;
            else yield return prefix + label;
        }
    }

    private static MenuItem? FindMenuItem(IEnumerable<System.Windows.Controls.Control> items, string path)
    {
        var parts = path.Split('/', 2);
        var item = items.OfType<MenuItem>().FirstOrDefault(i => string.Equals(TextOf(i.Header), parts[0].Trim(), StringComparison.OrdinalIgnoreCase));
        if (item is null || parts.Length == 1) return item;
        return FindMenuItem(item.Items.OfType<System.Windows.Controls.Control>(), parts[1]);
    }

    // 단추를 사람이 누른 것과 똑같이 처리하는 메서드(OnClick). 켜고 끄는 단추는 이것이 켜짐도 바꾼다.
    private static readonly MethodInfo ButtonClick = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo MenuClick = typeof(MenuItem).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)!;

    private static AutomationResult Click(string target)
    {
        if (target.StartsWith(MenuPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var path = target[MenuPrefix.Length..];
            var item = OnUI(() => ActiveWindow() is { } window ? FindMenuItem(window.BuildMenuItems(), path) : null);
            if (item is null) return AutomationResult.Fail($"창 메뉴에 \"{path}\" 항목이 없어요. list_controls로 이름을 확인해 주세요");
            if (FromChat.Value && SavesForUser(path)) return AutomationResult.Fail(UserSaves);
            return RunOnUI(() => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item)), $"메뉴 \"{path}\"를 골랐어요");
        }

        var dialogs = Win32Dialogs();
        var control = dialogs.Count > 0 ? null : OnUI(() => CollectControls().FirstOrDefault(c => Matches(c, target) && c.Type != "textbox" && c.Type != "slider"));
        if (control is not null)
        {
            if (!control.Enabled) return AutomationResult.Fail($"\"{target}\"는 지금 누를 수 없어요");
            if (FromChat.Value && SavesForUser(control.Label)) return AutomationResult.Fail(UserSaves);
            return RunOnUI(() =>
            {
                if (control.Element is MenuItem menuItem)
                {
                    MenuClick.Invoke(menuItem, null);
                    if (!menuItem.HasItems) CloseMenus();
                }
                else ButtonClick.Invoke(control.Element, null);
            }, $"\"{control.Label ?? control.Id}\"를 눌렀어요", control.Element);
        }

        foreach (var dialog in dialogs)
        {
            if (dialog.FindButton(target) is not { } button) continue;
            return AutomationResult.Ok($"대화 상자 \"{dialog.Title}\"에서 \"{target}\"를 눌렀어요.{AfterDialogAnswer(() => Press(button), dialog.Window)}");
        }
        return AutomationResult.Fail($"\"{target}\"를 찾지 못했어요. list_controls로 id나 label을 확인해 주세요");
    }

    private static AutomationResult SetText(string target, string text, bool submit)
    {
        var dialogs = Win32Dialogs();
        var box = dialogs.Count > 0 ? null : OnUI(() => CollectControls().FirstOrDefault(c => c.Type == "textbox" && Matches(c, target))?.Element as TextBox);
        if (box is not null)
        {
            return RunOnUI(() =>
            {
                box.Focus();
                box.Text = text;
                box.CaretIndex = text.Length;
                if (submit && PresentationSource.FromVisual(box) is { } source)
                    box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            }, $"\"{target}\"에 글을 넣었어요", box);
        }
        foreach (var dialog in dialogs)
        {
            if (dialog.FindEdit(target) is not { } edit) continue;
            // Windows 파일 이름에는 '/'가 들어갈 수 없으므로, '/'로 쓴 경로는 '\'로 바꿔 넣는다.
            ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(text.Replace('/', '\\'));
            if (!submit) return AutomationResult.Ok($"대화 상자 \"{dialog.Title}\"의 \"{target}\"에 글을 넣었어요");
            // 확인 단추(열기·저장)는 이름이 창마다 다르고 나눔 단추일 때도 있어서, Windows 대화 상자의 확인 번호(IDOK)로 찾는다.
            var ok = NativeMethods.GetDlgItem(dialog.Window, NativeMethods.IdOk);
            if (ok == IntPtr.Zero) return AutomationResult.Fail($"대화 상자 \"{dialog.Title}\"의 확인 단추를 찾지 못했어요");
            return AutomationResult.Ok($"대화 상자 \"{dialog.Title}\"에 글을 넣고 확인했어요.{AfterDialogAnswer(() => Command(dialog.Window, NativeMethods.IdOk, ok), dialog.Window)}");
        }
        return AutomationResult.Fail($"입력 칸 \"{target}\"를 찾지 못했어요");
    }

    // ---- Win32 대화 상자(MessageBox, 파일 열기·저장 창)

    private sealed record Dialog(IntPtr Window, AutomationElement Element, string Title, IReadOnlyList<(string Type, string Name)> Controls)
    {
        public AutomationElement? FindButton(string name) => Find(ControlType.Button, name)
            ?? Element.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, ButtonClass))
                .Cast<AutomationElement>().FirstOrDefault(e => IsButton(e) && Same(e.Current.Name, name));

        // 파일 열기 창의 열기 단추는 화살표가 붙은 나눔 단추라서 UI 자동화가 단추가 아닌 칸(Pane)으로 알려 줄 때가 있다.
        public static bool IsButton(AutomationElement element) =>
            element.Current.ControlType is var type && (type == ControlType.Button || (type == ControlType.Pane && element.Current.ClassName == ButtonClass));

        private const string ButtonClass = "Button";

        public AutomationElement? FindEdit(string name) => Find(ControlType.Edit, name) ?? (Controls.Count(c => c.Type == "edit") == 1 ? Find(ControlType.Edit, null) : null);

        private AutomationElement? Find(ControlType type, string? name)
        {
            var all = Element.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type));
            return all.Cast<AutomationElement>().FirstOrDefault(e => name is null || Same(e.Current.Name, name));
        }
    }

    // 이름에 붙은 단축 글자 "(S)"·"&"와 끝의 쌍점은 빼고 견준다("파일 이름(N):"과 "파일 이름"이 같다).
    private static bool Same(string actual, string wanted)
    {
        static string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(s.Replace("&", ""), @"\(\w\)", "").Trim().TrimEnd(':').Trim();
        return string.Equals(Clean(actual), Clean(wanted), StringComparison.OrdinalIgnoreCase);
    }

    private const string DialogClass = "#32770";

    /// <summary>
    /// 이 프로세스가 띄워 보이는 Win32 대화 상자 창들(창 클래스 #32770), 앞에 있는 것부터. 창 목록만 훑으므로 아주 빠르다.
    /// 대화 상자가 떴는지는 이것으로 보고, 떠 있을 때만 UI 자동화로 안을 읽는다. UI 자동화로 앱 창까지 훑으면
    /// 웹 편집기가 든 창에서 오래 걸린다.
    /// </summary>
    private static List<IntPtr> DialogWindows()
    {
        var found = new List<IntPtr>();
        var name = new char[DialogClass.Length + 2];
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var process);
            if (process == Environment.ProcessId && NativeMethods.IsWindowVisible(hwnd)
                && NativeMethods.GetClassName(hwnd, name, name.Length) == DialogClass.Length && name.AsSpan(0, DialogClass.Length).SequenceEqual(DialogClass))
                found.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>떠 있는 Win32 대화 상자와 그 안의 단추·입력 칸·글. WPF 창이 아니라 UI 자동화로 읽고 누른다. UI 스레드가 아닌 곳에서 부른다.</summary>
    private static List<Dialog> Win32Dialogs()
    {
        var found = new List<(IntPtr Window, AutomationElement Element)>();
        foreach (var hwnd in DialogWindows())
        {
            try
            {
                found.Add((hwnd, AutomationElement.FromHandle(hwnd)));
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or ArgumentException)
            {
                // 읽으려는 사이에 닫힌 창.
            }
        }
        var dialogs = new List<Dialog>();
        foreach (var (window, element) in found)
        {
            var controls = new List<(string, string)>();
            foreach (AutomationElement child in element.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition))
            {
                var type = child.Current.ControlType;
                if (Dialog.IsButton(child) && child.Current.Name is { Length: > 0 } name) controls.Add(("button", name));
                else if (type == ControlType.Edit) controls.Add(("edit", child.Current.Name ?? ""));
                else if (type == ControlType.Text && child.Current.Name is { Length: > 0 } text) controls.Add(("text", text));
            }
            dialogs.Add(new Dialog(window, element, element.Current.Name, controls));
        }
        return dialogs;
    }
}
