using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RoboaEditor.App.Automation;

/// <summary>
/// RoboaEditor.exe --mcp로 켜는 MCP 서버. 표준 입출력으로 JSON-RPC(한 줄에 메시지 하나)를 주고받고,
/// 도구 호출은 켜져 있는 앱의 AI 연동 파이프(AutomationServer)로 넘긴다. 앱이 꺼져 있으면 백그라운드에 켜고 붙는다.
/// 이 프로세스는 창을 띄우지 않는다.
/// </summary>
internal static class McpServer
{
    private const string FallbackProtocol = "2025-06-18";
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(90);

    private const string Instructions =
        "로보아 에디터(동영상·사진·문서·표를 보고 고치고 3D 모델을 보는 Windows 앱)를 다룹니다. 사용자의 마우스·키보드는 쓰지 않습니다. " +
        "사용자가 앱을 켜 두었으면 그 앱을 다루고, 꺼져 있으면 사용자에게 보이지 않는 백그라운드에서 따로 켜서 다룹니다(get_state의 background로 구분합니다). " +
        "먼저 get_state와 screenshot으로 지금 화면을 보고, list_controls로 누를 수 있는 것을 확인한 뒤 click·set_text·press_key로 조작합니다. " +
        "저장할지 묻는 창이나 파일 저장 창이 뜨면 list_controls에 대화 상자로 나오니 set_text와 click으로 답합니다. " +
        "문서(한글·Word·마크다운·텍스트·CSV·엑셀)의 내용은 화면을 누르지 말고 read_document로 읽고 edit_document로 고친 뒤 save_document로 저장합니다. PDF는 read_document로 읽기만 합니다. " +
        "사진은 view_image로 보고 edit_image로 고친 뒤(고친 모습을 돌려주니 보고 다듬습니다) save_image로 저장합니다. " +
        "3D 모델(STEP·3MF)은 read_model로 부품의 이름·크기·자리와 사용자가 고른 부품을 읽고, view_model로 돌리거나 숨기거나 분해해 그림으로 봅니다. 보기만 하고 고치지는 못합니다.";

    private static StreamReader? _appReader;
    private static StreamWriter? _appWriter;
    private static NamedPipeClientStream? _appPipe;

    /// <summary>표준 입력이 닫힐 때까지 요청을 처리한다.</summary>
    public static void Run()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        while (input.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonNode? reply;
            try
            {
                reply = Handle(JsonNode.Parse(line)?.AsObject());
            }
            catch (JsonException ex)
            {
                reply = Error(null, -32700, $"JSON을 읽지 못했어요: {ex.Message}");
            }
            if (reply is not null) output.WriteLine(reply.ToJsonString());
        }
        _appPipe?.Dispose();
    }

    private static JsonObject? Handle(JsonObject? message)
    {
        if (message is null) return Error(null, -32600, "요청이 비어 있어요");
        var id = message["id"]?.DeepClone();
        var method = message["method"]?.GetValue<string>();
        // id가 없는 것은 알림이라 답하지 않는다(notifications/initialized 등).
        if (id is null) return null;
        var parameters = message["params"] as JsonObject;
        return method switch
        {
            "initialize" => Result(id, new JsonObject
            {
                ["protocolVersion"] = parameters?["protocolVersion"]?.GetValue<string>() ?? FallbackProtocol,
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                ["serverInfo"] = new JsonObject { ["name"] = "roboa-editor", ["version"] = AppInfo.Version.ToString() },
                ["instructions"] = Instructions,
            }),
            "ping" => Result(id, new JsonObject()),
            "tools/list" => Result(id, new JsonObject { ["tools"] = AutomationTools.Definitions() }),
            "tools/call" => Result(id, Call(parameters)),
            _ => Error(id, -32601, $"모르는 메서드예요: {method}"),
        };
    }

    private static JsonObject Call(JsonObject? parameters)
    {
        var name = parameters?["name"]?.GetValue<string>() ?? "";
        var arguments = parameters?["arguments"]?.DeepClone() ?? new JsonObject();
        JsonObject reply;
        try
        {
            reply = Ask(new JsonObject { ["tool"] = name, ["args"] = arguments });
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or JsonException)
        {
            return new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"로보아 에디터에 닿지 못했어요: {ex.Message}" }),
                ["isError"] = true,
            };
        }
        var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = reply["text"]?.GetValue<string>() ?? "" });
        foreach (var image in reply["images"]?.AsArray() ?? [])
            content.Add(new JsonObject { ["type"] = "image", ["data"] = image!.GetValue<string>(), ["mimeType"] = AutomationResult.MimeOf(image.GetValue<string>()) });
        return new JsonObject { ["content"] = content, ["isError"] = reply["isError"]?.GetValue<bool>() ?? false };
    }

    /// <summary>앱에 요청 하나를 보내고 답을 받는다. 끊겼으면 한 번 다시 붙어 본다.</summary>
    private static JsonObject Ask(JsonObject request)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                EnsureConnected();
                _appWriter!.WriteLine(request.ToJsonString());
                var line = _appReader!.ReadLine() ?? throw new IOException("앱이 연결을 끊었어요");
                return JsonNode.Parse(line)!.AsObject();
            }
            catch (IOException) when (attempt == 0)
            {
                _appPipe?.Dispose();
                _appPipe = null;
            }
        }
    }

    /// <summary>
    /// 사람이 켜 둔 앱이 있으면 그 앱에, 없으면 백그라운드 앱에 붙는다. 둘 다 없으면 백그라운드에 켜고, 창이 떠서 파이프를 열 때까지 기다린다.
    /// </summary>
    private static void EnsureConnected()
    {
        if (_appPipe is { IsConnected: true }) return;
        // 앱이 꺼져 있으면 없는 파이프를 기다리느라 시간을 쓰지 않고 바로 켠다.
        foreach (var name in new[] { AutomationServer.UserPipe, AutomationServer.BackgroundPipe })
            if (IsListening(name) && TryConnect(name, TimeSpan.FromMilliseconds(500))) return;
        BackgroundDesktop.Start(Environment.ProcessPath!, "--automation");
        var deadline = DateTime.UtcNow + StartTimeout;
        while (DateTime.UtcNow < deadline)
            if (TryConnect(AutomationServer.BackgroundPipe, TimeSpan.FromSeconds(2))) return;
        throw new TimeoutException("앱을 켰지만 연결을 받지 않아요");
    }

    // 파이프에 붙어 보지 않고 이름이 있는지만 본다. 붙어 보면 앱이 받은 연결을 하나 써 버린다.
    private static bool IsListening(string name)
    {
        try
        {
            return Directory.EnumerateFiles(@"\\.\pipe\", name).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    private static bool TryConnect(string name, TimeSpan timeout)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        try
        {
            pipe.Connect(timeout);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException)
        {
            pipe.Dispose();
            return false;
        }
        _appPipe = pipe;
        _appReader = new StreamReader(pipe, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
        _appWriter = new StreamWriter(pipe, new UTF8Encoding(false), 1 << 16, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        return true;
    }

    private static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string text) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = text } };
}
