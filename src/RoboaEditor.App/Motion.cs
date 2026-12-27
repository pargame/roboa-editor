using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace RoboaEditor.App;

/// <summary>화면에 쓰는 짧은 움직임. 길이와 빠르기를 한곳에서 정해 어디서나 같은 느낌이 나게 한다.</summary>
internal static class Motion
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(220);
    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(280);
    private static readonly IEasingFunction InOut = new CubicEase { EasingMode = EasingMode.EaseInOut };

    /// <summary>창 크기처럼 애니메이션으로 걸 수 없는 것을 미닫이문처럼 움직일 때, 시작하고 elapsed만큼 지난 자리(0~1). Windows에서 움직임 효과를 껐으면 바로 1이다.</summary>
    public static double SlideProgress(TimeSpan elapsed) =>
        !SystemParameters.ClientAreaAnimation || elapsed >= Slide ? 1 : InOut.Ease(elapsed / Slide);

    /// <summary>손에서 놓은 것이 제자리로 미끄러져 들어갈 때의 자리(0~1).</summary>
    public static double SettleProgress(TimeSpan elapsed)
    {
        var length = TimeSpan.FromMilliseconds(150);
        return !SystemParameters.ClientAreaAnimation || elapsed >= length ? 1 : Out.Ease(elapsed / length);
    }

    /// <summary>휠로 굴린 화면이 가려던 자리로 미끄러져 갈 때, 앞 장면에서 elapsed가 지나는 동안 남은 거리 가운데 얼마를 갈지(0~1).</summary>
    public static double GlideProgress(TimeSpan elapsed) =>
        !SystemParameters.ClientAreaAnimation ? 1 : 1 - Math.Exp(-elapsed / TimeSpan.FromMilliseconds(65));

    /// <summary>서서히 나타나게 한다. rise만큼 아래에서 살짝 올라온다(0이면 제자리).</summary>
    public static void FadeIn(FrameworkElement element, double rise = 12)
    {
        // 움직임이 끝나거나 지워져도 보이도록 바탕값을 먼저 1로 둔다.
        element.Opacity = 1;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Short) { EasingFunction = Out });
        if (rise == 0) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(rise, 0, Short) { EasingFunction = Out });
    }

    /// <summary>가운데에서 퍼져 나가며 옅어지는 고리. delay를 달리한 고리를 겹치면 물결처럼 보인다.</summary>
    public static void Ripple(FrameworkElement ring, ScaleTransform scale, TimeSpan delay)
    {
        var period = TimeSpan.FromSeconds(1.8);
        DoubleAnimation Loop(double from, double to) => new(from, to, period)
        {
            BeginTime = delay,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = Out,
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Loop(0.55, 1));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Loop(0.55, 1));
        ring.BeginAnimation(UIElement.OpacityProperty, Loop(0.7, 0));
    }

    /// <summary>막대 안에서 빛이 왼쪽에서 오른쪽으로 계속 지나가게 한다.</summary>
    public static void Sweep(TranslateTransform glow, double from, double to) =>
        glow.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, to, TimeSpan.FromSeconds(1.1))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });

    public static void Stop(params DependencyObject[] targets)
    {
        foreach (var target in targets)
        {
            switch (target)
            {
                case ScaleTransform scale:
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    break;
                case TranslateTransform move:
                    move.BeginAnimation(TranslateTransform.XProperty, null);
                    break;
                case UIElement element:
                    element.BeginAnimation(UIElement.OpacityProperty, null);
                    break;
            }
        }
    }
}
