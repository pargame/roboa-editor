using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RoboaEditor.App.Automation;
using RoboaEditor.App.Photo;

namespace RoboaEditor.App;

/// <summary>
/// 사진 고치기. 오른쪽 편집 패널(PhotoPanel)로 사람이 고치는 것과 AI 도구(PhotoTools)로 고치는 것이 같은 PhotoEditor를 거치므로,
/// AI가 고친 것을 사람이 이어서 다듬고 실행 취소할 수 있다. 원본 파일은 저장할 때만 건드린다.
/// </summary>
public partial class ViewerPane : IPhotoHost
{
    private const int PreviewSide = 1400;

    private PhotoEditor? _photo;
    private PhotoPanel? _photoPanel;
    private readonly PhotoOverlay _photoOverlay = new();
    // 막대를 움직여 화면에만 보이는 중인 색 보정과 기울기. 다른 일을 하기 전에 사진에 적용한다.
    private Tone _pendingTone;
    private double _pendingTilt;
    private bool _pendingKeepCorners;
    private Pixels? _previewBase;
    private bool _photoPreviewing;
    private bool _photoPreviewStale;
    // 덮어써도 된다고 답한 사진. 저장할 때마다 다시 묻지 않는다.
    private string? _overwriteAccepted;
    private readonly Dictionary<string, PhotoView> _photoViews = [];
    private int _photoViewCount;

    private bool PhotoMode => PhotoPanelSlot.Visibility == Visibility.Visible;
    private bool CanEditPhoto => _kind == MediaKind.Image && _frames is null && ImageView.Source is BitmapSource;
    private bool PhotoPending => !_pendingTone.IsNeutral || _pendingTilt != 0;
    private bool PhotoUnsaved => _photo is { IsDirty: true } || PhotoPending;

    private void SetUpPhoto()
    {
        PageHost.Children.Add(_photoOverlay);
        _photoOverlay.Made += step =>
        {
            // 글씨 칸에 포커스가 남아 있으면 Ctrl+Z가 사진이 아니라 그 칸의 글을 되돌린다.
            Keyboard.Focus(Host);
            _ = ApplyPhotoAsync(step);
        };
    }

