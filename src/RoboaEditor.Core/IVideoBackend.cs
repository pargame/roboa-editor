using System.Windows;

namespace RoboaEditor.Core;

/// <summary>
/// 동영상·음악 재생 엔진. 시간 단위는 모두 초다.
/// 이벤트는 엔진 내부 스레드에서 올라올 수 있으므로 앱이 UI 스레드로 넘겨서 처리한다.
/// </summary>
public interface IVideoBackend : IPlugin, IDisposable
{
    /// <summary>Extensions 가운데 소리만 있는 형식(음악). 이전·다음 파일을 넘길 때 동영상과 섞지 않는 데 쓴다.</summary>
    IReadOnlyCollection<string> AudioExtensions => [];

    /// <summary>포인터가 영상 위에 이만큼 멈춰 있으면 엔진이 제 창의 포인터를 숨긴다. 앱도 전체 화면의 조작 막대를 이때 함께 숨긴다.</summary>
    static readonly TimeSpan PointerIdle = TimeSpan.FromSeconds(2.5);

    /// <summary>영상이 그려질 화면. 앱이 창에 한 번만 붙이고 계속 재사용한다.</summary>
    FrameworkElement View { get; }

    void Open(string path);
    void Stop();

    bool IsPaused { get; set; }
    double Position { get; }
    double Duration { get; }
    void Seek(double seconds, bool relative);

    /// <summary>0~100.</summary>
    double Volume { get; set; }
    bool IsMuted { get; set; }
    double Speed { get; set; }

    event EventHandler<string>? Failed;
    event EventHandler? Clicked;
    event EventHandler? DoubleClicked;

    /// <summary>위로 굴리면 +1, 아래로 굴리면 -1.</summary>
    event EventHandler<int>? Wheel;
}
