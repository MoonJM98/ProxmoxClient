using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Datacenter;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>노드 상세 — 사용량과 정보, 노드의 게스트 목록.</summary>
public sealed partial class NodeDetailViewModel : ViewModelBase
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly PeriodicRefresher _refresher;
    private bool _isOnly;
    private DateTime _loadedAt; // 보이는 값을 읽은 때 — 처음에는 목록에서 넘어온 값이다

    public NodeDetailViewModel(ServerSession session, PveNode node, IReadOnlyList<PveResource> guests)
    {
        Session = session;
        Node = node;
        _loadedAt = session.OverviewAtUtc;
        foreach (var guest in guests.OrderBy(g => g.VmId)) Guests.Add(guest);
        _refresher = new PeriodicRefresher(session.Settings.RefreshInterval, RefreshAsync);
    }

    public ServerSession Session { get; }

    public PveNode Node { get; }

    public override string Title => Node.Node;

    public ObservableCollection<PveResource> Guests { get; } = [];

    /// <summary>할 일 · 그래프 · 관리 — 묶은 것(일괄 작업·전원)은 시트에서 고른다. 꺼진 노드는 그래프를 읽을 수 없다.</summary>
    public IReadOnlyList<MenuEntry> MenuEntries
    {
        get
        {
            var actions = NodeActions.For(Session, Node, _isOnly).GroupBy(action => action.MenuKey)
                .SelectMany(group => group.Key is null ? group.Select(Entry) : [Group(group.Key, [.. group])]);
            IEnumerable<MenuEntry> graph = Node.IsOnline ? [new(L.T("Phone_UsageGraph"), "IconChart", OpenGraphCommand)] : [];
            return
            [
                .. graph, new(L.T("Node_Manage"), "IconSettings", OpenNodeManagementCommand), .. actions,
                .. NodeActions.Create(Session, Node).Select(Entry)
            ];
        }
    }

    private static MenuEntry Entry(TableAction action)
    {
        return new MenuEntry(L.T(action.LabelKey), action.IconKey, new AsyncRelayCommand(() => NodeActions.RunAsync(action)));
    }

    private MenuEntry Group(string menuKey, IReadOnlyList<TableAction> actions)
    {
        return new MenuEntry(L.T(menuKey), NodeActions.MenuIcon(menuKey), new AsyncRelayCommand(() =>
            PhoneSheet.ChooseAsync($"{L.T(menuKey)} · {Node.Node}", actions.OrderBy(action => action.IsDanger)
                .Select(action => PhoneSheet.Action(L.T(action.LabelKey), action.IconKey, () => NodeActions.RunAsync(action), danger: action.IsDanger))
                .ToList())));
    }

    [RelayCommand]
    private Task OpenNodeManagement()
    {
        return FeatureRegistry.Node is { } create
            ? AppServices.Navigator.PushViewAsync(Node.Node, create(Session, Node))
            : Task.CompletedTask;
    }

    [RelayCommand]
    private Task OpenGraph()
    {
        return AppServices.Navigator.PushViewAsync($"{L.T("Phone_UsageGraph")} · {Node.Node}",
            new UsageGraphView(async (timeframe, cf) =>
                new UsageHistory(timeframe, await Session.Api.GetNodeRrdDataAsync(Node.Node, timeframe, cf))));
    }

    [ObservableProperty] public partial PveNodeStatus? Status { get; private set; }

    /// <summary>처음 읽는 중.</summary>
    [ObservableProperty] public partial bool IsLoading { get; private set; } = true;

    [ObservableProperty] public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
    }

    public override void OnAppearing()
    {
        if (Session.Settings.AutoRefreshOnStart) _refresher.Start();
        _ = _refresher.RefreshNowAsync();
    }

    public override void OnDisappearing(bool removed)
    {
        _refresher.Stop();
        if (!removed) return;

        _refresher.Dispose();
        _lifetime.Cancel();
    }

    [RelayCommand]
    private Task Reload()
    {
        return _refresher.RefreshNowAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var resourcesTask = Session.Api.GetClusterResourcesAsync(_lifetime.Token);
            await RefreshNodeAsync();
            Status = Node.IsOnline ? await Session.Api.GetNodeStatusAsync(Node.Node, _lifetime.Token) : null; // 꺼진 노드에는 물을 수 없다
            _loadedAt = DateTime.UtcNow;
            ErrorMessage = null;

            var guests = (await resourcesTask).Where(g => g.Node == Node.Node).OrderBy(g => g.VmId).Select(Listed).ToList();
            CollectionSync.Arrange(Guests, guests);
        }
        catch (Exception) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = $"{ErrorText.Describe(ex)}\n{L.T("Phone_LoadedAt", Format.LocalTime(_loadedAt))}";
        }

        IsLoading = false;
    }

    /// <summary>첫 화면 목록의 그 게스트에 새 값을 넣는다 — 새로 온 게스트도 도는 작업과 즐겨찾기가 이어지게.</summary>
    private static PveResource Listed(PveResource fresh)
    {
        var guest = ResourceOpener.Listed(fresh);
        guest.CopyFrom(fresh);
        return guest;
    }

    /// <summary>켜지거나 꺼졌으면 할 수 있는 일도 달라진다.</summary>
    private async Task RefreshNodeAsync()
    {
        var nodes = await Session.Api.GetNodesAsync(_lifetime.Token);
        if (nodes.FirstOrDefault(n => n.Node == Node.Node) is not { } fresh) return;

        var before = (Node.IsOnline, _isOnly);
        Node.CopyFrom(fresh);
        _isOnly = nodes.Count == 1;
        if (before != (Node.IsOnline, _isOnly)) OnPropertyChanged(nameof(MenuEntries));
    }

    [RelayCommand]
    private void OpenGuest(PveResource guest)
    {
        ResourceOpener.Open(Session, guest);
    }

    [RelayCommand(AllowConcurrentExecutions = true)] // 한 게스트의 작업이 끝나기 전에도 다른 게스트의 메뉴를 열 수 있게
    private Task ShowGuestMenu(PveResource guest)
    {
        return GuestTasks.ShowMenuAsync(Session, guest);
    }
}
