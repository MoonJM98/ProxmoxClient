using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Node;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드에 할 일 — PC 의 노드 상세·오른쪽 클릭 메뉴·관리 창, 휴대폰 노드 화면의 셸·일괄 작업·전원·깨우기.</summary>
public static partial class NodeChecks
{
    private static async Task ActionsAsync(CheckContext c)
    {
        await ShowNodeAsync(c, "pve1");
        c.WaitFor(() => StatusLines(c).Length > 5);
        c.Pump(300);
        c.Shot("actions");
        string[] create = c.Desktop ? [] : ["Wz_CreateVm", "Wz_CreateCt"]; // PC 는 게스트 탭에서 만든다
        c.Check("켜진 노드", "셸 · 일괄 작업 · 전원 · 노드 관리(휴대폰은 만들기도)", NodeButtons(c),
            NodeButtons(c) == Names(["NodeTab_Shell", "NodePower_BulkMenu", "Guest_Power", .. create, "Node_Manage"]));

        // 재부팅 — 노드 이름을 똑같이 적어야 보낸다
        ChooseIn(c, "Guest_Power", "NodePower_Reboot", "actions-power");
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
        c.Shot("actions-reboot");
        c.Check("재부팅 창의 단추", "하는 일이 적힘", $"{SubmitButton().Content}", SubmitButton().Content as string == L.T("NodePower_Reboot"));
        Type(c, Field(c, "Action_TypeToConfirm"), "pve2");
        ClearRequests(c);
        Submit(c);
        c.Check("다른 이름을 적으면", "알리고 보내지 않음", $"{SheetError(c)} · 요청 {Requests(c).Count}",
            SheetError(c) == L.T("Action_TypeToConfirmMismatch", "pve1") && Requests(c).Count == 0);
        Type(c, Field(c, "Action_TypeToConfirm"), "pve1");
        var sent = Send(c, typed: true);
        c.Shot("actions-sent");
        c.Check("재부팅", "그 노드에만", Text(sent), Text(sent) == "POST /nodes/pve1/status command=reboot");

        // 일괄 작업 — 고른 게스트만
        ChooseIn(c, "NodePower_BulkMenu", "NodePower_StopAll", "actions-bulk");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        c.Pump(300);
        c.Shot("actions-stop-all");
        sent = Send(c);
        c.Check("모두 종료", "이 노드의 켜진 게스트", Text(sent), Text(sent).StartsWith("POST /nodes/pve1/stopall vms=100,101 "));

        var alone = NodeActions.For(c.Session, c.Cluster.Nodes.First(n => n.Node == "pve1"), isOnly: true).Select(action => action.LabelKey).ToList();
        c.Check("노드가 하나인 클러스터", "옮길 곳이 없으니 일괄 이전은 없음", string.Join(",", alone),
            alone.Contains("NodePower_StopAll") && !alone.Contains("NodePower_MigrateAll"));

        await LeaveNodeAsync(c);
        if (c.Main is { } main) await PcActionsAsync(c, main);

        // 꺼진 노드
        c.Fake("trouble=1");
        if (c.Main is not null) await c.Wait(c.Main.RefreshDataAsync());
        else await c.Wait(c.Cluster.RefreshAsync(false));
        await ShowNodeAsync(c, "pve3");
        c.WaitFor(() => HasText(c, "Nh_NodeOffline"));
        c.Shot("actions-offline");
        c.Check("꺼진 노드", "깨우기와 노드 관리만 · 오류 없음", $"{NodeButtons(c)} · 오류 '{(c.Nav.CurrentPage?.DataContext as NodeDetailViewModel)?.ErrorMessage}'",
            NodeButtons(c) == Names("NodeWake_Button", "Node_Manage") && StatusLines(c).Length == 0
            && c.Nav.CurrentPage?.DataContext is not NodeDetailViewModel { HasError: true });

        ClearRequests(c);
        Click(c, "NodeWake_Button");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("actions-wake");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("깨우기", "한 번 묻고 보냄", string.Join(" / ", Requests(c).Select(Text)),
            Requests(c).Select(Text).SequenceEqual(["POST /nodes/pve3/wakeonlan"]) && AppServices.Dialogs.Current is null);
        await LeaveNodeAsync(c);
        c.Fake("trouble=0");
        if (c.Main is not null) await c.Wait(c.Main.RefreshDataAsync());
        else await c.Wait(c.Cluster.RefreshAsync(false));
    }

