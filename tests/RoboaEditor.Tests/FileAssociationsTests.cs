using RoboaEditor.App;

namespace RoboaEditor.Tests;

public static class FileAssociationsTests
{
    private const string Self = @"C:\Users\someone\AppData\Local\Programs\Viewer\Viewer.exe";

    public static void 설치된_앱은_등록이_없거나_남의_것이거나_버전이_바뀌었을_때만_스스로_등록한다()
    {
        Check.True(FileAssociations.NeedsRegistration(null, Self, null, "1.11.0"));
        // 설치하기 전에 받아서 쓰던 실행 파일이 맡고 있으면 넘겨받는다.
        Check.True(FileAssociations.NeedsRegistration(@"C:\Users\someone\Desktop\Viewer.exe", Self, "1.11.0", "1.11.0"));
        // 대소문자만 다른 경로는 같은 파일이다.
        Check.True(!FileAssociations.NeedsRegistration(Self.ToUpperInvariant(), Self, "1.11.0", "1.11.0"));
        Check.True(FileAssociations.NeedsRegistration(Self, Self, "1.10.1", "1.11.0"));
        Check.True(FileAssociations.NeedsRegistration(Self, Self, null, "1.11.0"));
    }

    public static void 열기_명령에서_실행_파일_경로를_꺼낸다()
    {
        Check.Equal(@"C:\Program Files\App\app.exe", FileAssociations.ExeOf("\"C:\\Program Files\\App\\app.exe\" \"%1\""));
        Check.Equal(@"C:\App\app.exe", FileAssociations.ExeOf(@"C:\App\app.exe %1"));
        Check.True(FileAssociations.ExeOf(null) is null);
        Check.True(FileAssociations.ExeOf("  ") is null);
    }
}