    private void ShowPhotoPanel(bool show)
    {
        if (show == PhotoMode || (show && !CanEditPhoto)) return;
        if (show)
        {
            // 도장은 사진을 자르거나 돌리면 자리가 어긋나므로 먼저 마무리한다.
            if (AskLeave(EditedStamp, () => ShowPhotoPanel(true)) != Leave.Go) return;
            ClearStamps();
            if (StampMode) ShowStampPanel(false);
            if (_photoPanel is null) PhotoPanelSlot.Content = _photoPanel = new PhotoPanel(this, _photoOverlay);
        }
        PhotoPanelSlot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) RefreshPhoto(StartPhoto());
        else
        {
            _photoPanel?.Choose(PhotoTool.None);
            ResetStageZoom();
            _ = SettlePhotoAsync();
        }
        RefreshPins();
    }

    /// <summary>지금 사진의 편집을 시작하거나, 이미 하고 있으면 그것을 돌려준다.</summary>
    private PhotoEditor StartPhoto()
    {
        if (_photo is { } started) return started;
        var photo = _photo = new PhotoEditor((BitmapSource)ImageView.Source);
        photo.Changed += () =>
        {
            if (_photo == photo) RefreshPhoto(photo);
        };
        return photo;
    }

    private void RefreshPhoto(PhotoEditor photo)
    {
        var image = photo.Current;
        if (ImageView.Source != image)
        {
            ImageView.Source = image;
            _previewBase = null;
            if (_currentPath is { } path && File.Exists(path)) SetDefaultStatus(DescribeFile(path, $"{image.PixelWidth} × {image.PixelHeight}", !photo.IsDirty ? null : _draft ? "AI가 고친 편집본" : "고치는 중"));
        }
        if (!PhotoPending) HidePhotoPreview();
        _photoOverlay.SetPhoto(image.PixelWidth, image.PixelHeight);
        _photoPanel?.Refresh(image.PixelWidth, image.PixelHeight, photo.CanUndo || PhotoPending, photo.CanRedo, image != photo.Original || PhotoPending);
        UpdateSaveUi();
    }

    /// <summary>다른 파일을 띄우기 직전에 부른다. 고치던 것을 버린다.</summary>
    private void ClearPhoto()
    {
        _photo = null;
        _photoViews.Clear();
        _overwriteAccepted = null;
        (_pendingTone, _pendingTilt) = (default, 0);
        _previewBase = null;
        _photoPanel?.ClearLevels();
        _photoPanel?.Choose(PhotoTool.None);
        HidePhotoPreview();
    }

    /// <summary>사진을 다 띄운 뒤에 부른다. 편집 패널을 연 채로 사진을 넘겼으면 새 사진을 이어서 고치고, 고칠 수 없는 것이면 패널을 닫는다.</summary>
    private void ContinuePhotoMode()
    {
        if (!PhotoMode) return;
        if (CanEditPhoto) RefreshPhoto(StartPhoto());
        else ShowPhotoPanel(false);
    }

    private async Task<bool> ApplyPhotoAsync(params PhotoStep[] steps)
    {
        if (!CanEditPhoto) return false;
        var photo = StartPhoto();
        using var busy = Busy("사진을 고치는 중이에요");
        try
        {
            await SettlePhotoAsync();
            var notes = await photo.ApplyAsync(steps);
            if (_photo == photo) ShowStatus(notes[^1]);
            return true;
        }
        catch (Exception ex) when (ex is EditException or OverflowException or OutOfMemoryException or InvalidOperationException)
        {
            ShowStatus(ex is EditException ? ex.Message : "사진이 너무 커서 고치지 못했어요");
            return false;
        }
    }

    // ---- 색 보정과 기울기 미리 보기

    /// <summary>미리 보던 색 보정과 기울기가 있으면 사진에 적용한다.</summary>
    private async Task SettlePhotoAsync()
    {
        if (!PhotoPending || _photo is not { } photo) return;
        var steps = PendingSteps();
        (_pendingTone, _pendingTilt) = (default, 0);
        _photoPanel?.ClearLevels();
        await photo.ApplyAsync(steps);
    }

    /// <summary>미리 보던 것이 있으면 적용한 뒤 then을 부르고 false를 돌려준다. 지금 사진을 그대로 쓰는 일(인쇄 등)의 맨 앞에서 부른다.</summary>
    private bool PhotoSettled(Action then)
    {
        if (!PhotoPending) return true;
        _ = Settle();
        return false;

        async Task Settle()
        {
            await SettlePhotoAsync();
            then();
        }
    }

    private List<PhotoStep> PendingSteps()
    {
        var steps = new List<PhotoStep>();
        if (_pendingTilt != 0) steps.Add(PhotoSteps.Rotate(_pendingTilt, _pendingKeepCorners));
        if (!_pendingTone.IsNeutral) steps.Add(PhotoSteps.Adjust(_pendingTone));
        return steps;
    }

    private void HidePhotoPreview()
    {
        _photoOverlay.SetPreview(null);
        ImageView.Opacity = 1;
    }

    // 막대를 움직이는 동안에는 줄인 사진으로 보이고, 계산하는 사이에 또 움직였으면 마지막 값만 다시 계산한다.
    private async Task UpdatePhotoPreviewAsync()
    {
        _photoPreviewStale = true;
        if (_photoPreviewing) return;
        _photoPreviewing = true;
        try
        {
            while (_photoPreviewStale && PhotoPending && _photo is { } photo)
            {
                _photoPreviewStale = false;
                var steps = PendingSteps();
                var source = photo.Current;
                var small = _previewBase ??= await Task.Run(() =>
                {
                    var factor = Math.Min(1, PreviewSide / (double)Math.Max(source.PixelWidth, source.PixelHeight));
                    return PhotoSteps.Resample(Pixels.From(source), Math.Max(1, (int)(source.PixelWidth * factor)), Math.Max(1, (int)(source.PixelHeight * factor)));
                });
                var shown = await Task.Run(() => steps.Aggregate(small, (image, step) => step.Apply(image)).ToBitmap());
                if (_photo != photo || photo.Current != source || !PhotoPending) continue;
                _photoOverlay.SetPreview(shown);
                ImageView.Opacity = 0;
            }
        }
        finally
        {
            _photoPreviewing = false;
        }
        if (!PhotoPending) HidePhotoPreview();
    }

    // ---- 편집 패널이 시키는 일

    void IPhotoHost.Apply(PhotoStep step) => _ = ApplyPhotoAsync(step);

    void IPhotoHost.Settle() => _ = SettlePhotoAsync();

    void IPhotoHost.Preview(Tone tone, double tilt, bool keepCorners)
    {
        if (!CanEditPhoto) return;
        var photo = StartPhoto();
        (_pendingTone, _pendingTilt, _pendingKeepCorners) = (tone, tilt, keepCorners);
        RefreshPhoto(photo);
        _ = UpdatePhotoPreviewAsync();
    }

    void IPhotoHost.Undo() => UndoPhoto();

    void IPhotoHost.Redo() => _photo?.Redo();

    void IPhotoHost.Reset()
    {
        DropPending();
        _photo?.Reset();
    }

    void IPhotoHost.ShowOriginal(bool show)
    {
        if (_photo is not { } photo) return;
        _photoOverlay.Visibility = show || (_photoOverlay.Tool == PhotoTool.None && !PhotoPending) ? Visibility.Collapsed : Visibility.Visible;
        ImageView.Source = show ? photo.Original : photo.Current;
        ImageView.Opacity = show || !PhotoPending ? 1 : 0;
    }

    void IPhotoHost.PickPicture()
    {
        var extensions = _plugins.ImageDecoders.SelectMany(p => p.Extensions).Distinct().Select(x => "*" + x);
        if (FileDialogs.Open(Host, $"그림|{string.Join(";", extensions)}", "얹을 그림 고르기") is not [var picture, ..]) return;
        try
        {
            _photoOverlay.SetPicture(LoadPicture(picture), Path.GetFileName(picture));
            _photoPanel?.Choose(PhotoTool.Picture);
        }
        catch (EditException ex)
        {
            ShowStatus(ex.Message);
        }
    }

    void IPhotoHost.Save(bool asNew) => _ = SaveAsync(asNew ? SaveTo.NewFile : _draft ? SaveTo.Ask : SaveTo.Original);

    void IPhotoHost.ClosePanel() => ShowPhotoPanel(false);

    private void UndoPhoto()
    {
        // 아직 적용하지 않은 색 보정이 있으면 그것부터 버린다.
        if (PhotoPending) DropPending();
        else _photo?.Undo();
    }

    private void DropPending()
    {
        if (!PhotoPending) return;
        (_pendingTone, _pendingTilt) = (default, 0);
        _photoPanel?.ClearLevels();
        if (_photo is { } photo) RefreshPhoto(photo);
    }

    private BitmapSource LoadPicture(string path)
    {
        if (!File.Exists(path)) throw new EditException($"그림을 찾을 수 없어요: {path}");
        return LoadStampImage(path)?.Original ?? throw new EditException($"그림으로 읽을 수 없어요: {Path.GetFileName(path)}");
    }

    /// <summary>패널의 입력 칸에 글을 쓰는 중인지. 이때는 Esc와 저장 말고는 모든 키를 그 칸에 맡긴다.</summary>
    private bool TypingInPhotoPanel => PhotoMode && !_automationKey && Keyboard.FocusedElement is System.Windows.Controls.TextBox;

    private bool HandlePhotoKey(KeyEventArgs e)
    {
        if (!PhotoMode) return false;
        var ctrl = KeyModifiers.Current.HasFlag(ModifierKeys.Control);
        var shift = KeyModifiers.Current.HasFlag(ModifierKeys.Shift);
        if (TypingInPhotoPanel && e.Key != Key.Escape) return false;
        switch (e.Key)
        {
            case Key.Escape:
                if (_photoOverlay.Tool != PhotoTool.None) _photoPanel?.Choose(PhotoTool.None);
                else ShowPhotoPanel(false);
                return true;
            case Key.Z when ctrl:
                if (shift) _photo?.Redo();
                else UndoPhoto();
                return true;
            case Key.Y when ctrl:
                _photo?.Redo();
                return true;
            case Key.Enter when _photoOverlay.Tool is PhotoTool.Crop or PhotoTool.Picture:
                _photoPanel?.FinishBox();
                return true;
            // 고치는 중에 화살표를 잘못 눌러 다른 사진으로 넘어가지 않게 한다.
            case Key.Left or Key.Right or Key.PageUp or Key.PageDown:
                return true;
            default:
                return false;
        }
    }

    // ---- 저장

    private async Task<bool> SavePhotoFromUserAsync(string? target)
    {
        if (!CanEditPhoto || _currentPath is not { } source) return false;
        await SettlePhotoAsync();
        if (target is not null)
        {
            // 고치기 화면을 연 적 없이 다른 이름으로 저장할 때도 지금 사진을 쓴다.
            StartPhoto();
            return await SavePhotoAsync(target, ImageFiles.JpegQuality);
        }
        var image = StartPhoto().Current;
        if (_photo is { IsDirty: false })
        {
            ShowStatus("고친 내용이 없어요");
            return true;
        }
        // 원본 형식으로 쓸 수 없거나 투명한 곳이 사라지게 되면 새 파일로 저장하게 한다.
        var asNew = !PhotoFile.CanWrite(source) || (!PhotoFile.KeepsClear(source) && await Task.Run(() => Pixels.From(image).HasTransparency()));
        if (!asNew && !string.Equals(_overwriteAccepted, source, StringComparison.OrdinalIgnoreCase))
        {
            var answer = AskDialog.Ask(Host, $"{Path.GetFileName(source)} 원본에 덮어쓸까요?", "새 파일로 저장하면 원본은 그대로 남아요.", "원본에 덮어쓰기", "새 파일로 저장");
            if (answer == MessageBoxResult.Cancel) return false;
            asNew = answer == MessageBoxResult.No;
        }
        var path = asNew ? await PickPhotoPathAsync() : source;
        return path is not null && await SavePhotoAsync(path, ImageFiles.JpegQuality);
    }

    private async Task<string?> PickPhotoPathAsync()
    {
        if (!CanEditPhoto || _currentPath is not { } source) return null;
        await SettlePhotoAsync();
        var image = StartPhoto().Current;
        var suggested = await Task.Run(() => PhotoFile.SuggestPath(source, image));
        suggested = TemporarySavePath(Path.GetExtension(suggested)) ?? suggested;
        return FileDialogs.Save(Host, suggested, "JPG 사진|*.jpg;*.jpeg|PNG 사진|*.png|TIFF 사진|*.tif;*.tiff|BMP 사진|*.bmp",
                Path.GetExtension(suggested).ToLowerInvariant() switch { ".png" => 2, ".tif" or ".tiff" => 3, ".bmp" => 4, _ => 1 });
    }

    /// <summary>고친 사진을 저장하고, 새 파일이면 그 파일을 이어서 고치게 한다. 실패하면 이유를 상태 줄에 적고 false.</summary>
    private async Task<bool> SavePhotoAsync(string path, int quality)
    {
        if (_photo is not { } photo || _currentPath is not { } source) return false;
        var image = photo.Current;
        using var busy = Busy($"{Path.GetFileName(path)} 저장하는 중이에요");
        try
        {
            await Task.Run(() => PhotoFile.Save(image, path, source, quality));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            ShowStatus($"저장하지 못했어요: {ex.Message}");
            return false;
        }
        if (_photo != photo) return true;
        _currentPath = _overwriteAccepted = path;
        photo.MarkSaved(image);
        SetDefaultStatus(DescribeFile(path, $"{image.PixelWidth} × {image.PixelHeight}"));
        UpdateSaveUi();
        ShowStatus($"저장했어요: {Path.GetFileName(path)}");
        return true;
    }

    // ---- AI 도구

    private PhotoEditor AutomationPhoto()
    {
        if (_pendingPath is not null) throw new EditException("아직 파일을 여는 중이에요. 잠시 뒤 다시 불러 주세요");
        if (_kind != MediaKind.Image) throw new EditException("이 탭은 사진이 아니에요. open_files로 사진을 열거나 tab으로 사진이 있는 탭을 골라 주세요");
        if (!CanEditPhoto) throw new EditException("움직이는 GIF는 고칠 수 없어요");
        return StartPhoto();
    }

    private PhotoView ViewFor(JsonElement args, PhotoEditor photo)
    {
        if (DocumentTools.Text(args, "view") is not { Length: > 0 } id) return PhotoView.Exact(photo.Current.PixelWidth, photo.Current.PixelHeight, photo.Layout);
        if (!_photoViews.TryGetValue(id, out var view)) throw new EditException($"{id}이라는 그림을 보낸 적이 없어요. view_image로 다시 봐 주세요");
        return view.Layout == photo.Layout ? view : throw new EditException($"{id}을(를) 본 뒤로 사진을 자르거나 돌려서 자리가 달라졌어요. view_image로 다시 봐 주세요");
    }

    private async Task<(string Image, string Note)> RenderPhotoAsync(PhotoEditor photo, Rect? area, int? side)
    {
        var id = $"v{++_photoViewCount}";
        var (current, layout) = (photo.Current, photo.Layout);
        var (image, view) = await Task.Run(() => PhotoTools.Render(current, area, side, id, layout));
        _photoViews[id] = view;
        var scale = Math.Abs(view.Scale - 1) < 0.001 ? "사진과 같은 크기" : view.Scale > 1 ? $"{view.Scale:0.##}배 줄인 그림" : $"{1 / view.Scale:0.##}배 키운 그림";
        return (image, $"사진 {view.Width}×{view.Height}{(area is null ? "" : "의 일부")} · {scale} · 이 그림에서 짚은 자리를 쓰려면 view=\"{id}\"");
    }

    internal async Task<AutomationResult> ViewImageAsync(JsonElement args)
    {
        var photo = AutomationPhoto();
        await SettlePhotoAsync();
        var area = PhotoTools.Area(args, "view_image", ViewFor(args, photo));
        var (image, note) = await RenderPhotoAsync(photo, area, DocumentTools.Number(args, "max_size"));
        return new AutomationResult(note, [image]);
    }

    internal async Task<AutomationResult> EditImageAsync(JsonElement args)
    {
        var photo = AutomationPhoto();
        if (_stamps.Count > 0) throw new EditException("사진에 놓은 도장이 있어요. 도장을 저장하거나 뺀 다음 다시 불러 주세요");
        var edits = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("edits", out var list) ? list : default;
        var show = !args.TryGetProperty("show", out var wanted) || wanted.ValueKind != JsonValueKind.False;
        if (PhotoTools.HistoryOp(edits) is { } history) return await ApplyPhotoEditsAsync([], history, show);
        // AI는 보던 탭에서 본 그림으로 자리를 짚었으므로, 편집본을 만들기 전에 사진의 자리로 바꿔 둔다.
        await SettlePhotoAsync();
        var steps = PhotoTools.Build(edits, ViewFor(args, photo), LoadPicture);
        return await EditAsync(pane => pane.ApplyPhotoEditsAsync(steps, null, show));
    }

    private async Task<AutomationResult> ApplyPhotoEditsAsync(IReadOnlyList<PhotoStep> steps, string? history, bool show)
    {
        var photo = AutomationPhoto();
        await SettlePhotoAsync();
        IReadOnlyList<string> notes;
        if (history is not null)
        {
            var (done, note) = history switch
            {
                "undo" => (photo.Undo(), "실행 취소했어요"),
                "redo" => (photo.Redo(), "다시 실행했어요"),
                _ => (photo.Reset(), "처음 사진으로 되돌렸어요"),
            };
            notes = [done ? note : "되돌릴 것이 없어서 그대로예요"];
        }
        else
        {
            using var busy = Busy("AI가 사진을 고치는 중이에요");
            notes = await photo.ApplyAsync(steps);
        }
        if (_photo != photo) throw new EditException("고치는 사이에 다른 파일로 넘어갔어요");
        var text = $"{string.Join("\n", notes)}\n{DocumentTools.Unsaved(_draft)}";
        if (!show)
            return AutomationResult.Ok($"{text}\n지금 사진은 {photo.Current.PixelWidth}×{photo.Current.PixelHeight}예요.");
        var (image, look) = await RenderPhotoAsync(photo, null, null);
        return new AutomationResult($"{text}\n{look}", [image]);
    }

    internal async Task<AutomationResult> SaveImageAsync(JsonElement args)
    {
        var photo = AutomationPhoto();
        await SettlePhotoAsync();
        var source = _currentPath!;
        var overwrite = DocumentTools.Flag(args, "overwrite");
        var path = DocumentTools.Text(args, "path");
        if (path is null && !photo.IsDirty && _temporary is null) return AutomationResult.Ok("고친 내용이 없어서 저장하지 않았어요");
        // 붙여 넣은 사진은 임시 파일이므로 덮어쓰라고 해도 사진 폴더에 새로 저장한다.
        if (path is null && _temporary is not null) path = TemporarySavePath(Path.GetExtension(await Task.Run(() => PhotoFile.SuggestPath(source, photo.Current))));
        if (path is null) path = overwrite ? source : await Task.Run(() => PhotoFile.SuggestPath(source, photo.Current));
        else if (!Path.IsPathFullyQualified(path) || Path.GetDirectoryName(path) is not { } folder || !Directory.Exists(folder)) throw new EditException($"저장할 폴더가 없어요. 전체 경로로 적어 주세요: {path}");
        else if (File.Exists(path) && !overwrite) throw new EditException($"이미 있는 파일이에요: {path}. 덮어써도 되면 overwrite를 true로 주세요");
        if (!PhotoFile.CanWrite(path)) throw new EditException($"{Path.GetExtension(path)} 형식으로는 저장할 수 없어요. jpg, png, bmp, tif 가운데 하나로 path를 주세요");
        if (!await SavePhotoAsync(path, Math.Clamp(DocumentTools.Number(args, "quality") ?? ImageFiles.JpegQuality, 1, 100))) throw new EditException(StatusText.Text);
        AfterSave();
        return AutomationResult.Ok($"저장했어요: {path}");
    }
}
