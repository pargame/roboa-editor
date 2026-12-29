using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App.Agent;

/// <summary>채팅 창에 보여 줄 것. 대화가 도는 스레드에서 부르므로 받는 쪽이 화면 스레드로 넘긴다.</summary>
internal interface IAgentView
{
    void ShowReply(string text);
    void ShowToolUse(string text);
    void ShowNotice(string text, bool problem);
}

/// <summary>
/// 앱 안 AI 채팅의 대화 하나. Claude에게 MCP와 같은 도구(AutomationTools)를 주고, 도구 요청이 오면 앱 안에서 바로 실행해
/// 결과를 돌려주기를 Claude가 끝낼 때까지 되풀이한다. 대화는 앞에 덧붙이기만 해서, 앞 턴의 생각 블록이 계속 유효하다.
/// </summary>
internal sealed class AgentConversation
{
    // 실제로 쓰는 모델과 안전 분류기가 거절했을 때 이어받을 모델은 회사 서버가 정한다.
    private const string Model = "claude-opus-5-5";
    private const int MaxTokens = 16000;
    // 한 번 물을 때 Claude와 주고받는 횟수의 한도. 도구를 끝없이 부르는 일을 막는다.
    private const int MaxSteps = 60;

    private const string SystemPrompt =
        "당신은 로보아 에디터(동영상·사진·문서·표를 보고 고치고 3D 모델을 보는 Windows 앱) 안의 AI 도우미입니다. 사용자는 이 앱의 옆 채팅 창에서 당신에게 말합니다. " +
        "도구는 지금 이 앱을 직접 다룹니다. 문서(한글·Word·마크다운·텍스트·CSV·엑셀)의 내용은 화면을 누르지 말고 read_document로 읽고 edit_document로 고칩니다. PDF는 read_document로 읽기만 합니다. " +
        "사진은 view_image로 보고 edit_image로 고칩니다. 고치면 결과 그림을 돌려받으니, 자리가 맞는지 보고 어긋났으면 되돌려 다시 합니다. 작은 글씨나 얼굴은 그 부분만 크게 보고 자리를 짚습니다. " +
        "사진에 없는 것을 새로 그리거나 물건을 감쪽같이 지우는 일, 복잡한 배경에서 사람만 오려 내는 일은 할 수 없으니 그렇게 말합니다. " +
        "3D 모델(STEP·3MF)은 read_model로 부품의 이름·크기와 사용자가 고른 부품을 읽고, view_model로 돌리거나 숨기거나 분해해 봅니다. 사용자의 화면도 함께 바뀌니 설명하는 부품을 화면에 보여 주는 데에도 씁니다. 모델을 고치지는 못합니다. " +
        "지금 무엇이 열려 있는지는 get_state로 보고, 화면 모양이 궁금할 때만 screenshot을 씁니다. 단추·메뉴는 list_controls로 확인한 뒤 click·set_text로 다룹니다. " +
        "화면의 단추를 누르는 도구는 화면이 번잡해지니, 문서·사진 도구로 할 수 없는 일(다른 형식으로 바꾸기, 인쇄 등)을 시켰을 때만 씁니다. 글 고치기나 사진 고치기 같은 편집 화면은 켜지 않습니다. " +
        "고친 결과는 저장하지 않은 편집본으로 새 탭에 나타나고 원본은 그대로입니다. 저장은 사용자가 직접 하니 저장하겠다고 하거나 저장했다고 말하지 않습니다. 저장해 달라고 하면 아래쪽의 [원본에 저장]이나 [새 파일로 저장]을 누르면 된다고 알려 줍니다. " +
        "답은 한국어로, 사용자가 이해하기 쉬운 말로 짧게 합니다. 무엇을 했는지와 결과를 말하고, 도구 이름이나 내부 주소(p3, L2 같은 것)는 꼭 필요할 때만 씁니다.";

    private static readonly IReadOnlyDictionary<string, string> ToolLabels = new Dictionary<string, string>
    {
        ["get_state"] = "지금 상태 보기",
        ["screenshot"] = "화면 보기",
        ["open_files"] = "파일 열기",
        ["list_controls"] = "단추 살펴보기",
        ["click"] = "누르기",
        ["set_text"] = "글 넣기",
        ["press_key"] = "키 누르기",
        ["tab"] = "탭 다루기",
        ["set_value"] = "값 바꾸기",
        ["go_to_page"] = "쪽 넘기기",
        ["stamp"] = "도장 다루기",
        ["read_document"] = "문서 읽기",
        ["edit_document"] = "문서 고치기",
        ["view_image"] = "사진 보기",
        ["edit_image"] = "사진 고치기",
        ["read_model"] = "3D 모델 읽기",
        ["view_model"] = "3D 모델 보기",
    };

    private static readonly Lazy<List<BetaToolUnion>> Tools = new(BuildTools);

    private readonly List<BetaMessageParam> _messages = [];

    /// <summary>사용자의 말 하나를 보내고 Claude가 답을 마칠 때까지 돈다. 멈추면 OperationCanceledException.</summary>
    public async Task SendAsync(string text, IAgentView view, CancellationToken token)
    {
        var client = AgentAccount.CreateClient();
        _messages.Add(new BetaUserMessageParam { Content = text });
        for (var step = 0; step < MaxSteps; step++)
        {
            var response = await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = Model,
                MaxTokens = MaxTokens,
                System = SystemPrompt,
                Tools = Tools.Value,
                Messages = _messages,
                OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
                CacheControl = new BetaCacheControlEphemeral(),
            }, token);

