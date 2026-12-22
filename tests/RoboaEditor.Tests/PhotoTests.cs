using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RoboaEditor.App;
using RoboaEditor.App.Automation;
using RoboaEditor.App.Photo;

namespace RoboaEditor.Tests;

// 사진 편집 기능과, AI가 짚은 자리를 사진의 픽셀로 옮기는 규칙.
public static class PhotoTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    // 자리마다 다른 색: 빨강은 x, 초록은 y, 파랑은 100.
    private static Pixels Gradient(int width, int height)
    {
        var data = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                (data[i], data[i + 1], data[i + 2], data[i + 3]) = (100, (byte)y, (byte)x, 255);
            }
        return new Pixels(width, height, data);
    }

    private static Pixels Solid(int width, int height, Color color)
    {
        var data = new byte[width * height * 4];
        for (var i = 0; i < data.Length; i += 4) (data[i], data[i + 1], data[i + 2], data[i + 3]) = (color.B, color.G, color.R, color.A);
        return new Pixels(width, height, data);
    }

    private static Color At(Pixels image, int x, int y)
    {
        var i = (y * image.Width + x) * 4;
        return Color.FromArgb(image.Data[i + 3], image.Data[i + 2], image.Data[i + 1], image.Data[i]);
    }

    private static Pixels Run(Pixels image, params PhotoStep[] steps) =>
        PhotoEditor.RunAsync(() => steps.Aggregate(image, (current, step) => step.Apply(current))).GetAwaiter().GetResult();

    private static Pixels Edit(Pixels image, string edits, PhotoView? view = null) =>
        Run(image, [.. PhotoTools.Build(Json(edits), view ?? PhotoView.Exact(image.Width, image.Height), _ => throw new EditException("그림 없음"))]);

    private static string Refused(Action act)
    {
        try
        {
            act();
        }
        catch (EditException ex)
        {
            return ex.Message;
        }
        throw new InvalidOperationException("거절하지 않았다");
    }

    private static bool Near(byte a, byte b, int by = 3) => Math.Abs(a - b) <= by;

    public static void 사진_자르기와_돌리기와_뒤집기는_픽셀을_제자리로_옮긴다()
    {
        var image = Gradient(40, 30);
        var cut = Run(image, PhotoSteps.Crop(new Rect(5, 6, 10, 8)));
        Check.Equal("10x8", $"{cut.Width}x{cut.Height}");
        Check.Equal(At(image, 5, 6), At(cut, 0, 0));
        Check.Equal(At(image, 14, 13), At(cut, 9, 7));
        var square = Run(image, PhotoSteps.Crop(new Rect(3.5, 2.4, 20.4, 20.4)));
        Check.Equal("20x20", $"{square.Width}x{square.Height}");
        Check.Equal("7x6", Run(image, PhotoSteps.Crop(new Rect(-3, -4, 10, 10))) is var corner ? $"{corner.Width}x{corner.Height}" : "");
        var right = Run(image, PhotoSteps.Rotate(90));
        Check.Equal("30x40", $"{right.Width}x{right.Height}");
        // 오른쪽으로 돌리면 왼쪽 아래가 왼쪽 위로 온다.
        Check.Equal(At(image, 0, 29), At(right, 0, 0));
        Check.Equal(At(image, 0, 0), At(right, 29, 0));
        Check.Equal(At(image, 0, 0), At(Run(image, PhotoSteps.Rotate(-90), PhotoSteps.Rotate(90)), 0, 0));
        Check.Equal(At(image, 39, 29), At(Run(image, PhotoSteps.Rotate(180)), 0, 0));
        Check.Equal(At(image, 39, 0), At(Run(image, PhotoSteps.Flip(true)), 0, 0));
        Check.Equal(At(image, 0, 29), At(Run(image, PhotoSteps.Flip(false)), 0, 0));
        Check.True(Refused(() => Run(image, PhotoSteps.Crop(new Rect(100, 100, 10, 10)))).Contains("밖이에요"));
    }

    public static void 사진을_조금_기울이면_원래_비율대로_빈_모서리_없이_남기고_원하면_통째로_돌린다()
    {
        var image = Solid(400, 300, Colors.Teal);
        var inside = Run(image, PhotoSteps.Rotate(7));
        Check.True(inside.Width < 400 && inside.Height < 300 && inside.Width > 300);
        Check.True(Math.Abs(inside.Width / (double)inside.Height - 4 / 3.0) < 0.01, $"비율이 바뀌었어요 {inside.Width}×{inside.Height}");
        var tall = Run(Solid(300, 400, Colors.Teal), PhotoSteps.Rotate(-15));
        Check.True(Math.Abs(tall.Width / (double)tall.Height - 3 / 4.0) < 0.01, $"세로 사진의 비율이 바뀌었어요 {tall.Width}×{tall.Height}");
        Check.True(!tall.HasTransparency(), "세로 사진도 투명한 곳이 없다");
        Check.True(!inside.HasTransparency(), "안쪽만 남기면 투명한 곳이 없다");
        var all = Run(image, PhotoSteps.Rotate(7, keepAll: true));
        Check.True(all.Width > 400 && all.Height > 300);
        Check.Equal((byte)0, At(all, 0, 0).A);
        Check.Equal(Colors.Teal, At(all, all.Width / 2, all.Height / 2));
    }

    public static void 사진_크기를_바꿔도_색과_비율이_지켜지고_너무_크면_거절한다()
    {
        var half = Run(Gradient(200, 100), PhotoSteps.Resize(100, null));
        Check.Equal("100x50", $"{half.Width}x{half.Height}");
        Check.True(Near(At(half, 50, 25).R, 101) && Near(At(half, 50, 25).G, 51));
        var twice = Run(Solid(50, 40, Color.FromArgb(128, 10, 200, 30)), PhotoSteps.Resize(null, 80));
        Check.Equal("100x80", $"{twice.Width}x{twice.Height}");
        var middle = At(twice, 50, 40);
        Check.True(Near(middle.A, 128) && Near(middle.R, 10) && Near(middle.G, 200) && Near(middle.B, 30), $"{middle}");
        Check.True(Refused(() => Run(Solid(50, 40, Colors.Red), PhotoSteps.Resize(50_000, null))).Contains("너무 커요"));
    }

    public static void 사진_색_보정은_방향이_맞고_아무것도_안_하면_그대로다()
    {
        var image = Solid(8, 8, Color.FromRgb(120, 100, 80));
        Check.Equal(At(image, 3, 3), At(Run(image, PhotoSteps.Adjust(default)), 3, 3));
        Color With(Tone tone) => At(Run(image, PhotoSteps.Adjust(tone)), 3, 3);
        Check.True(With(new Tone(Brightness: 40)).G > 110 && With(new Tone(Brightness: -40)).G < 90);
        var vivid = With(new Tone(Saturation: 80));
        Check.True(vivid.R - vivid.B > 50, $"{vivid}");
        var plain = With(new Tone(Saturation: -100));
        Check.True(Near(plain.R, plain.G, 1) && Near(plain.G, plain.B, 1), $"{plain}");
        Check.True(With(new Tone(Temperature: 60)).R > 130 && With(new Tone(Temperature: 60)).B < 75);
        Check.True(With(new Tone(Shadows: 80)).G > 110);
        var gray = At(Run(image, PhotoSteps.Grayscale()), 0, 0);
        Check.Equal((gray.R, gray.R), (gray.G, gray.B));
        // 흐릿하게 몰린 밝기를 펴면 가장 어두운 곳과 밝은 곳이 더 벌어진다.
        var dull = Gradient(100, 100);
        for (var i = 0; i < dull.Data.Length; i += 4) dull.Data[i] = dull.Data[i + 1] = dull.Data[i + 2] = (byte)(90 + i / 4 % 100 * 0.6);
        var spread = Run(dull, PhotoSteps.AutoLevels());
        Check.True(At(spread, 99, 50).G - At(spread, 0, 50).G > 75, $"{At(spread, 0, 50).G}~{At(spread, 99, 50).G}");
    }

    public static void 사진_모자이크와_흐리게는_고른_범위만_바꾼다()
    {
        var image = Gradient(120, 100);
        var area = new Region(new Rect(20, 20, 40, 40));
        var mosaic = Run(image, PhotoSteps.Pixelate(10, area));
        Check.Equal(At(image, 19, 19), At(mosaic, 19, 19));
        Check.Equal(At(image, 60, 60), At(mosaic, 60, 60));
        Check.Equal(At(mosaic, 20, 20), At(mosaic, 29, 29));
        Check.True(At(mosaic, 20, 20) != At(mosaic, 30, 20));
        // 흐리게는 또렷한 경계를 풀되 범위 밖은 건드리지 않는다.
        var edge = Solid(100, 60, Colors.Black);
        for (var y = 0; y < 60; y++)
            for (var x = 50; x < 100; x++) for (var c = 0; c < 3; c++) edge.Data[(y * 100 + x) * 4 + c] = 255;
        var soft = Run(edge, PhotoSteps.Blur(12, new Region(new Rect(30, 0, 40, 30))));
        Check.True(At(soft, 48, 10).R is > 60 and < 200, $"{At(soft, 48, 10)}");
        Check.Equal(Colors.Black, At(soft, 48, 40));
        var round = Run(image, PhotoSteps.Erase(new Region(new Rect(20, 20, 40, 40), Ellipse: true)));
        Check.Equal((byte)0, At(round, 40, 40).A);
        Check.Equal((byte)255, At(round, 21, 21).A);
        Check.True(Near(At(Run(Solid(50, 50, Colors.Orange), PhotoSteps.Blur(20)), 2, 2).G, Colors.Orange.G, 2), "고른 색은 흐려도 그대로다");
    }

    public static void 사진에_글씨와_도형과_그림을_얹는다()
    {
        var image = Solid(300, 200, Colors.White);
        var box = PhotoSteps.MeasureText("가나다", new Point(40, 50), new TextLook(40, Colors.Red));
        Check.True(box.Width is > 90 and < 160 && box.Height is > 40 and < 70, $"{box}");
        var written = Run(image, PhotoSteps.Text("가나다", new Point(40, 50), new TextLook(40, Colors.Red, Bold: true)));
        bool HasRed(Pixels p, Rect r) => Enumerable.Range((int)r.Y, (int)r.Height).Any(y => Enumerable.Range((int)r.X, (int)r.Width).Any(x => At(p, x, y) is { R: > 200, G: < 60, B: < 60 }));
        Check.True(HasRed(written, box) && !HasRed(written, new Rect(0, 120, 300, 80)));
        var shaped = Run(image, PhotoSteps.Shape(ShapeKind.Rectangle, new Point(50, 50), new Point(150, 120), Colors.Blue, 6, Colors.Yellow),
            PhotoSteps.Shape(ShapeKind.Arrow, new Point(200, 180), new Point(260, 60), Colors.Green, 8));
        Check.Equal(Colors.Blue, At(shaped, 50, 80));
        Check.Equal(Colors.Yellow, At(shaped, 100, 80));
        Check.Equal(Colors.Green, At(shaped, 230, 120));
        var overlaid = Run(image, PhotoSteps.Overlay(Solid(10, 10, Colors.Black).ToBitmap(), "점", new Point(100, 100), 40, null, 0.5, 0));
        Check.True(Near(At(overlaid, 120, 120).R, 128) && At(overlaid, 99, 99) == Colors.White);
        Check.True(Refused(() => Run(image, PhotoSteps.Text("밖", new Point(900, 900), new TextLook(20, Colors.Red)))).Contains("밖이에요"));
    }

    public static void AI가_줄인_그림에서_짚은_자리는_사진의_픽셀로_바뀐다()
    {
        // 4000×2000 사진을 4분의 1로 줄여 보냈고, 왼쪽 위가 (400, 200)인 부분이었다.
        var view = new PhotoView("v1", 4, 400, 200, 4000, 2000, 0);
        Check.Equal(new Rect(440, 280, 400, 200), PhotoTools.Area(Json("""{"x":10,"y":20,"width":100,"height":50}"""), "crop", view));
        var small = new PhotoView("v2", 2, 0, 0, 200, 100, 0);
        var filled = Edit(Gradient(200, 100), """[{"op":"fill","x":10,"y":10,"width":20,"height":10,"color":"#112233"}]""", small);
        Check.Equal(Color.FromRgb(0x11, 0x22, 0x33), At(filled, 20, 20));
        Check.Equal(Color.FromRgb(0x11, 0x22, 0x33), At(filled, 59, 39));
        Check.True(At(filled, 60, 40) != Color.FromRgb(0x11, 0x22, 0x33));
        // resize의 크기는 보낸 그림이 아니라 사진의 픽셀이다.
        Check.Equal(50, Edit(Gradient(200, 100), """[{"op":"resize","width":50}]""", small).Width);

        var (picture, shown) = PhotoTools.Render(Gradient(200, 100).ToBitmap(), null, 100, "v3", 7);
        Check.Equal(new PhotoView("v3", 2, 0, 0, 200, 100, 7), shown);
        Check.Equal("image/jpeg", AutomationResult.MimeOf(picture));
        var (_, part) = PhotoTools.Render(Gradient(200, 100).ToBitmap(), new Rect(50, 20, 40, 40), 120, "v4", 0);
        Check.True(part.X == 50 && part.Y == 20 && Math.Abs(part.Scale - 1 / 3.0) < 1e-9, "작은 부분은 키워서 보낸다");
    }

    public static void AI의_사진_고치기는_틀리면_알아듣게_거절한다()
    {
        var image = Gradient(100, 100);
        Check.True(Refused(() => Edit(image, """[{"op":"cut"}]""")).Contains("모르는 op"));
        Check.True(Refused(() => Edit(image, """[{"op":"crop","x":1,"y":1}]""")).Contains("width"));
        Check.True(Refused(() => Edit(image, """[{"op":"adjust"}]""")).Contains("brightness"));
        Check.True(Refused(() => Edit(image, """[{"op":"text","text":"가","x":1,"y":1,"color":"빨강"}]""")).Contains("#RRGGBB"));
        Check.True(Refused(() => Edit(image, """[{"op":"fill","x":1,"y":1,"width":5,"height":5}]""")).Contains("color"));
        // 자르고 나면 자리가 달라지므로 같은 호출에서 이어서 짚지 못한다. 자리를 쓰지 않는 것은 괜찮다.
        Check.True(Refused(() => Edit(image, """[{"op":"rotate","angle":90},{"op":"blur","x":1,"y":1,"width":5,"height":5}]""")).Contains("따로 불러"));
        Check.Equal(50, Edit(image, """[{"op":"crop","x":0,"y":0,"width":50,"height":50},{"op":"grayscale"}]""").Width);
        Check.Equal("undo", PhotoTools.HistoryOp(Json("""[{"op":"undo"}]""")));
        Check.True(Refused(() => PhotoTools.HistoryOp(Json("""[{"op":"undo"},{"op":"sepia"}]"""))).Contains("따로"));
    }

    public static void 사진_편집은_한_번에_되돌아가고_실패하면_아무것도_바꾸지_않는다()
    {
        var original = Gradient(60, 40).ToBitmap();
        var editor = new PhotoEditor(original);
        void Apply(params PhotoStep[] steps) => Task.Run(() => editor.ApplyAsync(steps)).GetAwaiter().GetResult();
        Apply(PhotoSteps.Grayscale(), PhotoSteps.Crop(new Rect(0, 0, 30, 20)));
        Check.True(editor is { IsDirty: true, CanUndo: true } && editor.Current.PixelWidth == 30 && editor.Layout != 0);
        Check.True(editor.Undo() && editor.Current == original && !editor.IsDirty && editor.Layout == 0);
        Check.True(editor.Redo() && editor.Current.PixelWidth == 30);
        var before = editor.Current;
        Refused(() => Apply(PhotoSteps.Sepia(), PhotoSteps.Crop(new Rect(500, 500, 5, 5))));
        Check.True(editor.Current == before);
        var layout = editor.Layout;
        Apply(PhotoSteps.Sepia());
        Check.Equal(layout, editor.Layout, "색만 바꾸면 짚어 둔 자리가 그대로 맞는다");
        editor.MarkSaved(editor.Current);
        Check.True(!editor.IsDirty && editor.Reset() && editor.IsDirty && editor.Current == original && editor.Undo() && !editor.IsDirty);
    }

    public static void 사진을_저장하면_찍은_정보는_남고_방향은_바로_선다()
    {
        var folder = Directory.CreateTempSubdirectory("photo-test-").FullName;
        try
        {
            var source = Path.Combine(folder, "사진.jpg");
            var encoder = new JpegBitmapEncoder();
            var metadata = new BitmapMetadata("jpg");
            metadata.SetQuery("System.Photo.Orientation", (ushort)6);
            metadata.CameraModel = "시험 카메라";
            encoder.Frames.Add(BitmapFrame.Create(ImageFiles.FlattenOnWhite(Gradient(60, 40).ToBitmap()), null, metadata, null));
            using (var stream = File.Create(source)) encoder.Save(stream);

            var edited = Run(Gradient(60, 40), PhotoSteps.Rotate(90)).ToBitmap();
            var suggested = PhotoFile.SuggestPath(source, edited);
            Check.Equal("사진-편집.jpg", Path.GetFileName(suggested));
            PhotoFile.Save(edited, suggested, source);
            // 원본을 읽으면서 그 자리에 덮어쓰는 것도 된다.
            PhotoFile.Save(edited, source, source);
            foreach (var path in new[] { suggested, source })
            {
                using var stream = File.OpenRead(path);
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                Check.Equal("40x60", $"{frame.PixelWidth}x{frame.PixelHeight}");
                var saved = (BitmapMetadata)frame.Metadata;
                Check.Equal("시험 카메라", saved.CameraModel);
                Check.Equal((ushort)1, (ushort)saved.GetQuery("System.Photo.Orientation"));
            }
            var clear = Run(Gradient(60, 40), PhotoSteps.Erase(new Region(new Rect(0, 0, 10, 10)))).ToBitmap();
            Check.Equal("사진-편집.png", Path.GetFileName(PhotoFile.SuggestPath(source, clear)));
            Check.Equal("그림-편집.png", Path.GetFileName(PhotoFile.SuggestPath(Path.Combine(folder, "그림.bmp"), clear)));
            Check.Equal("그림-편집.bmp", Path.GetFileName(PhotoFile.SuggestPath(Path.Combine(folder, "그림.bmp"), edited)));
            Check.Equal("그림-편집.jpg", Path.GetFileName(PhotoFile.SuggestPath(Path.Combine(folder, "그림.heic"), edited)));
            Check.Equal(2, Directory.GetFiles(folder).Length, "쓰다 만 파일이 남지 않는다");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
