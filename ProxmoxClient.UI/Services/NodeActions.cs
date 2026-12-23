using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Create;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Services;

/// <summary>노드 하나에 할 일 — PC 의 노드 목록·상세·관리 창과 휴대폰 노드 화면이 같은 것을 보인다.</summary>
public static class NodeActions
{
    /// <summary>재부팅·종료를 모은 메뉴의 이름.</summary>
    private const string PowerMenu = "Guest_Power";

    /// <summary>켜진 노드는 셸 · 일괄 작업 · 전원, 꺼진 노드는 깨우기만. 권한이 없는 것은 뺀다.</summary>
    /// <param name="isOnly">클러스터에 노드가 하나뿐인지 — 옮길 곳이 없으니 일괄 이전을 뺀다.</param>
    public static IReadOnlyList<TableAction> For(ServerSession session, PveNode node, bool isOnly)
    {
        var permissions = session.Permissions;
        if (!node.IsOnline) return permissions.CanSysPowerMgmt ? [Wake(session.Api, node.Node)] : [];

        var actions = new List<TableAction>();
        if (permissions.CanSysConsole && session.Api.AuthTicket is not null) // 콘솔 표에 세션 티켓이 든다 — 토큰 로그인은 열 수 없다
            actions.Add(new TableAction
            {
                LabelKey = "NodeTab_Shell", IconKey = "IconTerminal",
                Run = async (_, _) =>
                {
                    await ConsoleLauncher.OpenNodeShellAsync(session.Api, node.Node);
                    return null;
                }
            });
        actions.AddRange(NodePowerActions.Create(session.Api, node.Node, permissions)
            .Where(action => action.Requires is not { IsAvailable: false } && !(isOnly && action.LabelKey == "NodePower_MigrateAll"))
            .Select(action => action.MenuKey is null ? action with { MenuKey = PowerMenu } : action));
        return actions;
    }

    /// <summary>이 노드에 새 VM·CT 만들기.</summary>
    public static IReadOnlyList<TableAction> Create(ServerSession session, PveNode node)
    {
        if (!node.IsOnline || !session.Permissions.CanAllocate) return [];

        return [Wizard("Wz_CreateVm", VmWizard.Create), Wizard("Wz_CreateCt", CtWizard.Create)];

        TableAction Wizard(string labelKey, Func<ServerSession, string?, Control> create) => new()
        {
            LabelKey = labelKey, IconKey = "IconPlus",
            Run = async (_, _) =>
            {
                await AppServices.Navigator.PushViewAsync(L.T(labelKey), create(session, node.Node));
                return null;
            }
        };
    }

    /// <summary>꺼진 노드를 Wake-on-LAN 으로 깨운다 — 켜진 노드가 신호를 보낸다(노드 옵션의 MAC 필요).</summary>
    private static TableAction Wake(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "NodeWake_Button", IconKey = "IconPower", Confirm = _ => $"{node}\n\n{L.T("NodeWake_Hint")}",
            Run = async (_, _) =>
            {
                await api.Nodes.WakeOnLanAsync(node);
                return L.T("NodeWake_Sent", node);
            }
        };
    }

    /// <summary>실행하고 결과는 토스트로, 못 한 까닭은 창으로 알린다 — 표와 달리 상태 줄이 없다.</summary>
    public static async Task RunAsync(TableAction action)
    {
        try
        {
            if (await ActionRunner.RunAsync(action, null, null) is { } result) AppServices.Dialogs.Toast(result);
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T(action.LabelKey), ErrorText.Describe(ex));
        }
    }

    /// <summary>단추 줄의 메뉴 이름에 붙일 아이콘.</summary>
    public static string MenuIcon(string menuKey) => menuKey == PowerMenu ? "IconPower" : "IconMore";

    /// <summary>작업 메뉴 — 같은 MenuKey 는 하위 메뉴로 묶는다.</summary>
    public static MenuFlyout Menu(IEnumerable<TableAction> actions)
    {
        var menu = new MenuFlyout();
        foreach (var group in actions.GroupBy(action => action.MenuKey))
            if (group.Key is null)
                foreach (var item in Items(group)) menu.Items.Add(item);
            else
                menu.Items.Add(new MenuItem { Header = L.T(group.Key), Icon = Icon(MenuIcon(group.Key)), ItemsSource = Items(group) });

        return menu;
    }

    /// <summary>되돌리기 어려운 것은 뒤로 모아 빨간 글자로.</summary>
    private static List<MenuItem> Items(IEnumerable<TableAction> actions)
    {
        return actions.OrderBy(action => action.IsDanger).Select(action =>
        {
            var item = new MenuItem { Header = L.T(action.LabelKey), Icon = Icon(action.IconKey) };
            if (action.IsDanger) item.Classes.Add("danger");
            item.Click += async (_, _) => await RunAsync(action);
            return item;
        }).ToList();
    }

    private static object Icon(string key) => new MenuIconExtension(key).ProvideValue(null!);
}
