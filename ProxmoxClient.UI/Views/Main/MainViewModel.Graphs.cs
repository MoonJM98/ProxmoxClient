using CommunityToolkit.Mvvm.ComponentModel;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>노드·게스트 사용량 그래프 — 기간 고르기와 불러오기. 그래프로 나누는 것은 <see cref="UsageHistory" /> 가 한다.</summary>
public sealed partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGuestGraphLoading))]
    public partial UsageHistory? GuestUsage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNodeGraphLoading))]
    public partial UsageHistory? NodeUsage { get; private set; }

    /// <summary>그래프를 읽지 못한 까닭 — 앞에서 읽은 그래프가 있으면 그것을 두고 말하지 않는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGuestGraphLoading))]
    public partial string? GuestGraphError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNodeGraphLoading))]
    public partial string? NodeGraphError { get; private set; }

    public bool IsGuestGraphLoading => GuestUsage is null && GuestGraphError is null;

    public bool IsNodeGraphLoading => NodeUsage is null && NodeGraphError is null;

    /// <summary>게스트 그래프 기간(hour·day·week·month·year) — WPF GuestTfBox 의 선택.</summary>
    [ObservableProperty] public partial string GuestTimeframe { get; set; } = "hour";

    [ObservableProperty] public partial string NodeTimeframe { get; set; } = "hour";

    private long _guestGraphLoadedAt;
    private long _nodeGraphLoadedAt;
    private string? _guestGraphSignature;
    private string? _nodeGraphSignature;

    // 선택 변경과 틱이 겹칠 때 늦게 도착한 이전 요청이 새 그래프를 덮어쓰지 않도록 요청 버전으로 거른다
    private int _guestGraphVersion;
    private int _nodeGraphVersion;

    public TimeframeOption? GuestTimeframeOption
    {
        get => Timeframes.FirstOrDefault(t => t.Key == GuestTimeframe);
        set
        {
            if (value is { } option && option.Key != GuestTimeframe) GuestTimeframe = option.Key;
        }
    }

    public TimeframeOption? NodeTimeframeOption
    {
        get => Timeframes.FirstOrDefault(t => t.Key == NodeTimeframe);
        set
        {
            if (value is { } option && option.Key != NodeTimeframe) NodeTimeframe = option.Key;
        }
    }

    partial void OnGuestTimeframeChanged(string value)
    {
        OnPropertyChanged(nameof(GuestTimeframeOption));
        _guestGraphSignature = null;
        GuestUsage = null; // 앞의 그래프를 고른 기간의 것으로 읽지 않게
        _ = LoadGuestGraphAsync();
    }

    partial void OnNodeTimeframeChanged(string value)
    {
        OnPropertyChanged(nameof(NodeTimeframeOption));
        _nodeGraphSignature = null;
        NodeUsage = null;
        _ = LoadNodeGraphAsync();
    }

    /// <param name="force">false 면(주기 새로고침) 마지막 조회 후 <see cref="GraphRefreshInterval" /> 가 지나야 조회.</param>
    private async Task LoadGuestGraphAsync(bool force = true)
    {
        if (_disposed || Session.Api is not { } api || SelectedGuest is not { } guest)
        {
            _guestGraphVersion++;
            _guestGraphSignature = null;
            _guestGraphLoadedAt = 0;
            GuestUsage = null;
            return;
        }

        if (!force && !IsGraphDue(_guestGraphLoadedAt)) return;

        if (force) GuestGraphError = null;
        _guestGraphLoadedAt = Environment.TickCount64;
        var version = ++_guestGraphVersion;
        var timeframe = GuestTimeframe;
        try
        {
            // rrddata JSON → 클라이언트 차트(rrddata 는 지원 범위 7~9 모두에 있다)
            var samples = await api.GetGuestRrdDataAsync(guest.Node, guest.Kind, guest.VmId, timeframe)
                .ConfigureAwait(true);
            if (version != _guestGraphVersion) return; // 더 새 요청(선택·기간 변경·연결 해제)이 있음

            // 시그니처가 같으면(새 표본 없음) 그래프를 다시 그리지 않는다
            var signature = GraphSignature($"{guest.Node}:{guest.VmId}", timeframe, samples);
            if (_guestGraphSignature == signature) return;

            _guestGraphSignature = signature;
            GuestUsage = new UsageHistory(timeframe, samples);
            GuestGraphError = null;
        }
        catch (Exception ex) when (IsTransientError(ex))
        {
            if (version != _guestGraphVersion || GuestUsage is not null) return; // 앞에서 읽은 그래프를 유지하고 다음 주기에 재시도

            GuestGraphError = L.T("Guest_LoadFailed", ErrorText.Describe(ex));
            _guestGraphLoadedAt = 0; // 보일 것이 없으니 다음 새로고침에 바로 다시 읽는다
        }
    }

    /// <param name="force">false 면(주기 새로고침) 마지막 조회 후 <see cref="GraphRefreshInterval" /> 가 지나야 조회.</param>
    private async Task LoadNodeGraphAsync(bool force = true)
    {
        if (_disposed || Session.Api is not { } api || SelectedNode is not { IsOnline: true } node)
        {
            _nodeGraphVersion++;
            _nodeGraphSignature = null;
            _nodeGraphLoadedAt = 0;
            NodeUsage = null;
            return;
        }

        if (!force && !IsGraphDue(_nodeGraphLoadedAt)) return;

        if (force) NodeGraphError = null;
        _nodeGraphLoadedAt = Environment.TickCount64;
        var version = ++_nodeGraphVersion;
        var timeframe = NodeTimeframe;
        try
        {
            var samples = await api.GetNodeRrdDataAsync(node.Node, timeframe).ConfigureAwait(true);
            if (version != _nodeGraphVersion) return;

            var signature = GraphSignature(node.Node, timeframe, samples);
            if (_nodeGraphSignature == signature) return;

            _nodeGraphSignature = signature;
            NodeUsage = new UsageHistory(timeframe, samples);
            NodeGraphError = null;
        }
        catch (Exception ex) when (IsTransientError(ex))
        {
            if (version != _nodeGraphVersion || NodeUsage is not null) return;

            NodeGraphError = L.T("Guest_LoadFailed", ErrorText.Describe(ex));
            _nodeGraphLoadedAt = 0;
        }
    }

    private static bool IsGraphDue(long loadedAt)
    {
        return Environment.TickCount64 - loadedAt >= (long)GraphRefreshInterval.TotalMilliseconds;
    }

    /// <summary>표본 수·마지막 시각으로 새 데이터 여부 판단.</summary>
    private static string GraphSignature(string ownerKey, string timeframe, IReadOnlyList<RrdSample> samples)
    {
        return $"{ownerKey}:{timeframe}:{samples.Count}:{(samples.Count > 0 ? samples[^1].TimeUnix : 0)}";
    }
}
