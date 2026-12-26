using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace RoboaEditor.App;

/// <summary>
/// 오른쪽 AI 채팅을 미닫이문처럼 여닫는다. 열 때는 창을 오른쪽으로 늘려서 보던 내용의 너비를 그대로 두고, 모니터 끝에 닿으면
/// 모자란 만큼만 안쪽으로 연다. 최대화나 전체 화면이면 늘릴 곳이 없으므로 모두 안쪽으로 연다. 닫을 때는 늘렸던 만큼 창을 되돌린다.
/// </summary>
public partial class MainWindow
{
    private Agent.ChatPanel? _chat;
    private bool _chatOpen;
    // 지금 보이는 채팅의 너비와, 그 가운데 창을 늘려서 얻은 너비(물리 픽셀).
    private int _chatShown;
    private int _chatGrown;
    // 이번에 여닫는 동안 창을 늘려 둘 수 있는 한도, 시작한 너비와 시각.
    private int _chatRoom;
    private int _chatFrom;
    private long _chatStarted;
    private bool _chatMoving;
    private bool _chatPlacing;
    // 채팅도 늘린 너비도 없을 때 보던 내용의 너비(WPF 단위).
    private double _paneWidth;

    private double PixelsPerUnit => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>채팅 때문에 늘어난 너비를 뺀 창 너비. 창 크기를 기억하거나 같은 크기의 새 창을 만들 때 쓴다.</summary>
    private double WidthWithoutChat(double width) => Math.Max(MinWidth, width - _chatGrown / PixelsPerUnit);

    /// <summary>채팅에 글을 치는 중인지.</summary>
    internal bool TypingInChat => _chat?.IsKeyboardFocusWithin == true;

    // 사진이나 쪽으로 그린 문서처럼 포커스를 받지 않는 곳을 눌러도 채팅 칸에서 포커스가 빠지게 한다. 누른 것이 포커스를 받는 것이면 이어서 그리로 간다.
    private void LeaveChatOnClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (TypingInChat && !_chat!.Contains(e.OriginalSource)) FocusSelf();
    }

    /// <summary>오른쪽 AI 채팅을 열거나 닫는다. 대화는 닫아도 남아 있다가 다시 열면 이어진다.</summary>
    public void ToggleChat()
    {
        if (_chat is null)
        {
            _chat = new Agent.ChatPanel { HorizontalAlignment = HorizontalAlignment.Left };
            _chat.CloseRequested += ToggleChat;
            _chat.LeaveRequested += TakeKeyboardFocus;
            PreviewMouseDown += LeaveChatOnClick;
            ChatHost.Content = _chat;
        }
        _chatOpen = !_chatOpen;
        _chatRoom = _chatGrown + (_chatOpen ? SpaceOnRight() : 0);
        _chatFrom = _chatShown;
        _chatStarted = Stopwatch.GetTimestamp();
        if (!_chatMoving)
        {
            _chatMoving = true;
            // 움직이는 동안에는 보던 내용의 너비를 정해 두고 채팅이 나머지를 채운다. 둘의 너비를 따로 정하면 창 크기가 바뀌는 순간마다 어긋나 떨린다.
            _paneWidth = Body.ActualWidth - _chatGrown / PixelsPerUnit;
            PaneColumn.Width = new GridLength(Math.Max(0, Body.ActualWidth - _chatShown / PixelsPerUnit));
            ChatColumn.Width = new GridLength(1, GridUnitType.Star);
            ChatHost.Width = double.NaN;
            ChatHost.Visibility = Visibility.Visible;
            // 창이 늘어난 자리가 그려지기 전에 검게 비치지 않게 채팅 바탕색으로 둔다.
            if (FindResource("BarBrush") is SolidColorBrush bar && PresentationSource.FromVisual(this) is HwndSource { CompositionTarget: { } target })
                target.BackgroundColor = bar.Color;
            CompositionTarget.Rendering += OnChatFrame;
        }
        if (_chatOpen) _chat.FocusInput();
        else TakeKeyboardFocus();
    }

    private void OnChatFrame(object? sender, EventArgs e)
    {
        // 창 크기를 바꾸면 WPF가 그 자리에서 다시 그리면서 이 처리기를 또 부른다. 겹쳐 돌면 지난 너비로 덮어써서 떨린다.
        if (_chatPlacing) return;
        var end = _chatOpen ? (int)Math.Round(_chat!.Width * PixelsPerUnit) : 0;
        var progress = Motion.SlideProgress(Stopwatch.GetElapsedTime(_chatStarted));
        ShowChat((int)Math.Round(_chatFrom + (end - _chatFrom) * progress));
        if (progress < 1) return;
        CompositionTarget.Rendering -= OnChatFrame;
        _chatMoving = false;
        ChatHost.Width = _chatShown / PixelsPerUnit;
        ChatColumn.Width = GridLength.Auto;
        PaneColumn.Width = new GridLength(1, GridUnitType.Star);
        if (!_chatOpen) ChatHost.Visibility = Visibility.Collapsed;
    }

    /// <summary>채팅을 shown만큼 보이게 하고, 한도 안에서는 그만큼 창을 늘려 보던 내용의 너비를 지킨다.</summary>
    private void ShowChat(int shown)
    {
        _chatShown = shown;
        _chatPlacing = true;
        GrowWindow(Math.Min(shown, _chatRoom));
        _chatPlacing = false;
        var pane = new GridLength(Math.Max(0, _paneWidth - (shown - _chatGrown) / PixelsPerUnit));
        if (pane != PaneColumn.Width) PaneColumn.Width = pane;
    }

    private void GrowWindow(int grown)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (grown == _chatGrown || WindowState != WindowState.Normal || !NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        var width = Math.Max((int)Math.Ceiling(MinWidth * PixelsPerUnit), rect.Right - rect.Left + grown - _chatGrown);
        _chatGrown = grown;
        NativeMethods.PlaceWindow(hwnd, rect.Left, rect.Top, width, rect.Bottom - rect.Top);
    }

    /// <summary>창 오른쪽에서 모니터 끝(작업 영역)까지 남은 너비.</summary>
    private int SpaceOnRight()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (WindowState != WindowState.Normal || NativeMethods.WorkAreaOf(hwnd) is not { } work || !NativeMethods.GetVisibleRect(hwnd, out var rect)) return 0;
        return Math.Max(0, work.Right - rect.Right);
    }

    /// <summary>최대화한 채로 채팅을 닫았으면 그때는 창을 줄이지 못했으므로, 이전 크기로 돌아왔을 때 줄인다.</summary>
    private void SettleChatWidth()
    {
        if (!_chatOpen && !_chatMoving && _chatGrown > 0) Dispatcher.BeginInvoke(() => { if (!_chatOpen && !_chatMoving) GrowWindow(0); });
    }
}
