using System.Text.Json;
using System.Text.Json.Nodes;

namespace RoboaEditor.App.Automation;

/// <summary>AI가 보이는 탭의 3D 모델을 읽고(read_model) 돌려 보는(view_model) 도구의 정의. 실제 일은 보기 화면(web/model-viewer의 ask.js)이 한다.</summary>
internal static class ModelTools
{
    public static bool Handles(string tool) => tool is "read_model" or "view_model";

    public static Task<AutomationResult> RunAsync(ViewerPane pane, string tool, JsonElement args) =>
        tool == "read_model" ? pane.ReadModelAsync(args) : pane.ViewModelAsync(args);

    public static IEnumerable<JsonObject> Definitions()
    {
        static JsonObject Of(string type, string description) => new() { ["type"] = type, ["description"] = description };
        static JsonObject Choice(string description, params string[] values) =>
            new() { ["type"] = "string", ["enum"] = new JsonArray([.. values.Select(v => (JsonNode)v)]), ["description"] = description };
        static JsonObject Parts(string description) =>
            new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = description };

        yield return AutomationTools.Tool("read_model",
            "보이는 탭의 3D 모델(STEP·3MF)을 글로 읽습니다. 조립 구조를 번호(#12), 이름, 크기와 가운데 좌표(mm)로 알려 주고, 사용자가 화면에서 고른 부품과 숨긴 부품도 함께 알려 줍니다. " +
            "사용자가 '이 부품'이라고 하면 고른 것을 보면 됩니다. 크기는 축에 나란한 테두리 상자라서 구멍 지름이나 살 두께 같은 치수는 알 수 없습니다. " +
            "부품이 많으면 안쪽을 접어서 주니 part로 그 안을 보거나 find로 찾습니다.",
            new JsonObject
            {
                ["part"] = Of("string", "이 조립품이나 부품만 읽기(번호나 이름)"),
                ["find"] = Of("string", "이름에 이 글이 든 것만 읽기"),
                ["from"] = Of("integer", "이어서 읽을 번호"),
                ["x"] = Of("number", "마지막 view_model 그림에서 짚은 자리(픽셀). y와 함께 주면 거기 보이는 부품을 알려 줌"),
                ["y"] = Of("number", "짚은 자리의 위에서부터 거리(픽셀)"),
            });
        yield return AutomationTools.Tool("view_model",
            "보이는 탭의 3D 모델을 시킨 대로 돌리고 부품을 숨기거나 분해한 뒤 그 모습을 그림으로 돌려줍니다. 사용자가 보는 화면도 똑같이 바뀌고, 바꾼 것은 다음에 부를 때까지 이어집니다. " +
            "아무것도 주지 않으면 지금 보는 그대로 그림만 뜹니다. 부품은 read_model의 번호(#12)나 이름으로 가리킵니다. 시점은 보이는 부품에 맞춰 알아서 맞습니다. " +
            "속을 보려면 케이스를 hide로 숨기거나 only로 그 부품만 봅니다. 파일은 바뀌지 않습니다.",
            new JsonObject
            {
                ["direction"] = Choice("보는 쪽", "iso", "front", "back", "right", "left", "top", "bottom"),
                ["azimuth"] = Of("number", "direction 대신 각도로 정하기: 앞이 0, 오른쪽이 90(도)"),
                ["elevation"] = Of("number", "올려다보면 음수, 내려다보면 양수(-90~90도)"),
                ["hide"] = Parts("숨길 부품이나 조립품. 이름이 같은 것은 모두 숨김"),
                ["show"] = Parts("숨긴 것 가운데 다시 보일 것"),
                ["only"] = Of("string", "이것만 또렷하게 보고 나머지는 흐리게. 빈 글이면 풀기"),
                ["near"] = Of("string", "이것이 화면에 꽉 차게 가까이. 빈 글이면 풀기"),
                ["select"] = Of("string", "강조색으로 짚어 줄 부품. 빈 글이면 풀기"),
                ["explode"] = Of("number", "전체를 분해하는 정도: 0 조립, 1 끝까지"),
                ["explode_axis"] = Choice("벌리는 방향. auto는 모델에 맞는 축(세워 보면 위아래도 세운 모습 기준)", "auto", "front-back", "up-down", "left-right"),
                ["upright"] = Of("boolean", "누워 보이는 모델을 세울지"),
                ["reset"] = Of("boolean", "먼저 처음 열었을 때로 되돌리고 나머지를 적용"),
                ["max_size"] = Of("integer", "그림의 긴 변(픽셀, 기본 1280, 최대 2048)"),
            });
    }
}
