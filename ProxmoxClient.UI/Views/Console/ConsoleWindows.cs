using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>같은 창인지 가르는 값 — 서버 연결과 대상·종류.</summary>
public readonly record struct ConsoleTargetKey(ProxmoxApiClient Api, string Target);

/// <summary>
///     PC 의 콘솔·터미널 창 — 대상과 종류마다 하나씩, 이미 열려 있으면 앞으로 가져온다.
///     창을 여러 개 쓸 수 없는 기기(휴대폰·태블릿)는 앱 화면 안의 페이지로 연다.
/// </summary>
public static class ConsoleWindows
{
    private static readonly List<ConsoleWindow> Opened = [];

    /// <summary>콘솔을 창으로 연다 — PC 만. 헤드리스 검사는 직접 켠다.</summary>
    public static bool IsEnabled { get; set; } =
        Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;

    public static IReadOnlyList<ConsoleWindow> All => Opened;

    /// <summary>콘솔·터미널이면 창으로 열고 true. 다른 화면이거나 창을 쓸 수 없으면 false.</summary>
    /// <param name="another">같은 것이 열려 있어도 하나 더 연다 — 노드 셸은 열 때마다 새 셸이다.</param>
    public static bool TryShow(ViewModelBase viewModel, bool another = false)
    {
        if (!IsEnabled || KeyOf(viewModel) is not { } key) return false;

        if (!another && Opened.Find(w => w.Target == key) is { } open)
        {
            open.BringToFront();
            return true;
        }

        var window = new ConsoleWindow(viewModel, key);
        if (another)
        {
            var number = 2;
            while (Opened.Exists(w => w.Target == key && w.Title!.EndsWith($"({number})", StringComparison.Ordinal))) number++;
            window.Title += $" ({number})";
        }

        // 셸과 게스트 화면은 알맞은 크기가 달라 따로 기억한다
        var settings = new AppSettingsStore().LoadAsync().GetAwaiter().GetResult();
        if (viewModel is TerminalViewModel) WindowPlaces.Remember(window, settings.ShellWindow, (s, place) => s with { ShellWindow = place });
        else WindowPlaces.Remember(window, settings.ScreenWindow, (s, place) => s with { ScreenWindow = place });
        Place(window, AppServices.Navigator.Window);
        Opened.Add(window);
        window.Closed += (_, _) => Opened.Remove(window);
        window.Show();
        return true;
    }

    private static ConsoleTargetKey? KeyOf(ViewModelBase viewModel)
    {
        return viewModel switch
        {
            ConsoleViewModel c => new ConsoleTargetKey(c.Session!.Api, $"{c.Protocol}/{c.Guest.VmId}"),
            TerminalViewModel { Target: { Kind: { } kind } target } t =>
                new ConsoleTargetKey(t.Api, $"{kind.ApiSegment()}/{target.VmId}"),
            // 인자(Ceph 설치의 버전·저장소)가 다르면 다른 창 — 옛 창으로 가면 옛 인자로 다시 실행된다
            TerminalViewModel t => new ConsoleTargetKey(t.Api, $"node/{t.Target.Node}/{t.Target.Command}/{t.Target.CommandOptions}"),
            _ => null
        };
    }

    /// <summary>
    ///     메인 창 오른쪽에 자리가 있으면 그 옆에, 없으면 메인 창에서 조금 어긋나게. 열 때마다 조금씩 더 옮겨 뒤에 있는 창의
    ///     제목이 보이게 한다.
    /// </summary>
    private static void Place(ConsoleWindow window, Window? main)
    {
        if (main?.Screens.ScreenFromWindow(main) is not { Scaling: var scaling } screen) return;

        window.Icon = main.Icon;
        var right = main.Position.X + (int)((main.FrameSize ?? main.ClientSize).Width * scaling);
        var beside = right + (int)(window.Width * scaling) <= screen.WorkingArea.Right;
        var step = (int)(36 * scaling) * (Opened.Count % 6 + (beside ? 0 : 1));
        WindowPlaces.Put(window, screen, new PixelPoint((beside ? right : main.Position.X) + step, main.Position.Y + step));
    }

