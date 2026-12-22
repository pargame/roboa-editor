using System.IO;
using RoboaEditor.App;

namespace RoboaEditor.Tests;

public static class WebEditorTests
{
    public static void 고치는_화면과_보기만_하는_화면을_목록에서_가려_읽는다()
    {
        var root = Directory.CreateTempSubdirectory("web-editors-").FullName;
        try
        {
            Add(root, "word", """{ "name": "편집기", "entry": "page.html", "formats": { ".DOCX": "docx" }, "allowedHosts": ["fonts.example"] }""");
            Add(root, "model", """{ "name": "3D 모델", "entry": "page.html", "views": [".step", ".stp"] }""");
            Add(root, "broken", "{");
            var editors = WebEditor.Load(root).OrderBy(e => e.Folder, StringComparer.Ordinal).ToList();
            Check.Equal(2, editors.Count);
            var (model, word) = (editors[0], editors[1]);
            Check.Equal(".step .stp", string.Join(' ', model.Views));
            Check.Equal(0, model.Formats.Count);
            Check.Equal("docx", word.FormatOf("보고서.docx"));
            Check.Equal(0, word.Views.Count);
            Check.True(word.AllowedHosts.Contains("FONTS.example"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Add(string root, string name, string manifest)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        File.WriteAllText(Path.Combine(folder, "editor.json"), manifest);
        File.WriteAllText(Path.Combine(folder, "page.html"), "");
    }
}
