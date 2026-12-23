using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace RoboaEditor.App;

/// <summary>
/// 새 버전을 받는 동안 띄우는 작은 창. 받은 비율을 막대와 숫자로 보여 준다.
/// </summary>
internal sealed class UpdateWindow : CardWindow
{
    private readonly TextBlock _detail;
    private readonly Border _fill = new() { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Border _track;
    private double _fraction;

    public UpdateWindow(Version version, NativeMethods.ScreenPoint at) : base(null)
    {
        Title = $"{FileAssociations.DisplayName} 업데이트";
        ShowInTaskbar = true;
        // 앱을 연 모니터의 가운데에 띄운다.
        SourceInitialized += (_, _) => NativeMethods.CenterOnMonitor(new WindowInteropHelper(this).Handle, at);

        _detail = Words("", TextRole.DialogText);
        _fill.SetResourceReference(Border.BackgroundProperty, "AccentGradient");
        _track = new Border { Height = 6, Margin = new Thickness(0, 16, 0, 4), CornerRadius = new CornerRadius(3), Child = _fill };
        _track.SetResourceReference(Border.BackgroundProperty, "ChipBrush");
        _track.SizeChanged += (_, _) => Layout();
        Body.Children.Add(Words($"{FileAssociations.DisplayName} {version}로 업데이트하는 중이에요", TextRole.DialogTitle));
        Body.Children.Add(_detail);
        Body.Children.Add(_track);
        SetProgress(0);
    }

    // 받는 도중에 안내만 사라지지 않게 한다.
    protected override bool ClosesOnEscape => false;

    /// <summary>받은 비율(0~1). 전체 크기를 모르면 null이다. 다른 스레드에서 불러도 된다.</summary>
    public void SetProgress(double? fraction) => Dispatcher.BeginInvoke(() =>
    {
        _fraction = fraction ?? 0;
        _detail.Text = fraction is { } f ? $"새 버전을 받는 중 · {f:P0}" : "새 버전을 받는 중";
        Layout();
    });

    public void SetPreparing() => Dispatcher.BeginInvoke(() =>
    {
        _fraction = 1;
        _detail.Text = "설치를 준비하는 중 · 잠시 뒤 다시 열려요";
        Layout();
    });

    private void Layout() => _fill.Width = Math.Max(0, _track.ActualWidth * _fraction);
}
