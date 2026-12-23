using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>데이터센터 요약 — 합계·노드·HA·Ceph 와 지금 볼 문제. 보이는 동안 10초마다 새로 읽는다.</summary>
public sealed partial class ClusterSummaryViewModel : ObservableObject
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);

    private readonly ServerSession _session;
    private readonly Action<string> _openTab;
    private readonly PeriodicRefresher _refresher;
    private ClusterOverview? _overview;
    private bool _noCeph;

    /// <param name="openTab">문제를 누르면 볼 데이터센터 탭(id)을 연다.</param>
    public ClusterSummaryViewModel(ServerSession session, Action<string> openTab)
    {
        _session = session;
        _openTab = openTab;
        _refresher = new PeriodicRefresher(RefreshInterval, LoadAsync);
    }

    /// <summary>클러스터 이름(묶이지 않은 서버면 그 서버 이름).</summary>
    [ObservableProperty] public partial string Name { get; private set; } = string.Empty;

    [ObservableProperty] public partial SummaryState? Quorum { get; private set; }

    /// <summary>합계 — 노드·게스트·CPU·메모리·스토리지.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded), nameof(IsLoading))]
    public partial IReadOnlyList<SummaryTile> Tiles { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems))]
    public partial IReadOnlyList<ClusterProblem> Problems { get; private set; } = [];

    public ObservableCollection<PveNode> Nodes { get; } = [];

    /// <summary>쓰는 클러스터에서만 값이 있다.</summary>
    [ObservableProperty] public partial SummaryState? Ha { get; private set; }

    /// <inheritdoc cref="Ha" />
    [ObservableProperty] public partial SummaryState? Ceph { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsLoading))]
    public partial string? ErrorMessage { get; private set; }

    public bool HasProblems => Problems.Count > 0;

    public bool HasError => ErrorMessage is not null;

    public bool IsLoaded => Tiles.Count > 0;

    public bool IsLoading => !IsLoaded && !HasError;

    public void Start()
    {
        _refresher.Start();
        _ = _refresher.RefreshNowAsync();
    }

    public void Stop()
    {
        _refresher.Stop();
    }

    public Task RefreshAsync()
    {
        return _refresher.RefreshNowAsync();
    }

    [RelayCommand]
    private void OpenNode(PveNode node)
    {
        ResourceOpener.Open(_session, _overview!, node);
    }

    [RelayCommand]
    private void OpenProblem(ClusterProblem problem)
    {
        if (problem.Target is PveResource or PveNode or PveStorage) ResourceOpener.Open(_session, _overview!, problem.Target);
        else _openTab(problem.Target as string ?? "tasks");
    }

    [RelayCommand]
    private void OpenTab(string id)
    {
        _openTab(id);
    }

    private async Task LoadAsync()
    {
        var api = _session.Api;
        var overview = api.GetClusterOverviewAsync();
        var status = OrNull(api.Cluster.StatusAsync());
        var tasks = OrNull(api.GetClusterTasksAsync());
        var ha = OrNull(api.Ha.StatusAsync());
        var notBackedUp = OrNull(api.Jobs.NotBackedUpAsync());
        var ceph = _noCeph ? Task.FromResult<CephStatus?>(null) : CephAsync(api);
        try
        {
            _overview = await overview;
        }
        catch (Exception ex)
        {
            ErrorMessage = ErrorText.Describe(ex);
            return;
        }

        var problems = new List<ClusterProblem>();
        DescribeCluster(await status ?? [], problems);
        DescribeHa(await ha ?? [], problems);
        DescribeCeph(await ceph, problems);
        if (await notBackedUp is { Count: > 0 } missed)
            problems.Add(new ClusterProblem(StatusLevel.Warning, L.T("Tables_ProblemNotBackedUp", missed.Count), "backup"));

        CollectionSync.Sync(Nodes, _overview.Nodes.OrderBy(n => n.Node, StringComparer.OrdinalIgnoreCase).ToList(),
            n => n.Node, (current, incoming) => current.CopyFrom(incoming));
        var totals = ClusterTotals.From(_overview.Guests, _overview.Nodes, _overview.Storages, await tasks ?? []);
        var tiles = Describe(totals);
        var sorted = problems.Concat(totals.Problems).OrderByDescending(p => p.Level).ToList();
        // 바뀔 때만 다시 그린다 — 누르고 있던 줄이 새로 고침에 사라지지 않게
        if (!tiles.SequenceEqual(Tiles)) Tiles = tiles;
        if (!sorted.Select(p => (p.Level, p.Text)).SequenceEqual(Problems.Select(p => (p.Level, p.Text)))) Problems = sorted;
        ErrorMessage = null;
    }

    private static IReadOnlyList<SummaryTile> Describe(ClusterTotals t)
    {
        return
        [
            new SummaryTile(L.T("Table_Node"), $"{t.NodesOnline} / {t.Nodes}", null, L.T("Status_Online")),
            new SummaryTile(L.T("Table_Guest"), L.T("Tables_TileRunning", t.Running), null,
                L.T("Tables_TileStopped", t.Stopped, t.Templates) + (t.Halted > 0 ? L.T("Main2_AndHalted", t.Halted) : "")),
            new SummaryTile("CPU", Format.Percent(t.CpuPercent), t.CpuPercent, L.T("Tables_TileCores", t.Cores)),
            new SummaryTile(L.T("Common_Memory"), Format.Percent(t.MemPercent), t.MemPercent,
                Format.UsedOf(t.MemUsed, t.MemTotal)),
            new SummaryTile(L.T("Table_Storage"), Format.Percent(t.StoragePercent), t.StoragePercent,
                Format.UsedOf(t.StorageUsed, t.StorageTotal))
        ];
    }

    private void DescribeCluster(IReadOnlyList<IReadOnlyDictionary<string, string>> rows, List<ClusterProblem> problems)
    {
        var cluster = rows.FirstOrDefault(r => r.GetValueOrDefault("type") == "cluster");
        Name = cluster?["name"] ?? _overview!.Nodes.FirstOrDefault()?.Node ?? string.Empty;
        if (cluster is null)
        {
            Quorum = new SummaryState(StatusLevel.Neutral, L.T("Tables_Standalone"));
            return;
        }

        var quorate = cluster.GetValueOrDefault("quorate") == "1";
        Quorum = quorate
            ? new SummaryState(StatusLevel.Good, L.T("Tables_Quorate"))
            : new SummaryState(StatusLevel.Error, L.T("Tables_NoQuorum"));
        if (!quorate) problems.Add(new ClusterProblem(StatusLevel.Error, L.T("Tables_ProblemNoQuorum"), "cluster"));
    }

    /// <summary>HA 로 관리하는 게스트가 있을 때만 보인다.</summary>
    private void DescribeHa(IReadOnlyList<IReadOnlyDictionary<string, string>> rows, List<ClusterProblem> problems)
    {
        var services = rows.Where(r => r.GetValueOrDefault("type") == "service").ToList();
        var broken = services.Where(s => StatusChip.LevelOf(DatacenterTables.HaState(s)) == StatusLevel.Error).ToList();
        problems.AddRange(broken.Select(s => new ClusterProblem(StatusLevel.Error,
            L.T("Tables_ProblemHa", s["sid"], StatusChip.NameOf(DatacenterTables.HaState(s))), "ha")));
        Ha = services.Count == 0
            ? null
            : new SummaryState(broken.Count > 0 ? StatusLevel.Error : StatusLevel.Good,
                L.T(broken.Count > 0 ? "Tables_StateProblem" : "Tables_StateOk"),
                L.T("Tables_HaDetail", services.Count,
                    rows.FirstOrDefault(r => r.GetValueOrDefault("type") == "master")?.GetValueOrDefault("node") ?? "-"));
    }

    private void DescribeCeph(CephStatus? ceph, List<ClusterProblem> problems)
    {
        if (ceph is null)
        {
            Ceph = null;
            return;
        }

        var level = StatusChip.LevelOf(ceph.Health);
        problems.AddRange(ceph.Warnings.Select(w => new ClusterProblem(level, $"Ceph: {w}", "ceph")));
        Ceph = new SummaryState(level, StatusChip.NameOf(ceph.Health), CephStatusTab.Describe(ceph));
    }

    /// <summary>권한이 없거나 잠깐 실패한 부분은 비워 두고 나머지를 보인다.</summary>
    private static async Task<IReadOnlyList<T>?> OrNull<T>(Task<IReadOnlyList<T>> request)
    {
        try
        {
            return await request;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<CephStatus?> CephAsync(ProxmoxApiClient api)
    {
        try
        {
            return CephStatus.Parse(await api.Cluster.CephStatusJsonAsync());
        }
        catch (Exception ex)
        {
            _noCeph = ex is ProxmoxApiException api500 && CephTabs.IsNotInstalled(api500); // 없으면 더 묻지 않는다
            return null;
        }
    }
}

/// <param name="Bar">막대로 보일 사용률(0~100) — 없으면 막대를 두지 않는다.</param>
public sealed record SummaryTile(string Label, string Value, double? Bar, string Detail)
{
    public bool HasBar => Bar is not null;

    public double Percent => Bar ?? 0;
}

/// <summary>한 부분의 상태 — 색을 정하는 뜻, 이름, 짧은 설명.</summary>
public sealed record SummaryState(StatusLevel Level, string Name, string Detail = "");
