using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Node;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     바로 찾기 — 게스트·노드·저장소·풀과 메뉴를 찾아 연다. PC·태블릿은 어느 화면에서나 Ctrl+K(<see cref="AppKeys" />)나 [바로 찾기]로,
///     휴대폰은 첫 화면의 돋보기로 연다.
/// </summary>
public sealed class QuickFind : UserControl, ITopSheet
{
    private const int MaxRows = 20;

    private readonly IServerHome _home;
    private readonly FindList _list;
    private Func<Task>? _chosen;

    internal QuickFind(IServerHome home)
    {
        _home = home;
        _list = new FindList
        {
            Hint = L.T("Shell_FindPlaceholder"), Limit = MaxRows, MaxHeight = 520, ShowsActions = !PlatformInfo.IsTouch
        };
        _list.Chosen += item => Close(() => OpenAsync(item));
        _list.ActionChosen += action => Close(action.Run);
        var panel = new DockPanel { Margin = new Thickness(12) };
        if (!PlatformInfo.IsTouch)
        {
            var keys = new TextBlock
            {
                Text = L.T("Shell_FindKeys", AppKeys.Command == KeyModifiers.Meta ? "⌘" : "Ctrl+"),
                Classes = { "subtle" }, [!TextBlock.FontSizeProperty] = TextScale.Font(12), Margin = new Thickness(8, 8, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis
            };
            DockPanel.SetDock(keys, Dock.Bottom);
            panel.Children.Add(keys);
        }

        panel.Children.Add(_list);
        Content = panel;
        AttachedToVisualTree += async (_, _) => await LoadAsync();
    }

    /// <summary>창을 띄우고 고른 것을 연다. 로그인 전이거나 다른 창이 떠 있으면 아무 일도 하지 않는다.</summary>
    public static async Task ShowAsync()
    {
        var dialogs = AppServices.Dialogs;
        if (AppServices.Navigator.Home is not { } home || dialogs.IsDialogOpen || dialogs.IsSheetOpen || dialogs.IsBusyVisible) return;

        var sheet = new QuickFind(home);
        await dialogs.ShowSheetAsync(sheet);
        if (sheet._chosen is not { } open) return;

        try
        {
            await open();
        }
        catch (WriteCancelledException)
        {
        }
        catch (Exception ex)
        {
            await dialogs.AlertAsync(L.T("Error_Title"), ErrorText.Describe(ex));
        }
    }

    /// <summary>제목 줄에 두는 단추.</summary>
    public static Button CreateButton(Control host)
    {
        var button = ActionBar.IconButton(L.T("Shell_Find"), "IconSearch", host);
        button.Margin = new Thickness(0, 0, 12, 0);
        ToolTip.SetTip(button, L.T("Shell_FindHint", AppKeys.QuickFind));
        button.Click += async (_, _) => await ShowAsync();
        return button;
    }

    public void Dismiss()
    {
        AppServices.Dialogs.CloseSheet(this);
    }

    private void Close(Func<Task> chosen)
    {
        _chosen = chosen;
        Dismiss();
    }

    /// <summary>가진 목록에서 바로 찾게 하고, 그사이 새로 읽는다.</summary>
    private async Task LoadAsync()
    {
        var session = _home.Session;
        if (session.Overview is { } known) _list.Show(Items(known));
        _list.Start();
        try
        {
            _list.Show(Items(await session.ReadOverviewAsync()));
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[바로 찾기] 현황 조회 실패: {ex.Message}"); // 가진 목록에서 찾는다
        }
    }

    /// <summary>같은 순위면 이 순서로 보인다.</summary>
    private IEnumerable<FindItem> Items(ClusterOverview overview)
    {
        return
        [
            ..FindItems.Guests(overview).Select(item => item with { Actions = ActionsOf((PveResource)item.Target) }),
            ..FindItems.Nodes(overview),
            // 함께 쓰는 저장소는 한 줄로 — 쓸 수 있는 노드의 것을 연다
            ..FindItems.Storages(overview).OrderBy(item => ((PveStorage)item.Target).Status != "available")
                .DistinctBy(item => item.Target is PveStorage { IsShared: true } shared ? shared.Storage : item.Key),
            ..overview.Pools.Order(StringComparer.OrdinalIgnoreCase).Select(Pool),
            ..Features(),
            ..DatacenterMenus(),
            ..overview.Nodes.Where(n => n.IsOnline).OrderBy(n => n.Node, StringComparer.OrdinalIgnoreCase).SelectMany(n => NodeMenus(n.Node))
        ];
    }

    private List<FindAction> ActionsOf(PveResource guest)
    {
        var session = _home.Session;
        var actions = new List<FindAction>();
        if (session.Permissions.CanConsole && !guest.IsTemplate)
            actions.Add(new FindAction(L.T("GuestTab_Console"), "IconMonitor", () => ConsoleLauncher.OpenGuestAsync(session, guest), true));
        var running = GuestPower.ActionOf(session.Tasks.RunningFor(guest.VmId)?.Type);
        foreach (var action in new[] { GuestPowerAction.Start, GuestPowerAction.Resume, GuestPowerAction.Shutdown })
            if (GuestPower.CanRun(session, guest, action, running))
                actions.Add(new FindAction(GuestPower.Label(guest, action), GuestPower.IconKey(action),
                    () => GuestPower.RunAsync(session, guest, action)));
        return actions;
    }

    private FindItem Pool(string pool)
    {
        var kind = L.T("Table_Pool");
        return Menu("pool/" + pool, pool, kind, "IconFolder", [kind], () =>
        {
            ResourceOpener.OpenPool(_home.Session, pool);
            return Task.CompletedTask;
        });
    }

    /// <summary>만들기 마법사와 앱 설정.</summary>
    private IEnumerable<FindItem> Features()
    {
        return FeatureRegistry.ClusterFeatures.Where(_home.CanRun).OrderBy(f => f.Order).Select(feature =>
            Menu("feature/" + feature.Id, L.T(feature.LabelKey), L.T("Shell_Menu"), feature.IconKey, [feature.Id], () => _home.RunAsync(feature)));
    }

    private IEnumerable<FindItem> DatacenterMenus()
    {
        var session = _home.Session;
        var title = L.T("DcWindow_Title");
        return Menus(DatacenterNavigator.Tabs(session, _ => { }), title, DatacenterNavigator.Kind, id => DatacenterNavigator.Create(session, id));
    }

    private IEnumerable<FindItem> NodeMenus(string node)
    {
        var session = _home.Session;
        return Menus(NodeNavigator.Tabs(session, node, session.Permissions), L.T("NodeWindow_Title", node), FindItems.NodeKey(node),
            id => NodeNavigator.Create(session, node, id));
    }

    /// <param name="window">그 창을 가리는 값(<see cref="NavWindow.TryGo" /> 의 key) — 이미 열려 있으면 탭만 바꾼다.</param>
    private static IEnumerable<FindItem> Menus(IEnumerable<NavTab> tabs, string title, string window, Func<string, NavWindow> create)
    {
        return tabs.Where(tab => tab.Requires is not { IsAvailable: false }).Select(tab =>
        {
            var group = tab.GroupKey is { } key ? L.T(key) : null;
            return Menu($"{window}/{tab.Id}", L.T(tab.LabelKey), group is null ? title : $"{title} · {group}", tab.IconKey,
                [title, group, tab.Id], () =>
                {
                    if (tab.Run is { } run) return run();
                    if (Current?.TryGo(window, tab.Id) == true) return Task.CompletedTask;

                    if (PlatformInfo.IsDesktop) create(tab.Id).Show();
                    else create(tab.Id).OpenTab(tab.Id); // 휴대폰은 메뉴 화면을 거치지 않고 그 화면만 연다
                    return Task.CompletedTask;
                });
        });
    }

    private static FindItem Menu(string key, string title, string detail, string iconKey, IReadOnlyList<string?> words, Func<Task> open)
    {
        return new FindItem(key, open, title, detail, iconKey, query => FindRank.Of(query, title, null, words));
    }

    private static NavWindow? Current => (AppServices.Navigator.CurrentPage as ContentPage)?.Content as NavWindow;

    private Task OpenAsync(FindItem item)
    {
        if (item.Target is Func<Task> open) return open();

        // 관리 창에서 같은 종류를 고르면 그 창을 바꿔 끼운다 — 옮겨 다녀도 화면이 쌓이지 않는다
        if (Current?.TryGo(item.Key, null) != true) ResourceOpener.Open(_home.Session, _home.Session.Overview!, item.Target);
        return Task.CompletedTask;
    }
}