            var uses = new List<BetaToolUseBlock>();
            foreach (var block in response.Content)
            {
                if (block.TryPickText(out var reply) && reply.Text.Trim() is { Length: > 0 } said) view.ShowReply(said);
                else if (block.TryPickToolUse(out var use)) uses.Add(use);
            }
            // 받은 블록은 그대로 돌려보낸다. 생각 블록을 고치거나 빼면 다음 요청이 거절된다.
            _messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });

            var stop = response.StopReason?.Raw();
            if (stop == "pause_turn") continue;
            if (stop == "refusal")
            {
                view.ShowNotice("이 요청은 Claude가 답하지 않기로 했어요.", true);
                return;
            }
            if (stop == "max_tokens")
            {
                // 잘린 도구 요청은 실행하지 않는다. 대화를 이어 갈 수 있게 결과 자리만 채운다.
                if (uses.Count > 0) _messages.Add(new BetaUserMessageParam { Content = uses.Select(u => (BetaContentBlockParam)Result(u.ID, "답이 너무 길어서 잘렸어요. 나눠서 다시 해 주세요.", true)).ToList() });
                view.ShowNotice("답이 너무 길어서 중간에 끊겼어요.", true);
                return;
            }
            if (stop != "tool_use" || uses.Count == 0) return;

            var results = new List<BetaContentBlockParam>();
            foreach (var use in uses)
            {
                if (token.IsCancellationRequested)
                {
                    results.Add(Result(use.ID, "사용자가 멈췄어요.", true));
                    continue;
                }
                view.ShowToolUse(Describe(use));
                var args = JsonSerializer.SerializeToElement(use.Input);
                var outcome = await Task.Run(() =>
                {
                    AutomationTools.FromChat.Value = true;
                    return AutomationTools.Execute(use.Name, args);
                }, CancellationToken.None);
                results.Add(Result(use.ID, outcome));
            }
            _messages.Add(new BetaUserMessageParam { Content = results });
            token.ThrowIfCancellationRequested();
        }
        view.ShowNotice("일이 길어져서 여기서 멈췄어요. 이어서 하려면 다시 말해 주세요.", true);
    }

    /// <summary>Claude에게 보낼 수 없을 때 사람이 알아들을 말. 모르는 오류면 null.</summary>
    public static string? Explain(Exception error) => error switch
    {
        AnthropicUnauthorizedException => "로그인이 끝났어요. 다시 로그인해 주세요.",
        AnthropicRateLimitException => "요청이 너무 많아서 잠시 막혔어요. 조금 뒤 다시 해 주세요.",
        AnthropicOverloadedException => "Claude 쪽이 지금 바빠요. 조금 뒤 다시 해 주세요.",
        AnthropicIOException or HttpRequestException => "회사 서버에 닿지 못했어요. 인터넷 연결을 확인해 주세요.",
        // 하루 한도를 다 쓴 것처럼 회사 서버가 막은 까닭은 서버가 우리말로 적어 보낸다.
        AnthropicServiceException { ApiMessage: { Length: > 0 } said } => said,
        AnthropicApiException api => $"Claude가 요청을 받지 않았어요: {api.Message}",
        _ => null,
    };

    private static string Describe(BetaToolUseBlock use)
    {
        var label = ToolLabels.TryGetValue(use.Name, out var known) ? known : use.Name;
        string? Arg(string name) => use.Input.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var detail = use.Name switch
        {
            "click" or "set_text" or "set_value" => Arg("target"),
            "stamp" => Arg("image") ?? Arg("action"),
            "press_key" => Arg("key"),
            "open_files" when use.Input.TryGetValue("paths", out var paths) && paths.ValueKind == JsonValueKind.Array
                => string.Join(", ", paths.EnumerateArray().Select(p => Path.GetFileName(p.GetString() ?? ""))),
            _ => null,
        };
        return detail is { Length: > 0 } ? $"{label}: {detail}" : label;
    }

    private static BetaToolResultBlockParam Result(string id, string text, bool error) =>
        new() { ToolUseID = id, Content = text, IsError = error };

    private static BetaToolResultBlockParam Result(string id, AutomationResult outcome)
    {
        if (outcome.Images.Count == 0) return Result(id, outcome.Text, outcome.IsError);
        var parts = new List<Block> { new BetaTextBlockParam { Text = outcome.Text } };
        foreach (var image in outcome.Images)
            parts.Add(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = image, MediaType = AutomationResult.MimeOf(image) } });
        return new() { ToolUseID = id, Content = parts, IsError = outcome.IsError };
    }

    /// <summary>MCP 서버가 알리는 도구 정의를, 저장하는 도구만 빼고 그대로 Claude API의 도구로 옮긴다.</summary>
    internal static List<BetaToolUnion> BuildTools()
    {
        var tools = new List<BetaToolUnion>();
        foreach (var node in AutomationTools.Definitions())
        {
            if (node is not JsonObject definition || AutomationTools.IsSaving(definition["name"]!.GetValue<string>())) continue;
            var schema = definition["inputSchema"] as JsonObject;
            var properties = new Dictionary<string, JsonElement>();
            foreach (var (name, value) in schema?["properties"] as JsonObject ?? [])
                properties[name] = JsonSerializer.SerializeToElement(value);
            tools.Add(new BetaTool
            {
                Name = definition["name"]!.GetValue<string>(),
                Description = definition["description"]?.GetValue<string>(),
                InputSchema = new InputSchema
                {
                    Properties = properties,
                    Required = (schema?["required"] as JsonArray)?.Select(r => r!.GetValue<string>()).ToList(),
                },
            });
        }
        return tools;
    }
}
