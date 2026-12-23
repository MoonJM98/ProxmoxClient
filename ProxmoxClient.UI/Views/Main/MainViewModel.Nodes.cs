using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>노드 탭: 선택 노드의 상태 값·깨우기·노드 관리 화면, 그리고 스토리지 화면 열기.</summary>
public sealed partial class MainViewModel
{
    private static readonly string[] NodeStatusProperties =
    [
        nameof(NodeKernelText), nameof(NodeCoresText), nameof(NodeLoad1Text), nameof(NodeLoad5Text),
        nameof(NodeLoad15Text), nameof(NodeUptimeText), nameof(NodeMemBar), nameof(NodeSwapBar), nameof(NodeRootBar)
    ];

    [ObservableProperty] public partial PveNode? SelectedNode { get; set; }

    [ObservableProperty] public partial PveNodeStatus? NodeStatus { get; private set; }

    [ObservableProperty] public partial PveStorage? SelectedStorage { get; set; }

    public bool HasNoStorages => IsLoaded && Storages.Count == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanWakeNode))]
    public partial bool IsWaking { get; private set; }

    /// <summary>노드 옆에 깨우기 버튼은 노드가 꺼져 있을 때만 — 켜진 노드가 Wake-on-LAN 패킷을 보낸다.</summary>
    public bool ShowWakeButton => SelectedNode is { IsOnline: false };

    /// <summary>깨우기 버튼 — 연타로 요청이 여러 번 가지 않게 보내는 동안 잠근다(WPF 와 같다).</summary>
    public bool CanWakeNode => ShowWakeButton && !IsWaking;

    public string NodeKernelText => NodeStatus?.KernelVersion is { Length: > 0 } kernel ? kernel : "-";

    public string NodeCoresText => NodeStatus is { } status
        ? status.CpuCores.ToString(CultureInfo.CurrentCulture)
        : "-";

    public string NodeLoad1Text => NodeStatus is { } s ? s.LoadAverage1.ToString("F2", CultureInfo.CurrentCulture) : "-";

    public string NodeLoad5Text => NodeStatus is { } s ? s.LoadAverage5.ToString("F2", CultureInfo.CurrentCulture) : "-";

    public string NodeLoad15Text => NodeStatus is { } s ? s.LoadAverage15.ToString("F2", CultureInfo.CurrentCulture) : "-";

    public string NodeUptimeText => NodeStatus is { UptimeSeconds: > 0 } s ? TableFormats.FormatUptime(s.UptimeSeconds) : "-";

    public UsageBar NodeMemBar => NodeStatus is { } s ? UsageBar.Of(s.MemUsedBytes, s.MemTotalBytes) : UsageBar.Empty;

    public UsageBar NodeSwapBar => NodeStatus is { } s ? UsageBar.Of(s.SwapUsedBytes, s.SwapTotalBytes) : UsageBar.Empty;

    public UsageBar NodeRootBar => NodeStatus is { } s ? UsageBar.Of(s.RootFsUsedBytes, s.RootFsTotalBytes) : UsageBar.Empty;

    partial void OnSelectedNodeChanged(PveNode? value)
    {
        AttachNode(value);
        NodeStatus = null;
        _nodeGraphSignature = null;
        NodeGraphSeries = null;
        RaiseWakeState();
        _ = LoadNodeStatusAsync();
        _ = LoadNodeGraphAsync();
    }

    partial void OnNodeStatusChanged(PveNodeStatus? value)
    {
        foreach (var name in NodeStatusProperties) OnPropertyChanged(name);
    }

    private void OnWatchedNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PveNode.IsOnline)) RaiseWakeState();
    }

    private void RaiseWakeState()
    {
        OnPropertyChanged(nameof(ShowWakeButton));
        OnPropertyChanged(nameof(CanWakeNode));
    }

    /// <summary>온라인 노드의 상태를 읽는다 — 다른 노드를 고르는 사이 이전 노드 값으로 덮지 않는다.</summary>
    private async Task LoadNodeStatusAsync()
    {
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

    /// <summary>꺼진 노드를 Wake-on-LAN 으로 깨운다 — 요청은 연결된(켜진) 노드가 받아 패킷을 보낸다.</summary>
    [RelayCommand]
    private async Task WakeNodeAsync()
    {
        if (SelectedNode is not { IsOnline: false } node || IsWaking) return;

        IsWaking = true;
        try
        {
            await Session.Api.Nodes.WakeOnLanAsync(node.Node).ConfigureAwait(true);
            AppServices.Dialogs.Toast(L.T("NodeWake_Sent", node.Node));
        }
        catch (WriteCancelledException)
        {
            // 사용자가 변경 확인을 거절함
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Error_Title"), L.T("NodeWake_Failed", node.Node, ErrorText.Describe(ex)));
        }
        finally
        {
            IsWaking = false;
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