    private static async Task PcActionsAsync(CheckContext c, MainViewModel main)
    {
        // 그 노드의 게스트
        c.Check("노드의 게스트", "이 노드의 것만, 수와 함께", $"{main.NodeGuestCount} · {string.Join(",", main.NodeGuests.Select(g => g.VmId))}",
            HasText(c, "Nh_GuestCount", 3, 2) && main.NodeGuests.Select(g => g.VmId).SequenceEqual([100, 101, 9000]));
        main.GuestFilter = GuestFilter.Stopped;
        ClickAt(c, Visible<TextBlock>(c).First(t => t.Text == "db-01"));
        c.Shot("actions-guest");
        c.Check("게스트를 누르면", "게스트 탭의 그 게스트", $"탭 {main.NavIndex} · {main.SelectedGuest?.VmId} · {main.GuestFilter}",
            main is { NavIndex: 0, SelectedGuest.VmId: 101, GuestFilter: GuestFilter.All });
        main.SelectedGuest = null;
        main.NavIndex = 1;
        c.Pump(300);
        Click(c, "Nh_ShowInGuests");
        c.Shot("actions-guests");
        c.Fake("vmid=101&node=pve10", "main2"); // 이름이 겹치는 노드
        await c.Wait(main.RefreshDataAsync());
        c.Check("게스트 탭에서 보기", "그 노드의 것만 — pve10 은 빼고", $"탭 {main.NavIndex} · '{main.GuestQuery}' · {string.Join(",", main.VisibleGuests.Select(g => g.VmId))}",
            main is { NavIndex: 0, GuestQuery: "node:pve1" } && main.VisibleGuests.Select(g => g.VmId).SequenceEqual([100, 9000]));
        c.Fake("vmid=101&node=pve1", "main2");
        await c.Wait(main.RefreshDataAsync());
        main.ClearGuestSearchCommand.Execute(null);

        await OpenNodeAsync(c, "pve1", "Node_Guests");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "web-01"));
        c.Pump(300);
        c.Shot("actions-guests-tab");
        var names = Visible<DataGridRow>(c).Select(row => ((TableRow)row.DataContext!)["description"]).ToList();
        c.Check("관리 창의 게스트 탭", "이 노드의 게스트만", string.Join(",", names), names.Contains("db-01") && !names.Contains("dns"));
        OpenRow(c, "web-01");
        c.WaitFor(() => c.Nav.CurrentPage?.Header?.ToString()?.Contains("web-01") == true);
        c.Check("게스트를 두 번 누르면", "그 게스트의 화면", $"{c.Nav.CurrentPage?.Header}", c.Nav.CurrentPage?.Header?.ToString()?.Contains("web-01") == true);
        await BackAsync(c);
        await BackAsync(c);
        main.NavIndex = 1;
        c.Pump(300);

        // 오른쪽 클릭 — 고르지 않은 노드를 눌러도 그 노드의 메뉴
        RightClickNode(c, "pve2");
        c.Shot("actions-menu");
        var items = MenuItems(c).Select(item => item.Header as string).ToList();
        c.Check("오른쪽 클릭", "그 노드를 고르고 관리 · 만들기 · 셸 · 일괄 작업 · 전원", $"{main.SelectedNode?.Node} · {string.Join(" · ", items)}",
            main.SelectedNode?.Node == "pve2" && string.Join(" · ", items) ==
            Names("MainWindow_NodeManage", "Wz_CreateVm", "Wz_CreateCt", "NodeTab_Shell", "NodePower_BulkMenu", "Guest_Power"));

        ClickAt(c, MenuItems(c).First(item => item.Header as string == L.T("Wz_CreateCt")));
        c.WaitFor(() => Visible<ComboBox>(c).Any());
        c.Pump(500);
        c.Shot("actions-create");
        var chosen = $"{Combo(c, "Wz_Node").SelectionBoxItem}";
        c.Check("새 CT", "그 노드가 골라져 있음", chosen, chosen.Contains("pve2"));
        await BackAsync(c);

        // 관리 창 — 어느 탭에서든 머리글에
        await OpenNodeAsync(c, "pve2", "NodeTab_Dns");
        c.WaitFor(() => Visible<NodeHeader>(c).Any());
        c.Pump(500);
        c.Shot("actions-window");
        c.Check("관리 창의 머리글", "상태와 셸 · 일괄 작업 · 전원", $"{HasText(c, "Status_Online")} · {NodeButtons(c)}",
            HasText(c, "Status_Online") && NodeButtons(c) == Names("NodeTab_Shell", "NodePower_BulkMenu", "Guest_Power"));
        await BackAsync(c);
    }

    /// <summary>노드 화면에 보이는 할 일 — PC 는 단추, 휴대폰은 메뉴 줄.</summary>
    private static string NodeButtons(CheckContext c)
    {
        if (c.Nav.CurrentPage?.DataContext is NodeDetailViewModel phone)
            return string.Join(" · ", phone.MenuEntries.Where(entry => entry.Label != L.T("Phone_UsageGraph")).Select(entry => entry.Label)
                .OrderBy(label => label == L.T("Node_Manage")));

        var buttons = Visible<NodeActionBar>(c).SelectMany(bar => bar.GetVisualDescendants().OfType<Button>()).Select(LabelOf);
        var manage = Visible<Button>(c).Select(LabelOf).Where(label => label == L.T("MainWindow_NodeManage")).Select(_ => L.T("Node_Manage"));
        return string.Join(" · ", buttons.Concat(manage));
    }

    private static string Names(params string[] keys) => string.Join(" · ", keys.Select(key => L.T(key)));

    private static void RightClickNode(CheckContext c, string node)
    {
        var row = Visible<ListBox>(c).First(list => list.Name == "NodeList").GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == node);
        var at = row.TranslatePoint(new Point(5, 5), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, MouseButton.Right);
        c.Window.MouseUp(at, MouseButton.Right);
        c.Pump(500);
    }

    private static IEnumerable<MenuItem> MenuItems(CheckContext c) =>
        c.Window.GetVisualDescendants().OfType<MenuItem>().Where(item => item.IsEffectivelyVisible);
}
