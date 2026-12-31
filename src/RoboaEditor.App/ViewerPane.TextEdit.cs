using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using System.Xml;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 문서의 글을 고치는 화면. 쪽으로 그린 문서 위에 입력 화면을 덮어 고치고, 고치기를 끝내면 저장한 내용으로 문서를 다시 그린다.
/// 텍스트·마크다운은 원문을 통째로 입력 상자 하나에(ITextDocumentFormat), 한글·Word처럼 서식이 있는 문서는 문단마다 입력 칸 하나에
/// (IParagraphDocumentFormat) 담는다. 읽고 쓰는 일은 문서 플러그인이 한다.
/// </summary>
public partial class ViewerPane
{
    // 지금 보는 문서를 고칠 수 있게 해 주는 형식. 둘 중 많아야 하나만 있고, 고칠 수 없는 문서면 둘 다 null.
    private ITextDocumentFormat? _textFormat;
    private IParagraphDocumentFormat? _paragraphFormat;
    // 고치는 중인 원문 또는 문단들. 고치는 중이 아니면 둘 다 null.
    private TextDocument? _textDocument;
    private ParagraphDocument? _paragraphDocument;
    private List<ParagraphLine> _paragraphLines = [];
    private bool _textDirty;
    // 고치는 동안 저장한 적이 있어서, 끝낼 때 문서를 다시 그려야 하는지.
    private bool _textSaved;
    private bool _fillingText;
    // 고치는 글을 옆에 미리 보여 줄 형식. 마크다운만 있고, 없으면 원문 입력 상자만 쓴다.
    private ITextPreviewFormat? _previewFormat;
    private DispatcherTimer? _previewTimer;
    private DispatcherTimer? _previewWidthTimer;
    // 미리보기를 다시 그리기 전에 보던 자리.
    private double _previewOffset;
    // 칠 때마다 다시 그리지 않고 손을 멈추면 그린다.
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(300);

    private bool TextEditing => _textDocument is not null || _paragraphDocument is not null;
    // 편집기로 보고 있는 문서는 편집기에서 고치므로 여기 고치기 화면은 쓰지 않는다.
    private bool CanEditText => !_webActive && (_textFormat is not null || _paragraphFormat is not null);

    private static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or XmlException;

    // 편집본은 고친 결과만 보여 주고, 사용자가 글 고치기를 켜면 원문 칸을 편다.
    private bool _draftSource;

    /// <summary>원문 입력 상자가 화면에 나와 있는지.</summary>
    private bool TextSourceShown => TextEditing && (!_draft || _draftSource || _previewFormat is null);

