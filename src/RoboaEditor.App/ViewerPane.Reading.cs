using System.IO;
using System.Windows.Controls;
using System.Windows.Input;

namespace RoboaEditor.App;

/// <summary>
/// 미리보기를 만들 수 있는 문서(마크다운)를 쪽으로 끊지 않고 한 장으로 이어서 보는 화면. 글 고치기의 미리보기 칸을 원문 없이 펴서 쓴다.
/// 쪽으로 그린 문서도 아래에 함께 있어서 인쇄, 다른 형식으로 저장은 그것으로 하고, 도장을 넣는 동안과 넣은 도장이 남아 있는 동안에는 쪽 보기를 보인다.
/// </summary>
public partial class ViewerPane
{
    private const double ReadingLineStep = 48;

    // 이어서 보여 줄 글. 이어 보기를 하지 않는 문서면 null.
    private string? _readingText;
    private bool _readingShown;

    /// <summary>문서를 이어 보기로 보여 줄 때인지.</summary>
    private bool Reading => _readingText is not null && _kind == MediaKind.Document && !TextEditing && !StampMode && _stamps.Count == 0;

    private ScrollViewer? ReadingScroll => FindChild<ScrollViewer>(TextPreview);

    /// <summary>이어 보기로 보여 줄 글을 읽는다. 이어 볼 수 없는 형식이거나 읽지 못하면 null이고, 그때는 쪽 보기로 연다.</summary>
    private async Task<string?> ReadForReadingAsync(string path)
    {
        var extension = Path.GetExtension(path);
        if (_plugins.FindPreview(extension) is null || _plugins.FindText(extension) is not { } format) return null;
        try
        {
            return (await Task.Run(() => format.ReadText(path))).Text;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return null;
        }
    }

    /// <summary>이어 보기를 켜고 끌 때가 되었으면 화면을 바꾼다. 쪽 보기로 바꿀 때는 보던 자리의 쪽을 그린다.</summary>
    private void UpdateReadingSurface()
    {
        var reading = Reading;
        if (reading == _readingShown) return;
        _readingShown = reading;
        if (TextEditing) return;
        ShowTextPreview(reading);
        if (!reading) _ = RenderPageAsync();
        else if (TextPreview.Document is null) RefreshTextPreview();
    }

    /// <summary>보고 있는 자리가 전체에서 어디쯤인지로 지금 쪽을 정한다. 도장과 쪽 저장이 이 쪽을 쓴다.</summary>
    private void FollowReading(ScrollChangedEventArgs e)
    {
        var end = e.ExtentHeight - e.ViewportHeight;
        // 긴 문서는 높이가 조금씩 늘어나므로, 아직 닿지 못한 자리로 가는 중이면 가려던 자리를 지킨다.
        if (e.ExtentHeightChange != 0) PlaceTextPreview();
        else if (e.VerticalChange != 0 && !(_previewOffset > e.VerticalOffset && e.VerticalOffset >= end - 1 && e.VerticalChange > 0))
            _previewOffset = e.VerticalOffset;
        if (_document is { } document && end > 0) _page = (int)Math.Round(e.VerticalOffset / end * (document.PageCount - 1));
    }

    private void ReadPage(int page)
    {
        if (_document is not { } document || ReadingScroll is not { } scroll) return;
        _page = page;
        _previewOffset = document.PageCount > 1 ? scroll.ScrollableHeight * page / (document.PageCount - 1) : 0;
        scroll.ScrollToVerticalOffset(_previewOffset);
    }

    private bool HandleReadingKey(Key key)
    {
        if (ReadingScroll is not { } scroll || KeyModifiers.Current.HasFlag(ModifierKeys.Control)) return false;
        switch (key)
        {
            case Key.Up: scroll.ScrollToVerticalOffset(scroll.VerticalOffset - ReadingLineStep); return true;
            case Key.Down: scroll.ScrollToVerticalOffset(scroll.VerticalOffset + ReadingLineStep); return true;
            case Key.Left: scroll.PageUp(); return true;
            case Key.Right: scroll.PageDown(); return true;
            case Key.Space when KeyModifiers.Current.HasFlag(ModifierKeys.Shift): scroll.PageUp(); return true;
            case Key.Space: scroll.PageDown(); return true;
            case Key.Home: scroll.ScrollToHome(); return true;
            case Key.End: scroll.ScrollToEnd(); return true;
            default: return false;
        }
    }
}
