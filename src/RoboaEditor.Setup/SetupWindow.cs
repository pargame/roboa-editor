using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RoboaEditor.Setup;

/// <summary>설치하고 지우는 동안 띄우는 작은 창 하나. 고를 것 없이 바로 시작하고, 얼마나 됐는지 보여 준다.</summary>
internal sealed class SetupWindow : Window
{
    // 앱이 업데이트하며 넘긴, 창을 띄울 모니터의 한 점("x,y")
    private const string OpenAtVariable = "ROBOA_EDITOR_OPEN_AT";

    private static readonly bool Dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
    private static readonly Brush Back = Paint(Dark ? "#1F1F23" : "#FFFFFF");
    private static readonly Brush Ink = Paint(Dark ? "#F3F3F5" : "#1C1D21");
    private static readonly Brush Faint = Paint(Dark ? "#B0B0B9" : "#5E616B");
    private static readonly Brush Chip = Paint(Dark ? "#38383E" : "#EEEFF3");
    private static readonly Brush Accent = Paint(Dark ? "#4CC2FF" : "#0A6CCB");
    private static readonly Brush OnAccent = Paint(Dark ? "#0B0B10" : "#FFFFFF");

    private readonly TextBlock _heading = new() { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Ink };
    private readonly TextBlock _detail = new() { FontSize = 13, Foreground = Faint, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _bar = new() { Height = 6, Maximum = 1, Margin = new Thickness(0, 18, 0, 0), BorderThickness = new Thickness(0), Background = Chip, Foreground = Accent };
    private readonly CheckBox _option = new() { Foreground = Ink, FontSize = 13, Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0), Visibility = Visibility.Collapsed };
    private bool _working;

