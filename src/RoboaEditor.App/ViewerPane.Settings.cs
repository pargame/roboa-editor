using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RoboaEditor.App;

// 설정 메뉴와, 사용자가 시켜서 하는 업데이트.
public partial class ViewerPane
{
    private const string CheckGlyph = "";

    private bool _checkingUpdate;

    /// <summary>창 메뉴에 그대로 펼쳐 넣는 설정 항목. 자동 업데이트, 지금 업데이트 확인, 새 창으로 열기, 기본 앱으로 설정, 그리고 테마를 고르는 하위 메뉴가 있다.</summary>
    public IEnumerable<Control> SettingsMenuItems()
    {
        var settings = Settings.Current;
        var menu = new List<Control>();

        var auto = Item(MenuHeader("켤 때 자동으로 업데이트", settings.AutoUpdate), () =>
        {
            settings.AutoUpdate = !settings.AutoUpdate;
            var saved = settings.Save();
            ShowStatus(!saved ? "설정을 저장하지 못했어요. 이번에 켜 둔 동안에만 적용돼요"
                : settings.AutoUpdate ? "켤 때마다 새 버전을 확인해서 업데이트해요"
                : "자동 업데이트를 껐어요. 설정의 [지금 업데이트 확인]으로 업데이트할 수 있어요");
        });
        var check = Item(MenuHeader("지금 업데이트 확인", false), CheckForUpdate);
        // zip을 풀어 그 자리에서 쓰는 앱과 개발 빌드는 업데이트하지 않으므로 고를 것이 없다.
        auto.IsEnabled = Updater.IsSupported;
        check.IsEnabled = Updater.IsSupported && !_checkingUpdate;

        menu.Add(auto);
        menu.Add(check);
        menu.Add(new Separator());
        menu.Add(Item(MenuHeader("파일을 탭 말고 새 창으로 열기", settings.OpenInNewWindow), () =>
        {
            settings.OpenInNewWindow = !settings.OpenInNewWindow;
            var saved = settings.Save();
            ShowStatus(!saved ? "설정을 저장하지 못했어요. 이번에 켜 둔 동안에만 적용돼요"
                : settings.OpenInNewWindow ? "이제부터 여는 파일은 새 창에 열려요"
                : "이제부터 여는 파일은 이 창의 새 탭에 열려요");
        }));
        // 이미 다른 앱이 기본으로 잡힌 파일 종류는 Windows가 프로그램이 바꾸지 못하게 하므로, 고르는 화면까지만 데려간다.
        if (!AppInfo.IsAlpha) menu.Add(Item(MenuHeader("기본 앱으로 설정", false), () => ShowStatus(
            FileAssociations.OpenDefaultAppsSettings(_plugins)
                ? "Windows 설정에서 로보아 에디터로 열 파일 종류를 골라 주세요"
                : "Windows 설정을 열지 못했어요. 설정의 [앱 > 기본 앱]에서 골라 주세요")));
        var themes = new MenuItem { Header = MenuHeader("테마", false) };
        foreach (var (key, name) in Themes.Choices)
        {
            themes.Items.Add(Item(MenuHeader(name, key == Themes.Selected), () =>
            {
                Themes.Select(key);
                foreach (Window window in Application.Current.Windows) Themes.ApplyTitleBar(window);
                settings.Theme = key;
                if (!settings.Save()) ShowStatus("설정을 저장하지 못했어요. 이번에 켜 둔 동안에만 적용돼요");
            }));
        }
        menu.Add(themes);
        return menu;
    }

    /// <summary>앞에 체크 표시 자리를 둔 메뉴 글자. 표시가 없는 항목도 같은 자리를 비워 글자 줄을 맞춘다.</summary>
    internal static UIElement MenuHeader(string text, bool isChecked) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Children =
        {
            new TextBlock
            {
                Text = isChecked ? CheckGlyph : "",
                FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                Width = 24,
                VerticalAlignment = VerticalAlignment.Center,
            },
            new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
        },
    };

    private async void CheckForUpdate()
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        try
        {
            ShowStatus("새 버전이 있는지 확인하는 중이에요…");
            var (result, release) = await Updater.CheckAsync();
            if (release is null)
            {
                ShowStatus(result switch
                {
                    Updater.Check.UpToDate => $"최신 버전을 쓰고 있어요 ({AppInfo.Version})",
                    Updater.Check.OtherWindowOpen => "로보아 에디터 창이 또 열려 있어요. 다른 창을 닫고 다시 해 주세요",
                    Updater.Check.Unsupported => "알파와 개발용으로 빌드한 앱은 업데이트하지 않아요",
                    _ => "새 버전을 확인하지 못했어요. 인터넷 연결을 확인하고 다시 해 주세요",
                });
                return;
            }
            await InstallUpdateAsync(release, null, CheckForUpdate);
        }
        finally
        {
            _checkingUpdate = false;
        }
    }

    /// <summary>
    /// 이 버전이 열지 못하는 파일을 만났을 때 부른다. 켜 둔 채로 오래 쓰면 그사이 나온 버전이 여는 형식을 모를 수 있으므로,
    /// 새 버전이 있으면 업데이트해서 그 파일을 다시 열어 볼지 묻는다. 자동 업데이트를 껐으면 확인하지 않는다.
    /// </summary>
    private async void OfferUpdateFor(string path)
    {
        if (_checkingUpdate || !Settings.Current.AutoUpdate || !Updater.IsSupported) return;
        _checkingUpdate = true;
        try
        {
            var (_, release) = await Updater.CheckAsync();
            if (release is null) return;
            var answer = AskDialog.Ask(Host, "업데이트하고 다시 열어 볼까요?",
                $"지금 버전({AppInfo.Version})은 이 파일을 열 수 없는데, 새 버전({release.Version})이 나와 있어요.", "업데이트", cancel: "나중에");
            if (answer == MessageBoxResult.Yes) await InstallUpdateAsync(release, path, () => OfferUpdateFor(path));
        }
        finally
        {
            _checkingUpdate = false;
        }
    }

    /// <summary>
    /// 새 버전을 받아 앱을 끝낸다. 끝난 뒤 새 버전이 열어 둔 탭들을 다시 열고 reopen(없으면 보던 탭)을 보여 준다. 업데이트하면 앱이 꺼졌다 켜지므로 저장하지 않은 내용을
    /// 먼저 묻고, 도장을 저장하기로 했으면 저장이 끝난 뒤 retry로 다시 온다.
    /// </summary>
    private async Task InstallUpdateAsync(Updater.Release release, string? reopen, Action retry)
    {
        // 다른 탭과 다른 창에 고친 내용이 있어도 함께 닫히므로 모두 묻는다.
        if (Updater.IsInstalling || !MainWindow.ConfirmCloseAll(retry)) return;
        // 받는 동안 고친 내용은 묻지 않고 닫히므로 창을 잠가 둔다.
        MainWindow.SetAllEnabled(false);
        if (await Updater.InstallAsync(release, () => MainWindow.FilesToReopen(reopen),
                NativeMethods.MonitorPointOf(new System.Windows.Interop.WindowInteropHelper(Host).Handle)))
        {
            MainWindow.ClosingForUpdate = true;
            Application.Current.Shutdown();
            return;
        }
        MainWindow.SetAllEnabled(true);
        ShowStatus("업데이트하지 못했어요. 잠시 뒤 다시 해 주세요");
    }
}
