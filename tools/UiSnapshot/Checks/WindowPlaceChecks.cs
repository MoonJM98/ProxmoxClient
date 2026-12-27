using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Settings;

namespace UiSnapshot.Checks;

/// <summary>PC 의 창 — 닫은 크기·자리·최대화로 다시 열고, 그 자리가 없어졌으면 보이는 곳에 연다.</summary>
public static class WindowPlaceChecks
{
    private static AppSettings Stored => new AppSettingsStore().LoadAsync().GetAwaiter().GetResult();

    public static async Task RunAsync(CheckContext c)
    {
        if (PlatformInfo.IsTouch) return; // 창을 따로 쓰지 않는다

        await MainAsync(c);
        await LostScreenAsync(c);
        await ConsolesAsync(c);
        await SettingsAsync(c);
    }

    private static async Task MainAsync(CheckContext c)
    {
        await KeepAsync(c, null);
        var window = Open(c);
        (window.Width, window.Height, window.Position) = (1000, 700, new PixelPoint(120, 90));
        TablesChecks.RunTimers(c, 500);
        window.Close();
        window = Open(c);
        c.Check("다시 연 창", "닫은 크기와 자리", Look(window), Look(window) == "1000×700 @120,90 Normal");

        // 최대화 — 상태보다 크기가 먼저 바뀐다
        (window.Width, window.Height, window.Position) = (1800, 1000, default);
        window.WindowState = WindowState.Maximized;
        TablesChecks.RunTimers(c, 500);
        window.WindowState = WindowState.Minimized;
        TablesChecks.RunTimers(c, 500);
        window.Close();
        window = Open(c);
        c.Check("최대화한 뒤 최소화해 둔 채 닫은 창", "최대화로 열고, 풀면 그 전의 크기", Look(window), Look(window) == "1000×700 @120,90 Maximized");
        window.WindowState = WindowState.Normal;
        TablesChecks.RunTimers(c, 500);
        window.WindowState = WindowState.FullScreen;
        TablesChecks.RunTimers(c, 500);
        window.Close();
        window = Open(c);
        c.Check("전체 화면으로 닫은 창", "그 전의 크기로", Look(window), Look(window) == "1000×700 @120,90 Normal");
        window.Close();
    }

    /// <summary>모니터를 뗐거나 해상도가 줄었다.</summary>
    private static async Task LostScreenAsync(CheckContext c)
    {
        var bad = new List<string>();
        foreach (var place in new[] { new WindowPlace(1000, 700, 5000, 200, false), new WindowPlace(1000, 700, -3000, -900, true), new WindowPlace(3000, 2000, 100, 100, false) })
        {
            await KeepAsync(c, place);
            var window = Open(c);
            var area = window.Screens.Primary!.WorkingArea;
            if (!area.Contains(new PixelRect(window.Position, PixelSize.FromSize(window.ClientSize, 1)))) bad.Add($"{place} → {Look(window)} (화면 {area})");
            window.Close();
        }

        c.Check("화면 밖이던 창", "다 보이는 곳으로", string.Join(" / ", bad), bad.Count == 0);
        await KeepAsync(c, null);
    }

    /// <summary>콘솔 창 — 셸과 게스트 화면의 크기를 따로 기억한다.</summary>
    private static async Task ConsolesAsync(CheckContext c)
    {
        ConsoleWindows.IsEnabled = true;
        var guest = Screen.Guest(c, 100);
        await c.Wait(ConsoleLauncher.OpenNodeShellAsync(c.Session.Api, "pve1"));
        await c.Wait(ConsoleLauncher.OpenAsync(c.Session, guest, ConsoleProtocol.Vnc));
        c.Pump(500);
        var (shell, screen) = (ConsoleWindows.All[0], ConsoleWindows.All[1]);
        (shell.Width, shell.Height) = (900, 500);
        (screen.Width, screen.Height) = (700, 640);
        c.Pump(500);
        ConsoleWindows.CloseAll();
        c.Pump(300);
        await c.Wait(ConsoleLauncher.OpenNodeShellAsync(c.Session.Api, "pve2"));
        await c.Wait(ConsoleLauncher.OpenAsync(c.Session, guest, ConsoleProtocol.Vnc));
        c.Pump(500);
        var sizes = string.Join(" · ", ConsoleWindows.All.Select(w => $"{w.Title} {w.ClientSize.Width}×{w.ClientSize.Height}"));
        ConsoleWindows.CloseAll();
        ConsoleWindows.IsEnabled = false;
        await c.Wait(new AppSettingsStore().UpdateAsync(s => s with { ShellWindow = null, ScreenWindow = null }));
        c.Check("다시 연 콘솔 창", "셸 900×500, 게스트 화면 700×640", sizes, sizes.Contains("900×500") && sizes.EndsWith("700×640"));
    }

    /// <summary>설정 화면을 연 사이에 닫은 콘솔 창 — [저장]이 그 크기를 되돌리지 않는다.</summary>
    private static async Task SettingsAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await c.Wait(AppServices.Navigator.PushViewAsync("설정", new AppSettingsPage(Stored)));
        c.Pump(300);
        await c.Wait(new AppSettingsStore().UpdateAsync(s => s with { ShellWindow = new WindowPlace(900, 500, 10, 10, false) }));
        Screen.Click(c, "AppSettingsWindow_12");
        c.WaitFor(() => c.Nav.CurrentPage == home);
        c.Check("설정을 저장한 뒤의 셸 창 크기", "900×500", $"{Stored.ShellWindow}", c.Nav.CurrentPage == home && Stored.ShellWindow is { Width: 900, Height: 500 });
        await c.Wait(new AppSettingsStore().UpdateAsync(s => s with { ShellWindow = null }));
    }

    private static Window Open(CheckContext c)
    {
        var window = new Window { Width = 1280, Height = 820, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        WindowPlaces.Remember(window, Stored.MainWindow, (settings, place) => settings with { MainWindow = place });
        window.Show();
        c.Pump(500);
        return window;
    }

    private static string Look(Window window) => $"{window.ClientSize.Width}×{window.ClientSize.Height} @{window.Position.X},{window.Position.Y} {window.WindowState}";

    private static Task KeepAsync(CheckContext c, WindowPlace? place) => c.Wait(new AppSettingsStore().UpdateAsync(s => s with { MainWindow = place }));
}