    private SetupWindow(string heading)
    {
        // 그림이 단순해서 그래픽 카드를 준비하는 시간이 더 길다.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Title = Installation.DisplayName;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Back;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic");
        _heading.Text = heading;
        var body = new StackPanel { Margin = new Thickness(28, 26, 28, 28) };
        foreach (var element in new UIElement[] { _heading, _detail, _bar, _option, _buttons }) body.Children.Add(element);
        Content = body;
        using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(SetupWindow).Assembly.Location))
            Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        SourceInitialized += (_, _) =>
        {
            var on = Dark ? 1 : 0;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
        };
        ContentRendered += (_, _) => CenterOnHandedMonitor();
        // 하던 일이 반쯤 된 채로 끝나지 않게 한다.
        Closing += (_, e) => e.Cancel = _working;
    }

    /// <summary>앱을 설치한다. 다 되면 창을 띄운 채 돌려주고, 사람이 그만두면 null.</summary>
    public static SetupWindow Install()
    {
        var window = new SetupWindow($"{Installation.DisplayName}를 준비하고 있어요");
        var done = false;
        async void Work()
        {
            window.Begin("연결하는 중");
            try
            {
                await Task.Run(() => Installer.Install((text, share) => window.Dispatcher.BeginInvoke(() => window.Show(text, share))));
                done = true;
                window.Begin("여는 중 · 처음 켤 때는 조금 걸려요");
                window._working = false;
                window.Leave();
            }
            catch (Exception ex) when (ex is IOException or WebException or UnauthorizedAccessException or InvalidDataException)
            {
                window.Ask($"설치하지 못했어요. 인터넷 연결을 확인하고 다시 해 주세요.\n{ex.Message}", ("닫기", window.Close), ("다시 하기", Work));
            }
        }
        window.Loaded += (_, _) => Work();
        window.Pump();
        return done ? window : null;
    }

    /// <summary>앱이 뜨기를 기다리는 동안 띄울 창. StayUntil이 화면에 올린다.</summary>
    public static SetupWindow Opening()
    {
        var window = new SetupWindow($"{Installation.DisplayName}를 열고 있어요");
        window.Begin("처음 켤 때는 조금 걸려요");
        window._working = false;
        return window;
    }

    /// <summary>지울지 묻고 앱을 지운다. 지웠으면 true.</summary>
    public static bool Uninstall()
    {
        var window = new SetupWindow($"{Installation.DisplayName}를 제거할까요?");
        var removed = false;
        async void Work()
        {
            var settings = window._option.IsChecked == true;
            window._option.Visibility = Visibility.Collapsed;
            window.Begin("제거하는 중");
            try
            {
                removed = await Task.Run(() => Uninstaller.Remove(settings));
                if (removed)
                {
                    window._heading.Text = "제거했어요";
                    window.Ask(settings ? "설정과 도장도 함께 지웠어요." : "설정과 도장은 남겨 두었어요. 다시 설치하면 그대로 쓸 수 있어요.", ("닫기", window.Close));
                }
                else window.Ask("앱이 켜져 있어요. 하던 일을 저장하고 창을 닫은 뒤 다시 해 주세요.", ("취소", window.Close), ("다시 하기", Work));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                window.Ask($"다 지우지 못했어요. 잠시 뒤 다시 해 주세요.\n{ex.Message}", ("닫기", window.Close), ("다시 하기", Work));
            }
        }
        window._option.Content = "설정과 도장도 지우기";
        window._option.Visibility = Visibility.Visible;
        window.Ask("연결해 둔 파일은 다른 앱으로 열리게 돼요.", ("취소", window.Close), ("제거", Work));
        window.Pump();
        return removed;
    }

    /// <summary>ready가 될 때까지 창을 그대로 둔다. 그동안에도 화면은 움직인다.</summary>
    public void StayUntil(Func<bool> ready, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (!ready() && DateTime.UtcNow < until) return;
            timer.Stop();
            Close();
        };
        timer.Start();
        Pump();
    }

    private DispatcherFrame _frame;

    private void Pump()
    {
        _frame = new DispatcherFrame();
        Closed += (_, _) => Leave();
        Show();
        Dispatcher.PushFrame(_frame);
    }

    private void Leave() => _frame.Continue = false;

    private void Begin(string text)
    {
        _working = true;
        _buttons.Visibility = Visibility.Collapsed;
        _bar.Visibility = Visibility.Visible;
        _bar.IsIndeterminate = true;
        _detail.Text = text;
    }

    private void Show(string text, double share)
    {
        _bar.IsIndeterminate = false;
        _bar.Value = share;
        _detail.Text = $"{text} · {share:P0}";
    }

    private void Ask(string text, params (string Text, Action Do)[] choices)
    {
        _working = false;
        _bar.Visibility = Visibility.Collapsed;
        _detail.Text = text;
        _buttons.Children.Clear();
        foreach (var (label, action) in choices)
        {
            var main = _buttons.Children.Count == choices.Length - 1;
            var button = new Button
            {
                Content = label, MinWidth = 88, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0), FontSize = 13,
                BorderThickness = new Thickness(0), Background = main ? Accent : Chip, Foreground = main ? OnAccent : Ink, IsDefault = main, IsCancel = !main,
            };
            button.Click += (_, _) => action();
            _buttons.Children.Add(button);
        }
        _buttons.Visibility = Visibility.Visible;
    }

    private void CenterOnHandedMonitor()
    {
        var parts = (Environment.GetEnvironmentVariable(OpenAtVariable) ?? "").Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var x) || !int.TryParse(parts[1], out var y)) return;
        var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(x, y)).WorkingArea;
        var handle = new WindowInteropHelper(this).Handle;
        // 배율이 다른 모니터로 가면 크기가 바뀌므로, 먼저 옮기고 그 크기로 가운데를 잡는다.
        const uint noSize = 0x1, noOrder = 0x4;
        SetWindowPos(handle, IntPtr.Zero, area.X, area.Y, 0, 0, noSize | noOrder);
        GetWindowRect(handle, out var rect);
        SetWindowPos(handle, IntPtr.Zero, area.X + (area.Width - (rect.Right - rect.Left)) / 2, area.Y + (area.Height - (rect.Bottom - rect.Top)) / 2, 0, 0, noSize | noOrder);
    }

    private static Brush Paint(string color) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);
}
