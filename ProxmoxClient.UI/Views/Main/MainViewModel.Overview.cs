using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>클러스터 요약 — 게스트를 고르지 않았을 때 위쪽에 보이는 합계와 문제 목록.</summary>
public sealed partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NodeSummary), nameof(GuestSummary), nameof(TotalCpuBar), nameof(TotalMemBar),
        nameof(TotalStorageBar), nameof(HasNoProblems))]
    public partial ClusterTotals? Totals { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems), nameof(HasNoProblems))]
    public partial IReadOnlyList<ClusterProblem> Problems { get; private set; } = [];

    public bool HasProblems => Problems.Count > 0;

    /// <summary>읽고 나서 문제가 없을 때만 — 읽기 전에 "문제 없음" 이라고 하지 않는다.</summary>
    public bool HasNoProblems => Totals is not null && !HasProblems;

    public string NodeSummary => Totals is { } t ? L.T("Main2_NodesOnline", t.NodesOnline, t.Nodes) : "-";

    public string GuestSummary => Totals is { } t
        ? L.T("Main2_GuestSummary", t.Running, t.Stopped) + (t.Halted > 0 ? L.T("Main2_AndHalted", t.Halted) : "")
          + (t.Templates > 0 ? L.T("Main2_AndTemplates", t.Templates) : "")
        : "-";

    public UsageBar TotalCpuBar => Totals is { } t
        ? new UsageBar(t.CpuPercent, L.T("Main2_CpuOf", t.CpuPercent, t.Cores))
        : UsageBar.Empty;

    public UsageBar TotalMemBar => Totals is { } t ? UsageBar.Of(t.MemUsed, t.MemTotal) : UsageBar.Empty;

    public UsageBar TotalStorageBar => Totals is { } t ? UsageBar.Of(t.StorageUsed, t.StorageTotal) : UsageBar.Empty;

    private void UpdateOverview()
    {
        Totals = ClusterTotals.From(Guests, Nodes, Storages, Session.RecentTasks.FailedCount, Session.UncountedStorages);
        if (!Problems.SequenceEqual(Totals.Problems)) Problems = Totals.Problems; // 같으면 줄을 다시 만들지 않는다
    }

    /// <summary>문제 줄 클릭 — 그 게스트·노드·스토리지, 또는 실패한 작업 목록을 연다.</summary>
    [RelayCommand]
    private void OpenProblem(ClusterProblem problem)
    {
        switch (problem.Target)
        {
            case PveResource guest:
                SelectedGuest = Guests.FirstOrDefault(g => g.Id == guest.Id);
                break;
            case PveNode node:
                SelectedNode = node;
                NavIndex = 1;
                break;
            case PveStorage storage:
                SelectedStorage = storage;
                NavIndex = 2;
                break;
            default:
                ShowFailedTasks();
                break;
        }
    }
}
