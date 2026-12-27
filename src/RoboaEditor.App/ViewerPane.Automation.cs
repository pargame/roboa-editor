using System.Windows;
using System.Windows.Input;
using RoboaEditor.App.Automation;

namespace RoboaEditor.App;

// AI 연동(Automation)이 탭 하나의 상태를 읽고 키를 넣는 곳. 실제 키보드·마우스는 쓰지 않는다.
public partial class ViewerPane
{
    // AI 연동이 탭에 보낸 키를 처리하는 중인지.
    private bool _automationKey;

    /// <summary>파일을 열거나 저장하거나 다른 형식으로 바꾸거나 계산하는 것처럼 아직 끝나지 않은 일이 있는지. AI 연동이 조작한 뒤 이것이 끝나기를 기다린다.</summary>
    internal bool IsWorking => _pendingPath is not null || _webLoading || _converting || _busy.Count > 0 || _glideTo is not null || Pages.DrawingView || (_initialPath is not null && _shown);

    /// <summary>지금 탭이 무엇을 보여 주고 무엇을 하는 중인지. AI가 다음에 할 일을 고를 수 있을 만큼만 담는다.</summary>
    internal Dictionary<string, object?> AutomationState()
    {
        var state = new Dictionary<string, object?>
        {
            ["file"] = FilePath,
            ["kind"] = _kind.ToString(),
            ["title"] = Header,
            ["unsaved"] = HasUnsavedChanges,
            ["status"] = StatusText.Text,
        };
        if (IsWorking) state["working"] = true;
        switch (_kind)
        {
            case MediaKind.Document:
                state["page"] = _document is null ? null : _page + 1;
                state["pageCount"] = _document?.PageCount;
                state["webEditor"] = _webActive ? _web?.Editor.Name : null;
                state["textEditing"] = TextEditing;
                break;
            case MediaKind.Model:
                state["partCount"] = _modelParts;
                state["size"] = _modelSize;
                break;
            case MediaKind.Image when ImageView.Source is System.Windows.Media.Imaging.BitmapSource photo:
                state["size"] = $"{photo.PixelWidth}x{photo.PixelHeight}";
                state["photoEditing"] = PhotoMode;
                break;
            case MediaKind.Video when _video is not null:
                state["position"] = Math.Round(_video.Position, 2);
                state["duration"] = Math.Round(_video.Duration, 2);
                state["paused"] = _video.IsPaused;
                state["speed"] = _speed;
                state["clip"] = ClipMode ? new { start = Math.Round(_clipStart, 2), end = Math.Round(_clipEnd, 2) } : null;
                break;
        }
        if (CanStamp) state["stamps"] = new { panelOpen = StampMode, placed = _stamps.Count };
        return state;
    }

    /// <summary>
    /// 키 하나를 사람이 누른 것처럼 처리한다. 창 단축키(탭 넘기기 등)는 창(MainWindow.PressKey)이 먼저 보고, 여기서는 탭의 키 처리만 탄다.
    /// 조합 키는 창이 KeyModifiers에 눌린 것으로 둔 채 부른다. 처리했으면 true.
    /// </summary>
    internal bool PressKey(Key key)
    {
        if (PresentationSource.FromVisual(this) is not { } source) return false;
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
        // 키는 탭에 보낸 것이므로, 앞서 글을 넣은 입력 칸에 포커스가 남아 있어도 그 칸 몫으로 보지 않는다.
        _automationKey = true;
        try
        {
            HandleKey(e);
        }
        finally
        {
            _automationKey = false;
        }
        return e.Handled;
    }

    /// <summary>문서를 그 쪽(1부터)으로 넘기고, 넘어간 쪽을 돌려준다. 쪽 수를 넘으면 마지막 쪽으로 간다.</summary>
    internal int GoToPageNumber(int page)
    {
        if (_kind != MediaKind.Document || _document is null) throw new EditException("이 탭에는 쪽으로 넘기는 문서가 없어요");
        GoToPage(page - 1, smooth: false);
        return _page + 1;
    }

    /// <summary>
    /// 도장 목록(gallery)의 그림 이름과 놓은 도장들(placed). 위치(x, y)와 너비는 쪽 크기에 대한 비율(0~1)이고, 기울기는 도, 투명도는 0~1이다.
    /// </summary>
    internal object StampStates()
    {
        if (!CanStamp) throw new EditException("이 탭에는 도장을 놓을 수 없어요. 문서나 사진을 열어 주세요");
        return new
        {
            panelOpen = StampMode,
            gallery = StampLibrary.Files().Select(System.IO.Path.GetFileName).ToList(),
            placed = PlacedStampStates(),
        };
    }

