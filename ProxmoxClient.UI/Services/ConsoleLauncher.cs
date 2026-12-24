using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.SpiceSetup;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     콘솔 열기 규칙 한 곳(WPF ConsoleWindows 와 같다) — CT 는 termproxy 터미널, VM 은 디스플레이가 RDP 면 RDP,
///     아니면 VNC. VM 직렬 터미널과 노드 셸(업그레이드·Ceph 설치 명령 포함)도 같은 터미널 화면을 쓴다.
///     PC 에서는 새 창으로 열린다(<see cref="Navigator.PushAsync" />).
/// </summary>
public static class ConsoleLauncher
{
    /// <summary>
    ///     게스트 기본 콘솔 — 휴대폰은 쓸 수 있는 방식이 여럿이면 고르게 한다(PC·태블릿은 콘솔 옆 ▾ 에서 고른다).
    /// </summary>
    public static async Task OpenGuestAsync(ServerSession session, PveResource guest)
    {
        if (guest.IsTemplate)
        {
            AppServices.Dialogs.Toast(L.T("MainWindow_M07"));
            return;
        }

        if (guest.Kind == ResourceKind.Lxc)
        {
            await AppServices.Navigator.PushAsync(new TerminalViewModel(session.Api,
                ConsoleTarget.ForGuest(guest.Node, guest.Kind, guest.VmId), Title(guest), guest, session));
            return;
        }

        var kinds = await GuestConsoleKinds.DetectAsync(session.Api, guest);
        if (PlatformInfo.IsDesktop || !kinds.Known)
            await OpenAsync(session, guest, kinds.Rdp ? ConsoleProtocol.Rdp : ConsoleProtocol.Vnc);
        else
            await ChooseAsync(session, guest, kinds);
    }

    /// <summary>쓸 수 있는 방식 중에서 고르는 시트 — 하나뿐이면 바로 연다. 맨 위가 기본.</summary>
    private static async Task ChooseAsync(ServerSession session, PveResource guest, GuestConsoleKinds kinds)
    {
        var ways = new List<SheetAction>();
        if (kinds.Rdp) Add(L.T("Console_KindRdp"), "IconMonitor", () => OpenAsync(session, guest, ConsoleProtocol.Rdp));
        Add(L.T("Console_KindVnc"), "IconMonitor", () => OpenAsync(session, guest, ConsoleProtocol.Vnc));
        if (kinds.Spice && guest.IsRunning && SpiceLaunchers.IsSupported)
            Add("SPICE", "IconExternal", () => OpenSpiceAsync(session, guest));
        if (kinds.Serial) Add(L.T("Console_KindSerial"), "IconTerminal", () => OpenSerialAsync(session, guest));

        var chosen = ways[0];
        if (ways.Count > 1)
        {
            var sheet = new RowDetailSheet(L.T("Con_ChooseTitle"), null, StatusLevel.Neutral, [], [], ways);
            await AppServices.Dialogs.ShowSheetAsync(sheet);
            chosen = sheet.Chosen;
        }

        if (chosen?.Tag is Func<Task> open) await open();

        void Add(string label, string icon, Func<Task> run) =>
            ways.Add(new SheetAction(label, icon, ways.Count == 0, false, run));
    }

    /// <summary>VM 화면을 고른 방식으로 — 디스플레이 설정이 무엇이든 그대로 연다.</summary>
    public static Task OpenAsync(ServerSession session, PveResource guest, ConsoleProtocol protocol)
    {
        return AppServices.Navigator.PushAsync(new ConsoleViewModel(session, guest, protocol));
    }

    /// <summary>VM 직렬 터미널(웹 UI 의 xterm.js) — VM 에 직렬 포트가 있어야 한다.</summary>
    public static Task OpenSerialAsync(ServerSession session, PveResource guest)
    {
        return AppServices.Navigator.PushAsync(new TerminalViewModel(session.Api,
            ConsoleTarget.ForGuest(guest.Node, guest.Kind, guest.VmId), L.T("Console_SerialTitle", Title(guest)), guest,
            session));
    }

    /// <summary>SPICE — 따로 설치한 프로그램으로 연다.</summary>
    public static Task OpenSpiceAsync(ServerSession session, PveResource guest)
    {
        return SpiceConsoleFlow.LaunchAsync(session.Api, guest.Node, guest.VmId, Title(guest),
            text => AppServices.Dialogs.Toast(text));
    }

    /// <summary>노드 셸 — command 가 있으면(upgrade·ceph_install) 로그인 셸 대신 그 명령.</summary>
    /// <param name="options">명령의 인자(<see cref="ConsoleTarget.CommandOptions" />).</param>
    public static Task OpenNodeShellAsync(ProxmoxApiClient api, string node, string? command = null, string? options = null)
    {
        var title = command switch
        {
            null => L.T("Console_NodeShellTitle", node),
            "upgrade" => $"{node} · {L.T("NodeApt_Upgrade")}",
            "ceph_install" => $"{node} · {L.T("CephTab_Install")}",
            _ => $"{node} · {command}"
        };
        if (options is not null) // 고른 값이 다른 창을 구별한다 — 예: (squid, no-subscription)
            title += $" ({string.Join(", ", options.Split('\0').Where(part => !part.StartsWith("--", StringComparison.Ordinal)))})";
        return AppServices.Navigator.PushAsync(
            new TerminalViewModel(api, ConsoleTarget.ForNode(node, command, options), title));
    }

    private static string Title(PveResource guest)
    {
        return $"{guest.VmId} · {guest.Name}";
    }
}
