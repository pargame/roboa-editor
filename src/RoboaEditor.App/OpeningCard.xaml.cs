using System.Windows.Controls;

namespace RoboaEditor.App;

/// <summary>파일을 여는 동안 화면 가운데에 파일 이름과 함께 띄우는 안내. 보이는 동안에만 움직인다.</summary>
public partial class OpeningCard : UserControl
{
    public OpeningCard()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => Animate();
    }

    public string FileName
    {
        get => NameText.Text;
        set => NameText.Text = value;
    }

    private void Animate()
    {
        if (!IsVisible)
        {
            Motion.Stop(RingA, RingAScale, RingB, RingBScale, Glow);
            return;
        }
        Motion.Ripple(RingA, RingAScale, TimeSpan.Zero);
        Motion.Ripple(RingB, RingBScale, TimeSpan.FromSeconds(0.9));
        Motion.Sweep(Glow, -80, 200);
    }
}