    /// <summary>서버를 떠나면 그 서버의 창이 함께 닫힌다 — 잃는 것이 있으면 묻는다.</summary>
    public static Task<bool> ConfirmCloseAsync(ProxmoxApiClient api)
    {
        return ConfirmCloseAsync([.. Opened.Where(w => w.Target.Api == api)]);
    }

    private static async Task<bool> ConfirmCloseAsync(IReadOnlyCollection<Window?> windows)
    {
        if (QuestionFor(windows) is { } question && !await AppServices.Dialogs.ShowAsync(question)) return false;

        await FileTransfer.StopAsync(windows);
        return true;
    }

    private static IReadOnlyCollection<Window?> Everything => [AppServices.Navigator.Window, .. Opened];

    /// <summary>앱을 끝내면 잃는 것이 있어 메인 창이 묻는다.</summary>
    public static bool AsksBeforeExit => QuestionFor(Everything) is not null;

    /// <summary>창들을 닫으면 잃는 것을 한 번에 묻는 글 — 멈추는 파일, 저장하지 않은 글, 끊기는 터미널. 없으면 null.</summary>
    private static DialogRequest? QuestionFor(IReadOnlyCollection<Window?> windows)
    {
        var losses = new List<string>();
        if (FilesIn(windows) is { } files) losses.Add(files);
        var unsaved = AppServices.Navigator.UnsavedTitles.ToList();
        if (AppServices.Dialogs.Sheet is FormSheet { HasDraft: true } sheet) unsaved.Add(sheet.Title);
        if (unsaved.Count > 0) losses.Add(L.T("Con_CloseUnsaved", Bullets(unsaved)));

        var onlyTerminals = losses.Count == 0;
        var terminals = windows.OfType<ConsoleWindow>().Where(w => w.HasConnectedTerminal).Select(w => w.Title!).ToList();
        if (terminals.Count > 0) losses.Add(L.T("Con_CloseAllText", terminals.Count, Bullets(terminals)));
        return losses.Count == 0 ? null
            : new DialogRequest(L.T(onlyTerminals ? "Con_CloseAllTitle" : "Con_CloseTitle"), string.Join("\n\n", losses))
            {
                ConfirmText = L.T(onlyTerminals ? "Con_CloseAllConfirm" : "Common_Close"), IsDestructive = true
            };
    }

    /// <summary>창들을 닫으면 멈추는 파일을 알리는 글 — 없으면 null.</summary>
    internal static string? FilesIn(IReadOnlyCollection<Window?> windows)
    {
        return FileTransfer.In(windows) is { Count: > 0 } files ? L.T("Con_CloseFiles", Bullets(files)) : null;
    }

    private static string Bullets(IEnumerable<string> names) => string.Join("\n", names.Select(name => "• " + name));

    /// <summary>창을 모두 닫는다 — <paramref name="api" /> 를 주면 그 서버 것만(서버를 떠났다).</summary>
    public static void CloseAll(ProxmoxApiClient? api = null)
    {
        foreach (var window in Opened.Where(w => api is null || w.Target.Api == api).ToList()) window.Close();
    }

    /// <summary>메인 창을 닫으면 콘솔 창도 닫아 앱을 끝낸다. 잃는 것이 있으면 먼저 묻는다(macOS ⌘Q 도).</summary>
    public static void FollowMain(Window main)
    {
        var asking = false;
        main.Closing += async (_, e) =>
        {
            if (e.IsProgrammatic || e.CloseReason == WindowCloseReason.OSShutdown || !AsksBeforeExit) return;

            e.Cancel = true;
            if (asking) return; // 답하기 전에 또 눌렀다

            asking = true;
            DialogLayer.BringToFront(main);
            if (await ConfirmCloseAsync(Everything)) main.Close();
            asking = false;
        };
        main.Closed += (_, _) => CloseAll();
    }

    /// <summary>콘솔 창을 보던 중에 메인 창의 화면이 열렸다(작업 로그 등) — 메인 창을 앞으로.</summary>
    public static void ShowMain(Window? main)
    {
        if (main is not null && Opened.Exists(w => w.IsActive)) DialogLayer.BringToFront(main);
    }
}
