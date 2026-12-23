using System.IO;
using System.Text.Json;

namespace RoboaEditor.App;

/// <summary>사용자가 바꾼 설정. 사용자별 폴더의 settings.json에 두고, 파일이 없거나 읽지 못하면 기본값을 쓴다.</summary>
internal sealed class Settings
{
    private static readonly string FilePath = Path.Combine(AppInfo.DataFolder, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Current { get; } = Load();

    /// <summary>켤 때 새 버전을 확인해서 업데이트할지.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>화면 테마의 키(Themes.Choices). 기본은 Windows 설정을 따라가는 시스템이고, 모르는 값도 시스템으로 본다.</summary>
    public string Theme { get; set; } = Themes.SystemKey;

    /// <summary>파일을 열 때 이미 떠 있는 창의 새 탭이 아니라 새 창에 열지.</summary>
    public bool OpenInNewWindow { get; set; }

    /// <summary>마지막으로 닫은 창이 있던 모니터를 가리키는 점("x,y", 물리 픽셀). 다음에 켤 때 이 모니터에 띄운다. 없으면 null.</summary>
    public string? WindowMonitor { get; set; }

    /// <summary>확장자마다 마지막으로 연 창의 모양. 플러그인을 다 읽기 전에 창을 띄울 때 쓴다.</summary>
    public Dictionary<string, string> WindowShapes { get; set; } = [];

    /// <summary>구간 잘라 저장에서 마지막으로 고른 형식("gif" 또는 "mp4"), GIF의 초당 프레임과 가로 크기(0이면 원본).</summary>
    public string ClipFormat { get; set; } = "gif";
    public int ClipFps { get; set; } = 15;
    public int ClipWidth { get; set; } = 480;

    /// <summary>메뉴에서 꺼내 조작 막대에 단추로 둔 항목의 이름(왼쪽부터).</summary>
    public List<string> PinnedMenu { get; set; } = [];

    /// <summary>AI 채팅의 회사 로그인 출입증과 계정. 출입증은 이 Windows 사용자만 풀 수 있게 암호화한 값(AgentAccount)이고, 로그인하지 않았으면 null.</summary>
    public string? AgentToken { get; set; }
    public string? AgentEmail { get; set; }

    private static Settings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    /// <summary>저장하지 못했으면 false. 그때도 이번 실행에서는 바꾼 값을 쓴다.</summary>
    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(AppInfo.DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
