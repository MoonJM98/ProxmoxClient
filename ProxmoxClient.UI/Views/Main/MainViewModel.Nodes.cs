using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>노드 탭: 선택 노드의 상태 값과 할 일·노드 관리 화면, 그리고 스토리지 화면 열기.</summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] public partial PveNode? SelectedNode { get; set; }

    [ObservableProperty] public partial PveNodeStatus? NodeStatus { get; private set; }

    [ObservableProperty] public partial PveStorage? SelectedStorage { get; set; }

    public bool HasNoStorages => IsLoaded && Storages.Count == 0;

    /// <summary>고른 노드에 할 일 — 셸·일괄 작업·전원, 꺼진 노드면 깨우기.</summary>
    public IReadOnlyList<TableAction> SelectedNodeActions =>
        SelectedNode is { } node ? NodeActions.For(Session, node, Nodes.Count == 1) : [];

    /// <summary>노드 목록의 오른쪽 클릭 메뉴 — 관리 창과 만들기까지.</summary>
    public IEnumerable<TableAction> NodeMenuActions
    {
        get
        {
            if (SelectedNode is not { } node) return [];

            var manage = new TableAction
            {
                LabelKey = "MainWindow_NodeManage", IconKey = "IconSettings",
                Run = async (_, _) =>
                {
                    await OpenSelectedNodeAsync();
                    return null;
                }
            };
            return [manage, .. NodeActions.Create(Session, node), .. SelectedNodeActions];
        }
    }

    /// <summary>고른 노드의 게스트.</summary>
    public ObservableCollection<PveResource> NodeGuests { get; } = [];

    public string NodeGuestCount => L.T("Nh_GuestCount", NodeGuests.Count, NodeGuests.Count(guest => guest.IsRunning))
        + ClusterTotals.AndUnknown(NodeGuests);

    private void ArrangeNodeGuests()
    {
        CollectionSync.Arrange(NodeGuests, Guests.Where(guest => guest.Node == SelectedNode?.Node).ToList());
        OnPropertyChanged(nameof(NodeGuestCount));
    }

    /// <summary>게스트 탭에서 그 게스트를 고른다.</summary>
    [RelayCommand]
    private void ShowGuest(PveResource guest)
    {
        if (!VisibleGuests.Contains(guest)) ClearGuestSearch(); // 찾는 말에 걸려 숨어 있다
        SelectedGuest = guest;
        NavIndex = 0;
    }

    /// <summary>게스트 탭에서 이 노드로 찾는다 — 정렬하거나 여러 대를 고르게.</summary>
    [RelayCommand]
    private void ShowNodeGuests()
    {
        GuestFilter = GuestFilter.All;
        GuestQuery = SelectedNode is { } node ? $"node:{node.Node}" : string.Empty;
        NavIndex = 0;
    }

    partial void OnSelectedNodeChanged(PveNode? value)
    {
        AttachNode(value);
        NodeStatus = null;
        _nodeGraphSignature = null;
        NodeUsage = null;
        OnPropertyChanged(nameof(SelectedNodeActions));
        _ = LoadNodeStatusAsync();
        _ = LoadNodeGraphAsync();
    }

    private void OnWatchedNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PveNode.IsOnline)) OnPropertyChanged(nameof(SelectedNodeActions));
    }

    /// <summary>온라인 노드의 상태를 읽는다 — 다른 노드를 고르는 사이 이전 노드 값으로 덮지 않는다.</summary>
    private async Task LoadNodeStatusAsync()
    {
        ArrangeNodeGuests(); // 노드를 고르거나 목록을 새로 읽을 때마다 불린다
        if (_disposed || SelectedNode is not { IsOnline: true } node) return;

        try
        {
            var status = await Session.Api.GetNodeStatusAsync(node.Node).ConfigureAwait(true);
            if (ReferenceEquals(SelectedNode, node)) NodeStatus = status;
        }
        catch (Exception ex) when (IsTransientError(ex))
        {
            // 일시 오류 — 다음 주기에 다시 읽는다
        }
    }

    /// <summary>"노드 관리" · 노드 목록 더블클릭 — 노드 관리 화면을 연다(등록 전이면 버튼이 잠긴다).</summary>
    [RelayCommand]
    private Task OpenSelectedNodeAsync()
    {
        return SelectedNode is { } node && FeatureRegistry.Node is { } create
            ? AppServices.Navigator.PushViewAsync(node.Node, create(Session, node))
            : Task.CompletedTask;
    }

    /// <summary>저장소 줄 더블클릭·[콘텐츠 열기] — 그 저장소의 콘텐츠 화면(백업·ISO·템플릿·디스크).</summary>
    [RelayCommand]
    private Task OpenStorageAsync(PveStorage storage)
    {
        return FeatureRegistry.Storage is { } create
            ? AppServices.Navigator.PushViewAsync($"{storage.Storage} ({storage.Node})", create(Session, storage))
            : Task.CompletedTask;
    }
}
