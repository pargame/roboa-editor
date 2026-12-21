using System.IO;
using System.IO.Compression;
using System.Text;
using RoboaEditor.Plugin.Documents;

namespace RoboaEditor.Tests;

// 한글 문서의 띄운 개체가 쪽 나누기에 끼치는 영향.
public static class HwpLayoutTests
{
    private const string Ns = "xmlns:hs=\"http://www.hancom.co.kr/hwpml/2011/section\" xmlns:hp=\"http://www.hancom.co.kr/hwpml/2011/paragraph\"";

    private static string Line(string text) => $"<hp:p><hp:run><hp:t>{text}</hp:t></hp:run></hp:p>";

    /// <summary>A4 한 쪽에 조금 못 미치는 글 앞에 긴 글상자를 하나 붙인 문서. wrap이 없으면 글상자를 넣지 않는다.</summary>
    private static string Hwpx(string? wrap, string vertRelTo = "PAPER")
    {
        var box = wrap is null ? "" :
            $"<hp:rect textWrap=\"{wrap}\"><hp:drawText><hp:subList>{string.Concat(Enumerable.Range(1, 30).Select(i => Line($"상자 {i}")))}</hp:subList></hp:drawText>" +
            "<hp:sz width=\"20000\" height=\"20000\"/>" +
            $"<hp:pos treatAsChar=\"0\" vertRelTo=\"{vertRelTo}\" horzRelTo=\"PAPER\" vertAlign=\"TOP\" horzAlign=\"LEFT\" vertOffset=\"20000\" horzOffset=\"20000\"/></hp:rect>";
        var section = $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><hs:sec {Ns}>" +
                      $"<hp:p><hp:run>{box}<hp:t>첫 줄</hp:t></hp:run></hp:p>" +
                      string.Concat(Enumerable.Range(1, 30).Select(i => Line($"본문 {i}"))) + "</hs:sec>";
        var path = Path.Combine(Path.GetTempPath(), $"roboa-layout-{Guid.NewGuid():N}.hwpx");
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        foreach (var (name, content) in new[] { ("mimetype", "application/hwp+zip"), ("Contents/section0.xml", section) })
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }
        return path;
    }

    private static int Pages(string path)
    {
        try
        {
            // 직접 쪽을 나누는 길을 본다. rhwp가 그리면 이 길을 타지 않는다.
            using var document = new HwpRenderer { UseRhwp = false }.Open(path);
            // 띄운 개체를 그리는 길도 지나가게 한 쪽씩 그려 본다.
            for (var i = 0; i < document.PageCount; i++) document.RenderPage(i, 0.5);
            return document.PageCount;
        }
        finally
        {
            File.Delete(path);
        }
    }

    public static void ObjectsOverTextKeepPageCount()
    {
        var plain = Pages(Hwpx(null));
        Check.Equal(1, plain);
        Check.Equal(plain, Pages(Hwpx("IN_FRONT_OF_TEXT")));
        Check.Equal(plain, Pages(Hwpx("BEHIND_TEXT")));
    }

    public static void ObjectsBesideTextTakeRoomOnTheirPage()
    {
        // 종이 기준으로 자리를 차지하는 글상자는 그 쪽에 자리를 잡고 본문이 그 아래로 밀린다.
        Check.Equal(2, Pages(Hwpx("TOP_AND_BOTTOM")));
        // 문단 기준으로 자리를 차지하는 글상자는 본문 흐름에 그대로 놓인다.
        Check.Equal(2, Pages(Hwpx("TOP_AND_BOTTOM", "PARA")));
    }
}