    private List<object> PlacedStampStates()
    {
        return _stamps.Select((s, i) => (object)new
        {
            index = i,
            image = System.IO.Path.GetFileName(s.Image.Path),
            page = s.AllPages ? null : (int?)(s.Page + 1),
            allPages = s.AllPages,
            x = Math.Round(s.X, 4),
            y = Math.Round(s.Y, 4),
            width = Math.Round(s.Width, 4),
            rotation = Math.Round(s.Rotation, 1),
            opacity = Math.Round(s.Opacity, 2),
            removeBackground = s.RemoveBackground,
            backgroundLevel = s.BackgroundLevel,
            selected = s == _selectedStamp,
        }).ToList();
    }

    /// <summary>
    /// 그림을 지금 쪽 가운데에 도장으로 놓고 그 번호를 돌려준다. image는 도장 목록의 그림 이름이거나 그림 파일의 전체 경로이고,
    /// 경로로 준 그림은 사람이 끌어다 놓을 때처럼 도장 목록에도 넣는다. 도장 패널이 닫혀 있으면 연다.
    /// </summary>
    internal int AddStamp(string image)
    {
        if (!CanStamp) throw new EditException("이 탭에는 도장을 놓을 수 없어요. 문서나 사진을 열어 주세요");
        var file = StampLibrary.Files().FirstOrDefault(f => string.Equals(System.IO.Path.GetFileName(f), image, StringComparison.OrdinalIgnoreCase));
        if (file is null)
        {
            if (!System.IO.Path.IsPathFullyQualified(image) || !System.IO.File.Exists(image))
                throw new EditException($"도장 목록에 \"{image}\"이(가) 없어요. stamp의 list에 나온 gallery 이름이나 그림 파일의 전체 경로를 주세요");
            if (_plugins.FindImage(System.IO.Path.GetExtension(image)) is null || LoadStampImage(image) is null)
                throw new EditException("그림으로 읽을 수 없는 파일이에요");
            file = StampLibrary.Add(image);
            LoadStampGallery();
        }
        if (!StampMode) ShowStampPanel(true);
        if (!StampMode) throw new EditException("고친 내용을 먼저 저장하느라 도장을 놓지 않았어요. 저장이 끝나면 다시 놓아 주세요");
        // 패널을 열면 쪽 크기가 바뀌므로, 바뀐 크기로 놓도록 화면을 한 번 다시 맞춘다.
        UpdateLayout();
        var before = _stamps.Count;
        PlaceStamp(file);
        if (_stamps.Count == before) throw new EditException("도장을 놓지 못했어요");
        return _stamps.Count - 1;
    }

    /// <summary>도장 하나의 값을 바꾼다. null인 값은 그대로 둔다. 범위는 사람이 끌거나 패널 슬라이더로 줄 수 있는 만큼으로 맞춘다.</summary>
    internal void ChangeStamp(int index, double? x, double? y, double? width, double? rotation, double? opacity, bool? allPages, bool? removeBackground, int? backgroundLevel)
    {
        var stamp = StampAt(index);
        if (width is { } w) stamp.Width = Math.Clamp(w, 0.01, 1.5);
        if (x is { } px) stamp.X = Math.Clamp(px, -stamp.Width * 0.9, 0.98);
        if (y is { } py) stamp.Y = Math.Clamp(py, -0.9, 0.98);
        if (rotation is { } r) stamp.Rotation = Math.Clamp(r, StampRotationSlider.Minimum, StampRotationSlider.Maximum);
        if (opacity is { } o) stamp.Opacity = Math.Clamp(o, StampOpacitySlider.Minimum / 100, 1);
        if (removeBackground is { } remove) stamp.RemoveBackground = remove;
        if (backgroundLevel is { } level) stamp.BackgroundLevel = (int)Math.Clamp(level, StampLevelSlider.Minimum, StampLevelSlider.Maximum);
        if (allPages is { } all)
        {
            stamp.AllPages = all && _kind == MediaKind.Document && (_document?.PageCount ?? 1) > 1;
            if (!stamp.AllPages) stamp.Page = StampPage;
        }
        _stampsDirty = true;
        // 패널의 값도 바꾼 도장에 맞추고 다시 그린다.
        SelectStamp(stamp);
    }

    internal void RemoveStamp(int index)
    {
        SelectStamp(StampAt(index));
        DeleteSelectedStamp();
    }

    private PlacedStamp StampAt(int index)
    {
        if (!CanStamp) throw new EditException("이 탭에는 도장을 놓을 수 없어요. 문서나 사진을 열어 주세요");
        if (index < 0 || index >= _stamps.Count)
            throw new EditException(_stamps.Count == 0 ? "놓은 도장이 없어요. stamp의 add로 먼저 놓아 주세요" : $"{index}번 도장이 없어요. stamp의 list로 번호를 확인해 주세요");
        return _stamps[index];
    }
}
