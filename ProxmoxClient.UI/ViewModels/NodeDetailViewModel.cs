using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>노드 상세 — CPU·메모리·스왑·루트 디스크·부하, 노드의 게스트 목록.</summary>
public sealed partial class NodeDetailViewModel : ViewModelBase, IReloadable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly PeriodicRefresher _refresher;

    public NodeDetailViewModel(ServerSession session, PveNode node, IReadOnlyList<PveResource> guests)
    {
        Session = session;
        Node = node;
        foreach (var guest in guests.OrderBy(g => g.VmId)) Guests.Add(guest);
        _refresher = new PeriodicRefresher(session.Settings.RefreshInterval, RefreshAsync);
    }

    public ServerSession Session { get; }

    public PveNode Node { get; }

    public override string Title => Node.Node;

    public ObservableCollection<PveResource> Guests { get; } = [];

    public IReadOnlyList<MenuEntry> MenuEntries =>
    [
        new(L.T("Phone_UsageGraph"), "IconChart", OpenGraphCommand),
        new(L.T("Node_Manage"), "IconSettings", OpenNodeManagementCommand)
    ];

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
        return AppServices.Navigator.PushViewAsync($"{Node.Node} · {L.T("Phone_UsageGraph")}",
            new UsageGraphView(async (timeframe, cf) =>
                new UsageHistory(timeframe, await Session.Api.GetNodeRrdDataAsync(Node.Node, timeframe, cf))));
    }

    [ObservableProperty] public partial PveNodeStatus? Status { get; private set; }

    [ObservableProperty] public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorMessage is not null;

    partial void OnErrorMessageChanged(string? value)
    {
        OnPropertyChanged(nameof(HasError));
    }

    public string CpuText => Status is { } s
        ? L.T("Node_CpuText", Format.Percent(s.CpuUsagePercent), s.CpuCores, s.CpuSockets)
        : "-";

    public double CpuRatio => Status?.CpuUsagePercent ?? 0;

    public string MemText => Status is { } s ? Format.UsedOf(s.MemUsedBytes, s.MemTotalBytes) : "-";

    public double MemRatio => Status is { } s ? Format.Ratio(s.MemUsedBytes, s.MemTotalBytes) : 0;

    public string SwapText => Status is { } s ? Format.UsedOf(s.SwapUsedBytes, s.SwapTotalBytes) : "-";

    public double SwapRatio => Status is { } s ? Format.Ratio(s.SwapUsedBytes, s.SwapTotalBytes) : 0;

    public string RootFsText => Status is { } s ? Format.UsedOf(s.RootFsUsedBytes, s.RootFsTotalBytes) : "-";

    public double RootFsRatio => Status is { } s ? Format.Ratio(s.RootFsUsedBytes, s.RootFsTotalBytes) : 0;

    public string LoadText => Status is { } s
        ? $"{s.LoadAverage1:0.00} · {s.LoadAverage5:0.00} · {s.LoadAverage15:0.00}"
        : "-";

    public string UptimeText => Status is { } s ? Format.Uptime(s.UptimeSeconds) : "-";

    public string CpuModel => Status?.CpuModel ?? "-";

    public string Kernel => Status?.KernelVersion ?? "-";

    partial void OnStatusChanged(PveNodeStatus? value)
    {
        foreach (var name in new[]
                 {
                     nameof(CpuText), nameof(CpuRatio), nameof(MemText), nameof(MemRatio), nameof(SwapText),
                     nameof(SwapRatio), nameof(RootFsText), nameof(RootFsRatio), nameof(LoadText),
                     nameof(UptimeText), nameof(CpuModel), nameof(Kernel)
                 })
            OnPropertyChanged(name);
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
            var statusTask = Session.Api.GetNodeStatusAsync(Node.Node, _lifetime.Token);
            var resourcesTask = Session.Api.GetClusterResourcesAsync(_lifetime.Token);
            Status = await statusTask;
            ErrorMessage = null;

            var guests = (await resourcesTask).Where(g => g.Node == Node.Node).OrderBy(g => g.VmId).ToList();
            CollectionSync.Sync(Guests, guests, g => g.Id, (current, incoming) => current.CopyFrom(incoming));
        }
        catch (Exception) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = ErrorText.Describe(ex);
        }
    }

    [RelayCommand]
    private Task OpenGuest(PveResource guest)
    {
        return AppServices.Navigator.PushAsync(new GuestDetailViewModel(Session, guest));
    }

    [RelayCommand(AllowConcurrentExecutions = true)] // 한 게스트의 작업이 끝나기 전에도 다른 게스트의 메뉴를 열 수 있게
    private Task ShowGuestMenu(PveResource guest)
    {
        return GuestTasks.ShowMenuAsync(Session, guest);
    }
}
