using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;

namespace ProxmoxClient.UI;

public partial class App : Application
{
    private readonly IStyle _phone = Theme("Phone");
    private Core.Settings.AppSettings _settings = new();

    public override void Initialize()
    {
        // 처리하지 못한 예외(앱이 죽는 원인)를 기록 파일에 남긴다 — 설정 > 일반 > 진단에서 보거나 저장한다
        AppLog.InstallGlobalHandlers();
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) => AppLog.LogDispatcherException(e.Exception);
        _settings = new Core.Settings.AppSettingsStore().LoadAsync().GetAwaiter().GetResult();
        L.InitializeCulture(_settings.Language);
        AccessibleNames.Install();
        PullSlop.Install();
        RollStop.Install();
        PickerWheel.Install();
        AvaloniaXamlLoader.Load(this);
        TextScale.Install(this, _settings.TextPercent);

        // 휴대폰·태블릿은 같은 모양에 손가락 크기만 키운다(데스크톱은 WPF 와 같은 크기)
        if (PlatformInfo.IsTouch) Styles.Add(Theme("Mobile"));
        ApplyLayout();

        // 입력 칸의 기본 메뉴 — 테마에는 영어만 있다
        Resources["StringTextFlyoutCutText"] = L.T("Common_Cut");
        Resources["StringTextFlyoutCopyText"] = L.T("Common_Copy");
        Resources["StringTextFlyoutPasteText"] = L.T("Common_Paste");
    }

    private static IStyle Theme(string name)
    {
        return new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://ProxmoxClient.UI/"))
        {
            Source = new Uri($"avares://ProxmoxClient.UI/Themes/{name}.axaml")
        };
    }

    /// <summary>휴대폰은 본문을 가운데로 모으고 덜 자주 새로 고친다 — 배치가 바뀔 때도 부른다.</summary>
    internal void ApplyLayout()
    {
        Styles.Remove(_phone);
        if (!PlatformInfo.IsDesktop) Styles.Add(_phone);
        Core.Settings.AppSettings.MinRefreshIntervalSeconds = PlatformInfo.IsDesktop ? 1 : 2;
        Core.Settings.AppSettings.DefaultRefreshIntervalSeconds = PlatformInfo.IsDesktop ? 1 : 5;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
        {
            activatable.Activated += (_, _) => AppLifecycle.SetForeground(true);
            activatable.Deactivated += (_, _) => AppLifecycle.SetForeground(false);
        }

        switch (ApplicationLifetime)
        {
            case IActivityApplicationLifetime activity:
                // 액티비티가 다시 만들어져도 같은 셸(페이지 스택·연결된 터미널)을 다시 붙인다
                activity.MainViewFactory = () => AppShell.Shared;
                break;
            case ISingleViewApplicationLifetime singleView:
                singleView.MainView = AppShell.Shared;
                break;
            case IClassicDesktopStyleApplicationLifetime desktop:
                desktop.Exit += (_, _) =>
                {
                    VpnTunnel.Shutdown(); // 터널(openvpn 프로세스)을 남기지 않는다
                    ClipboardHelper.KeepAfterExit();
                };
                desktop.MainWindow = new Window
                {
                    Title = "Proxmox Client",
                    Width = 1280,
                    Height = 820,
                    MinWidth = 900,
                    MinHeight = 600,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://ProxmoxClient.UI/Assets/app.ico"))),
                    Content = new AppShell()
                };
                WindowPlaces.Remember(desktop.MainWindow, _settings.MainWindow, (settings, place) => settings with { MainWindow = place });
                Views.Console.ConsoleWindows.FollowMain(desktop.MainWindow);
                break;
        }

        if (ScreenSecurity.IsSupported) _ = ApplyScreenSecurityAsync();
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>저장된 "화면 보호" 설정을 시작할 때 건다(지원하는 플랫폼만).</summary>
    private static async Task ApplyScreenSecurityAsync()
    {
        try
        {
            var settings = await new Core.Settings.AppSettingsStore().LoadAsync();
            ScreenSecurity.Set(settings.SecureScreen);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"screen security setting not loaded: {ex.Message}");
        }
    }
}