    private async Task SetTextEditingAsync(bool on)
    {
        if (on == TextEditing)
        {
            RefreshPins();
            return;
        }
        // 편집본과 붙여 넣은 글은 고치는 글 말고는 보여 줄 것이 없다.
        if (!on && (_draft || _temporary is not null))
        {
            RefreshPins();
            return;
        }
        if (!on)
        {
            if (AskLeave(EditedText, () => _ = SetTextEditingAsync(false)) != Leave.Go)
            {
                RefreshPins();
                return;
            }
            var reload = _textSaved;
            var offset = ReadingScroll?.VerticalOffset ?? 0;
            ClearTextEdit();
            UpdateTextEditUi();
            _previewOffset = offset;
            if (reload) await ReloadDocumentAsync();
            return;
        }

        RefreshPins();
        if (!CanEditText || _currentPath is not { } path || _kind != MediaKind.Document) return;
        // 얹어 둔 도장은 쪽 위치에 묶여 있어서 글이 바뀌면 어긋난다. 먼저 저장할지 묻고 걷어 낸다.
        if (AskLeave(EditedStamp, () => _ = SetTextEditingAsync(true)) != Leave.Go) return;
        ClearStamps();
        ShowStampPanel(false);
        TextDocument? text = null;
        ParagraphDocument? paragraphs = null;
        try
        {
            if (_textFormat is { } plain) text = await Task.Run(() => plain.ReadText(path));
            else if (_paragraphFormat is { } rich) paragraphs = await Task.Run(() => rich.ReadParagraphs(path));
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            ShowStatus($"글을 읽지 못했어요: {ex.Message}");
            return;
        }
        if (path != _currentPath || _kind != MediaKind.Document || TextEditing) return;

        _textDirty = false;
        _textSaved = false;
        if (text is not null)
        {
            _textDocument = text;
            _fillingText = true;
            // 되돌리기 기록을 비워서, 다른 파일에서 고친 것이 되돌려지지 않게 한다.
            TextEditBox.IsUndoEnabled = false;
            TextEditBox.Text = text.Text;
            TextEditBox.IsUndoEnabled = true;
            _fillingText = false;
            ShowTextPreview(_previewFormat is not null);
            RefreshTextPreview();
            UpdateTextEditUi();
            Motion.FadeIn(TextEditHost, rise: 8);
            TextEditBox.CaretIndex = 0;
            TextEditBox.ScrollToHome();
            if (!Automation.AutomationTools.SuppressFocus) Keyboard.Focus(TextEditBox);
        }
        else if (paragraphs is not null)
        {
            _paragraphDocument = paragraphs;
            _paragraphLines = paragraphs.Paragraphs.Select((line, index) => new ParagraphLine(index + 1, line, MarkTextDirty)).ToList();
            ParagraphList.ItemsSource = _paragraphLines;
            UpdateTextEditUi();
            Motion.FadeIn(ParagraphEditHost, rise: 8);
            // 입력 칸은 화면에 놓인 뒤에야 생긴다.
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (_paragraphDocument is not null) ParagraphList.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            });
        }
    }

    private void OnTextEditChanged(object sender, TextChangedEventArgs e)
    {
        MarkTextDirty();
        ScheduleTextPreview();
    }

    /// <summary>미리보기 칸을 펴거나 접는다. 펼 때는 원문과 반씩 나눈다.</summary>
    private void ShowTextPreview(bool on)
    {
        TextPreview.Visibility = TextPreviewSplitter.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        // 편집본은 고친 결과만 보인다.
        var source = !on || TextSourceShown;
        TextEditBox.Visibility = source ? Visibility.Visible : Visibility.Collapsed;
        if (!source) TextPreviewSplitter.Visibility = Visibility.Collapsed;
        TextSourceColumn.MinWidth = source ? 160 : 0;
        TextSourceColumn.Width = source ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        TextPreviewColumn.Width = on ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        TextPreviewColumn.MinWidth = on ? 160 : 0;
    }

    private void ScheduleTextPreview()
    {
        if (_fillingText || _previewFormat is null || _textDocument is null) return;
        if (_previewTimer is null)
        {
            _previewTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = PreviewDelay };
            _previewTimer.Tick += (_, _) => RefreshTextPreview();
        }
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    /// <summary>입력 상자의 글로 미리보기를 다시 그린다. 보던 자리는 그대로 둔다.</summary>
    private void RefreshTextPreview()
    {
        _previewTimer?.Stop();
        if (_previewFormat is not { } format || _currentPath is not { } path) return;
        if ((_textDocument is not null ? TextEditBox.Text : _readingText) is not { } text) return;
        FlowDocument document;
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        try
        {
            // 이미 그려 둔 미리보기가 있으면 바뀐 곳만 고친다. 긴 문서를 통째로 다시 그리면 화면이 한참 멈춘다.
            document = TextPreview.Document is { } shown ? format.UpdatePreview(shown, text, folder) : format.BuildPreview(text, folder);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowStatus($"미리보기를 그리지 못했어요: {ex.Message}");
            return;
        }
        if (document == TextPreview.Document) return;
        FitPreviewWidth(document);
        // 문서를 바꾸면 스크롤이 맨 위로 돌아가므로, 새 문서가 자리를 잡는 대로 보던 자리로 되돌린다.
        _previewOffset = FindChild<ScrollViewer>(TextPreview)?.VerticalOffset ?? 0;
        TextPreview.Document = document;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (TextPreview.Document == document) PlaceTextPreview();
        });
    }

    /// <summary>
    /// 미리보기 문서의 너비는 보는 칸 너비에 묶어 두고, 창 크기를 바꾸는 동안에는 그대로 두었다가 손을 멈추면 새 너비로 한 번만 다시 그린다.
    /// 너비를 칸에 맡기면 긴 문서는 너비가 바뀔 때마다 줄을 처음부터 다시 나누느라 끄는 내내 화면이 멈춘다.
    /// </summary>
    private void OnTextPreviewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || TextPreview.Document is not { } document) return;
        if (e.PreviousSize.Width <= 0 || double.IsNaN(document.PageWidth))
        {
            FitPreviewWidth(document);
            return;
        }
        if (_previewWidthTimer is null)
        {
            _previewWidthTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = PreviewDelay };
            _previewWidthTimer.Tick += (_, _) =>
            {
                _previewWidthTimer.Stop();
                if (TextPreview.Document is { } shown) FitPreviewWidth(shown);
            };
        }
        _previewWidthTimer.Stop();
        _previewWidthTimer.Start();
    }

    /// <summary>미리보기 문서 너비를 지금 칸 너비(세로 스크롤 막대를 뺀 만큼, 확대한 배율로 나눠 문서가 정한 최대 너비까지)로 맞추고, 칸이 더 넓으면 가운데에 둔다.</summary>
    private void FitPreviewWidth(FlowDocument document)
    {
        if (TextPreview.ActualWidth <= 0) return;
        var room = Math.Max(100, (TextPreview.ActualWidth - SystemParameters.VerticalScrollBarWidth) * 100 / TextPreview.Zoom);
        var width = double.IsNaN(document.MaxPageWidth) ? room : Math.Min(room, document.MaxPageWidth);
        var side = (room - width) / 2 * TextPreview.Zoom / 100;
        if (ReadingScroll is { } scroll) scroll.Padding = new Thickness(side, 0, side, 0);
        if (Math.Abs(document.PageWidth - width) > 0.5 || double.IsNaN(document.PageWidth)) document.PageWidth = width;
    }

    private void OnTextEditScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0) PlaceTextPreview();
    }

    /// <summary>긴 문서는 미리보기가 조금씩 자리를 잡아 높이가 늘어나므로, 늘어날 때마다 자리를 다시 맞춘다.</summary>
    private void OnTextPreviewScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Reading) FollowReading(e);
        else if (e.ExtentHeightChange != 0) PlaceTextPreview();
    }

    /// <summary>
    /// 원문에서 보고 있는 자리와 같은 비율의 자리로 미리보기를 옮긴다.
    /// 원문이 한 화면에 다 들어가서 비율을 잴 수 없으면, 다시 그리기 전에 보던 자리에 둔다.
    /// </summary>
    private void PlaceTextPreview()
    {
        if (TextPreview.Visibility != Visibility.Visible || FindChild<ScrollViewer>(TextPreview) is not { } target) return;
        if (!Reading && FindChild<ScrollViewer>(TextEditBox) is { ScrollableHeight: > 0 } source)
            target.ScrollToVerticalOffset(source.VerticalOffset / source.ScrollableHeight * target.ScrollableHeight);
        else target.ScrollToVerticalOffset(_previewOffset);
    }

    private void MarkTextDirty()
    {
        if (_fillingText || !TextEditing || _textDirty) return;
        _textDirty = true;
        UpdateTextEditUi();
    }

    /// <summary>문단 입력 칸에서는 줄을 바꿀 수 없으니 Enter는 다음 문단으로 넘어가는 데 쓴다.</summary>
    private void OnParagraphKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.FocusedElement is not TextBox box) return;
        box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        e.Handled = true;
    }

    private Task<bool> SaveTextAsync(string? target) => Task.FromResult(SaveText(target ?? _currentPath));

    private bool SaveText(string? path)
    {
        if (!TextEditing || path is null) return false;
        try
        {
            if (_textDocument is { } text && _textFormat is { } plain)
            {
                text = text with { Text = TextEditBox.Text };
                plain.WriteText(text, path);
                _textDocument = text;
                if (_readingText is not null) _readingText = text.Text;
            }
            else if (_paragraphDocument is { } paragraphs && _paragraphFormat is { } rich)
            {
                rich.WriteParagraphs(paragraphs with { Paragraphs = _paragraphLines.Select(line => line.Text).ToList() }, path);
                // 다음에 저장할 때 견줄 기준(지금 파일의 문단들)을 새로 잡는다.
                _paragraphDocument = rich.ReadParagraphs(path);
            }
            else return false;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            AskDialog.Tell(Host, "저장하지 못했어요", ex.Message);
            return false;
        }
        _currentPath = path;
        _textDirty = false;
        _textSaved = true;
        UpdateTextEditUi();
        ShowStatus("저장했어요");
        return true;
    }

    /// <summary>고치기 화면을 치운다. 다른 파일을 띄우기 직전과 고치기를 끝낼 때 부른다.</summary>
    private void ClearTextEdit()
    {
        _textDocument = null;
        _draftSource = false;
        _paragraphDocument = null;
        _paragraphLines = [];
        _textDirty = false;
        _textSaved = false;
        _fillingText = true;
        TextEditBox.Clear();
        ParagraphList.ItemsSource = null;
        _fillingText = false;
        _previewTimer?.Stop();
        TextPreview.Document = null;
        _previewOffset = 0;
        _readingShown = false;
        ShowTextPreview(false);
    }

    /// <summary>고치는 중인지에 따라 화면과 단추, 탭 이름을 맞춘다.</summary>
    private void UpdateTextEditUi()
    {
        var editing = TextEditing;
        var document = _kind == MediaKind.Document;
        UpdateReadingSurface();
        TextEditHost.Visibility = _textDocument is not null || Reading ? Visibility.Visible : Visibility.Collapsed;
        ParagraphEditHost.Visibility = _paragraphDocument is not null ? Visibility.Visible : Visibility.Collapsed;
        RefreshPins();
        // 고치는 동안에는 쪽으로 그린 문서를 다루는 단추를 치운다. 저장하기 전의 문서가 인쇄되거나 도장이 얹히지 않게 한다.
        // 편집기는 쪽을 스스로 넘기므로 쪽 단추도 치운다.
        var paged = document && !editing && !Reading && (!_webActive || StampMode) ? Visibility.Visible : Visibility.Collapsed;
        foreach (UIElement element in new UIElement[] { PrevPageButton, PageText, NextPageButton }) element.Visibility = paged;
        if (!document) return;
        if (_currentPath is not { } path) return;
        UpdateSaveUi();
        if (editing) SetDefaultStatus(DescribeFile(path, _draft ? "AI가 고친 편집본" : "고치는 중", _textDirty ? "저장 안 함" : null));
        else if (_webActive && _web is not null) SetDefaultStatus(DescribeFile(path, _draft ? "AI가 고친 편집본" : _web.Editor.Name, _webDirty ? "저장 안 함" : null));
        else if (_document is not null) SetDefaultStatus(DescribeDocument(path));
    }

    /// <summary>이어 보기에서는 쪽이 보이지 않으므로 쪽 수를 적지 않는다.</summary>
    private string DescribeDocument(string path) => DescribeFile(path, Reading ? null : $"{_document?.PageCount}쪽");

    /// <summary>저장한 내용으로 문서를 다시 열어 그린다. 보던 쪽이 남아 있으면 그 쪽을 그대로 보여 준다. 열지 못했으면 보던 문서를 두고 false.</summary>
    private async Task<bool> ReloadDocumentAsync()
    {
        if (_currentPath is not { } path || _plugins.FindDocument(Path.GetExtension(path)) is not { } renderer) return false;
        var version = _openVersion;
        using var busy = Busy("고친 내용으로 다시 그리는 중이에요");
        try
        {
            var document = await Task.Run(() => renderer.Open(path));
            if (version != _openVersion || path != _currentPath)
            {
                document.Dispose();
                return true;
            }
            StopGlide();
            Pages.Clear();
            _document?.Dispose();
            _document = document;
            _page = Math.Min(_page, document.PageCount - 1);
            SetDefaultStatus(DescribeDocument(path));
            await ShowPagesAsync();
            return true;
        }
        catch (Exception ex)
        {
            ShowStatus($"문서를 다시 그리지 못했어요: {ex.Message}");
            return false;
        }
    }

    /// <summary>고치는 동안에는 글자와 방향키를 입력 상자에 맡기고 여기서는 저장·열기·전체 화면만 받는다.</summary>
    private bool HandleTextKey(KeyEventArgs e)
    {
        var control = KeyModifiers.Current.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.O when control: ShowOpenDialog(); return true;
            case Key.F11: RequestFullscreen(); return true;
            case Key.Escape when _fullscreen: RequestFullscreen(); return true;
            default: return false;
        }
    }
}

/// <summary>문단 고치기 화면의 한 줄. 입력 칸이 글자를 바꾸면 알려 준다.</summary>
internal sealed class ParagraphLine(int number, string text, Action changed)
{
    private string _text = text;

    public int Number { get; } = number;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            changed();
        }
    }
}
