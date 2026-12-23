using System.IO;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// plugins\&lt;이름&gt;\&lt;이름&gt;.dll 규칙으로 놓인 플러그인을 불러온다.
/// 폴더를 넣으면 붙고, 빼면 빠진다.
/// </summary>
public sealed class PluginHost : IDisposable
{
    private readonly List<IPlugin> _plugins = [];
    private readonly List<string> _failures = [];
    // Fork로 만든 묶음이 따로 만들어 가진 플러그인. 나머지는 원본과 함께 쓰므로 원본만 정리한다.
    private List<IPlugin>? _owned;

    public IReadOnlyList<IPlugin> Plugins => _plugins;
    public IReadOnlyList<string> Failures => _failures;
    public IEnumerable<IVideoBackend> VideoBackends => _plugins.OfType<IVideoBackend>();
    public IEnumerable<IImageDecoder> ImageDecoders => _plugins.OfType<IImageDecoder>();
    public IEnumerable<IDocumentRenderer> DocumentRenderers => _plugins.OfType<IDocumentRenderer>();
    public IEnumerable<IVideoEncoder> VideoEncoders => _plugins.OfType<IVideoEncoder>();
    public IEnumerable<ITableFormat> TableFormats => _plugins.OfType<ITableFormat>();

    /// <summary>폴더에서 찾은 플러그인 종류들. 아직 만들지는 않았다.</summary>
    public sealed record Found(IReadOnlyList<Type> Types, IReadOnlyList<string> Failures);

    public static PluginHost Load(string pluginsDirectory) => Create(Find(pluginsDirectory));

    /// <summary>
    /// 플러그인 DLL을 읽는다. 앱을 새로 받았거나 백신의 검사 기록이 지워진 뒤에는 DLL마다 검사를 기다리느라 몇 초씩 걸리므로, 화면을 막지 않게 다른 스레드에서 부른다.
    /// </summary>
    public static Found Find(string pluginsDirectory)
    {
        var types = new List<Type>();
        var failures = new List<string>();
        if (!Directory.Exists(pluginsDirectory)) return new Found(types, failures);

        foreach (var dir in Directory.EnumerateDirectories(pluginsDirectory))
        {
            var folder = Path.GetFileName(dir);
            var main = Path.Combine(dir, folder + ".dll");
            if (!File.Exists(main))
            {
                failures.Add($"{folder}: {folder}.dll이 없어요");
                continue;
            }
            try
            {
                var assembly = new PluginLoadContext(main).LoadFromAssemblyPath(main);
                types.AddRange(assembly.GetExportedTypes().Where(t =>
                    typeof(IPlugin).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false } &&
                    t.GetConstructor(Type.EmptyTypes) is not null));
            }
            catch (Exception ex)
            {
                failures.Add($"{folder}: {ex.Message}");
            }
        }
        return new Found(types, failures);
    }

    /// <summary>찾은 플러그인을 만든다. 화면 요소를 가진 플러그인이 있으므로 UI 스레드에서 부른다.</summary>
    public static PluginHost Create(Found found)
    {
        var host = new PluginHost();
        host._failures.AddRange(found.Failures);
        foreach (var type in found.Types)
        {
            try
            {
                host._plugins.Add((IPlugin)Activator.CreateInstance(type)!);
            }
            catch (Exception ex)
            {
                host._failures.Add($"{type.Assembly.GetName().Name}: {ex.Message}");
            }
        }
        return host;
    }

    /// <summary>
    /// 탭 하나가 쓸 묶음을 만든다. 동영상 엔진은 화면과 재생 상태를 하나씩만 가지므로 탭마다 새로 만들고,
    /// 파일을 받아 결과를 돌려주기만 하는 나머지 플러그인은 함께 쓴다. 돌려받은 묶음을 Dispose하면 새로 만든 것만 정리된다.
    /// </summary>
    public PluginHost Fork()
    {
        var fork = new PluginHost { _owned = [] };
        foreach (var plugin in _plugins)
        {
            if (plugin is IVideoBackend)
            {
                var own = (IPlugin)Activator.CreateInstance(plugin.GetType())!;
                fork._plugins.Add(own);
                fork._owned.Add(own);
            }
            else fork._plugins.Add(plugin);
        }
        fork._failures.AddRange(_failures);
        return fork;
    }

    public IVideoBackend? FindVideo(string extension) => VideoBackends.FirstOrDefault(p => Handles(p, extension));

    public IImageDecoder? FindImage(string extension) => ImageDecoders.FirstOrDefault(p => Handles(p, extension));

    public IDocumentRenderer? FindDocument(string extension) => DocumentRenderers.FirstOrDefault(p => Handles(p, extension));

    public ITableFormat? FindTable(string extension) => TableFormats.FirstOrDefault(p => Handles(p, extension));

    /// <summary>글을 고쳐 저장할 수 있는 문서 형식.</summary>
    public ITextDocumentFormat? FindText(string extension) =>
        _plugins.OfType<ITextDocumentFormat>().FirstOrDefault(p => Handles(p, extension));

    /// <summary>고치는 글을 옆에 미리 보여 줄 수 있는 문서 형식.</summary>
    public ITextPreviewFormat? FindPreview(string extension) =>
        _plugins.OfType<ITextPreviewFormat>().FirstOrDefault(p => Handles(p, extension));

    /// <summary>문단의 글자를 고쳐 저장할 수 있는 문서 형식.</summary>
    public IParagraphDocumentFormat? FindParagraphs(string extension) =>
        _plugins.OfType<IParagraphDocumentFormat>().FirstOrDefault(p => Handles(p, extension));

    /// <summary>이 확장자의 문서를 다른 문서 형식으로 바꿔 주는 변환기들.</summary>
    public IEnumerable<IDocumentConverter> FindConverters(string extension) =>
        _plugins.OfType<IDocumentConverter>().Where(p => Handles(p, extension));

    public IVideoEncoder? FindEncoder(string extension) => VideoEncoders.FirstOrDefault(p => Handles(p, extension));

    private static bool Handles(IPlugin plugin, string extension) =>
        plugin.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        foreach (var plugin in (_owned ?? _plugins).OfType<IDisposable>()) plugin.Dispose();
    }
}
