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
    private IReadOnlyList<IReadOnlyDictionary<string, string>>? _members;
    private IReadOnlyList<PveTask> _tasks = [];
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

    /// <summary>클러스터의 식별자(혼자 쓰는 서버면 그 서버의 것) — 9.2 의 뒤쪽 갱신부터 온다.</summary>
    [ObservableProperty] public partial string? ClusterId { get; private set; }

    /// <summary>합계 — 노드·게스트·CPU·메모리·스토리지.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoaded), nameof(IsLoading))]
    public partial IReadOnlyList<SummaryTile> Tiles { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems))]
    public partial IReadOnlyList<ClusterProblem> Problems { get; private set; } = [];

    public ObservableCollection<SummaryNode> Nodes { get; } = [];

    /// <summary>노드마다 구독 수준이 다르면 그 안내.</summary>
    [ObservableProperty] public partial string? NodeNote { get; private set; }

    /// <summary>쓰는 클러스터에서만 값이 있다.</summary>
    [ObservableProperty] public partial SummaryState? Ha { get; private set; }

    /// <inheritdoc cref="Ha" />
    [ObservableProperty] public partial SummaryState? Ceph { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsLoading))]
    public partial string? ErrorMessage { get; private set; }

    /// <summary>메모의 앞 세 줄 — 나머지는 [더 보기]로 메모 탭에서.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMemo))]
    public partial string Memo { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool HasMoreMemo { get; private set; }

    public bool HasMemo => Memo.Length > 0;

    public bool HasProblems => Problems.Count > 0;

    public bool HasError => ErrorMessage is not null;

    public bool IsLoaded => Tiles.Count > 0;

    public bool IsLoading => !IsLoaded && !HasError;

    public void Start()
    {
        _refresher.Start();
        _ = RefreshAsync();
    }

    public void Stop()
    {
        _refresher.Stop();
    }

    public Task RefreshAsync()
    {
        return Task.WhenAll(_refresher.RefreshNowAsync(), LoadMemoAsync());
    }

    [RelayCommand]
    private void OpenNode(SummaryNode node)
    {
        ResourceOpener.Open(_session, _overview!, node.Node, "summary"); // 상태를 보러 온 것이다
    }

    [RelayCommand]
    private Task CopyIdAsync()
    {
        return ClipboardHelper.SetTextAsync(ClusterId!);
    }

    [RelayCommand]
    private async Task ChooseStoragesAsync()
    {
        var storages = _overview!.Storages.DistinctBy(ClusterTotals.StorageKey).OrderBy(s => s.Storage).ThenBy(s => s.Node).ToList();
        var keys = storages.Select(ClusterTotals.StorageKey).ToList();
        var picked = await AppUi.FormAsync(null, L.T("Dc2_CountedStorages"),
        [
            new FormField
            {
                Key = "storages", LabelKey = "Table_Storage", Kind = FormFieldKind.MultiChoice, Required = true,
                Choices = storages.Select(s => (ClusterTotals.StorageKey(s), s.IsShared ? s.Storage : $"{s.Storage} ({s.Node})")).ToList(),
                Initial = string.Join(",", keys.Except(_session.UncountedStorages)), Hint = L.T("Dc2_CountedHint")
            }
        ]);
        if (picked is null) return;

        _session.UncountedStorages = keys.Except(picked["storages"].Split(',')).ToList();
        await RefreshAsync();
    }

    [RelayCommand]
    private void OpenProblem(ClusterProblem problem)
    {
        if (problem.Target is PveResource or PveNode or PveStorage) ResourceOpener.Open(_session, _overview!, problem.Target, "summary");
        else _openTab(problem.Target as string ?? "tasks");
        if (problem.Target is null) _session.RecentTasks.MarkSeen(_tasks); // 실패한 작업의 목록이 열렸다
    }

    [RelayCommand]
    private void OpenTab(string id)
    {
        _openTab(id);
    }

    /// <summary>메모는 자주 바뀌지 않는다 — 화면을 열 때와 새로 고칠 때만 읽는다.</summary>
    private async Task LoadMemoAsync()
    {
        if (await OrNull(_session.Api.Cluster.GetOptionsAsync()) is not { } options) return;

        var memo = options.GetValueOrDefault("description", string.Empty).Trim();
        Memo = Markdown.Preview(memo, 3);
        HasMoreMemo = Memo != memo;
    }

    private async Task LoadAsync()
    {
        var api = _session.Api;
        var overview = _session.ReadOverviewAsync();
        var status = OrNull(api.Cluster.StatusAsync());
        var tasks = OrNull(api.GetClusterTasksAsync());
        var haStatus = OrNull(api.Ha.StatusAsync());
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
        _members = await status ?? _members; // 읽지 못하면 앞에서 읽은 것
        DescribeCluster(problems);
        DescribeNodes(_members ?? []);
        var ha = await haStatus;
        DescribeHa(ha ?? [], problems);
        DescribeCeph(await ceph, problems);
        if (await notBackedUp is { Count: > 0 } missed)
            problems.Add(new ClusterProblem(StatusLevel.Warning, L.T("Tables_ProblemNotBackedUp", missed.Count), "backup"));

        _tasks = await tasks ?? _tasks;
        var totals = ClusterTotals.From(_overview.Guests, _overview.Nodes, _overview.Storages,
            _session.RecentTasks.NewFailures(_tasks).Count(), _session.UncountedStorages, withHa: ha is null);
        var tiles = Describe(totals);
        var sorted = problems.Concat(totals.Problems).OrderByDescending(p => p.Level).ToList();
        // 바뀔 때만 다시 그린다 — 누르고 있던 줄이 새로 고침에 사라지지 않게
        if (!tiles.SequenceEqual(Tiles)) Tiles = tiles;
        if (!sorted.Select(p => (p.Level, p.Text)).SequenceEqual(Problems.Select(p => (p.Level, p.Text)))) Problems = sorted;
        ErrorMessage = null;
    }

    private IReadOnlyList<SummaryTile> Describe(ClusterTotals t)
    {
        var kinds = new[] { ("VM", ResourceKind.Qemu), ("CT", ResourceKind.Lxc) }
            .Select(kind => DescribeGuests(kind.Item1, _overview!.Guests.Where(g => g.Kind == kind.Item2).ToList()));
        var storages = _overview!.Storages.Select(ClusterTotals.StorageKey).ToHashSet();
        var counted = storages.Except(_session.UncountedStorages).Count();
        return
        [
            new SummaryTile(L.T("Tab_Nodes"), $"{t.NodesOnline} / {t.Nodes}", null, L.T("Status_Online")),
            new SummaryTile(L.T("Tab_Guests"), L.T("Tables_TileRunning", t.Running), null,
                string.Join("\n", kinds.Where(line => line.Length > 0))),
            new SummaryTile("CPU", Format.Percent(t.CpuPercent), t.CpuPercent, L.T("Tables_TileCores", t.Cores)),
            new SummaryTile(L.T("Common_Memory"), Format.Percent(t.MemPercent), t.MemPercent,
                Format.UsedOf(t.MemUsed, t.MemTotal)),
            new SummaryTile(L.T("Table_Storage"), Format.Percent(t.StoragePercent), t.StoragePercent,
                Format.UsedOf(t.StorageUsed, t.StorageTotal)
                + (counted < storages.Count ? "\n" + L.T("Dc2_CountedOf", storages.Count, counted) : ""), CanChoose: true)
        ];
    }

    /// <summary>"VM 실행 2 · 정지 1 · 템플릿 1" — 없는 것은 적지 않는다.</summary>
    private static string DescribeGuests(string kind, IReadOnlyCollection<PveResource> guests)
    {
        if (guests.Count == 0) return "";

        var t = ClusterTotals.From(guests, [], [], 0);
        return L.T("Dc2_KindRunning", kind, t.Running) + (t.Stopped > 0 ? L.T("Dc2_AndStopped", t.Stopped) : "")
            + (t.Halted > 0 ? L.T("Main2_AndHalted", t.Halted) : "") + (t.Templates > 0 ? L.T("Main2_AndTemplates", t.Templates) : "");
    }

    private void DescribeCluster(List<ClusterProblem> problems)
    {
        if (_members is not { } rows) // 볼 권한이 없으면 클러스터인지도 모른다
        {
            Name = _session.DisplayName;
            return;
        }

        var cluster = rows.FirstOrDefault(r => r.GetValueOrDefault("type") == "cluster");
        Name = cluster?["name"] ?? _overview!.Nodes.FirstOrDefault()?.Node ?? string.Empty;
        ClusterId = (cluster ?? rows.FirstOrDefault())?.GetValueOrDefault("cluster-id");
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

    private void DescribeNodes(IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
    {
        var addresses = rows.Where(r => r.GetValueOrDefault("type") == "node").ToDictionary(r => r["name"], r => r.GetValueOrDefault("ip"));
        var nodes = _overview!.Nodes.OrderBy(n => n.Node, StringComparer.OrdinalIgnoreCase)
            .Select(n => new SummaryNode(n, string.Join(" · ", new[] { addresses.GetValueOrDefault(n.Node), Subscription(n.Level) }.OfType<string>())))
            .ToList();
        CollectionSync.Sync(Nodes, nodes, n => n.Node.Node, (current, incoming) =>
        {
            current.Node.CopyFrom(incoming.Node);
            current.Detail = incoming.Detail;
        });
        NodeNote = nodes.Select(n => n.Node.Level).OfType<string>().Distinct().Count() > 1 ? L.T("Dc2_MixedSubscription") : null;
    }

    /// <summary>꺼진 노드의 구독은 알 수 없다(null).</summary>
    private static string? Subscription(string? level)
    {
        return level switch
        {
            null => null,
            "" => L.T("Dc2_NoSubscription"),
            _ => L.T("Dc2_Subscription", level switch { "c" => "Community", "b" => "Basic", "s" => "Standard", "p" => "Premium", _ => level })
        };
    }

    /// <summary>HA 로 관리하는 게스트가 있거나 HA 를 해제해 뒀을 때만 보인다.</summary>
    private void DescribeHa(IReadOnlyList<IReadOnlyDictionary<string, string>> rows, List<ClusterProblem> problems)
    {
        var services = rows.Where(r => r.GetValueOrDefault("type") == "service").ToList();
        var broken = services.Where(s => StatusChip.LevelOf(DatacenterTables.HaState(s)) == StatusLevel.Error).ToList();
        problems.AddRange(broken.Select(s => new ClusterProblem(StatusLevel.Error,
            L.T("Tables_ProblemHa", HaGuest(s["sid"]), StatusChip.NameOf(DatacenterTables.HaState(s))), "ha")));
        var armed = HaActions.ArmedState(rows);
        var disarmed = HaActions.IsDisarmed(armed);
        if (disarmed) problems.Add(new ClusterProblem(StatusChip.LevelOf(armed), L.T("Dc2_ProblemHa_" + armed), "ha"));

        Ha = services.Count == 0 && !disarmed
            ? null
            : new SummaryState(broken.Count > 0 ? StatusLevel.Error : disarmed ? StatusChip.LevelOf(armed) : StatusLevel.Good,
                disarmed ? StatusChip.NameOf(armed) : L.T(broken.Count > 0 ? "Tables_StateProblem" : "Tables_StateOk"),
                L.T("Tables_HaDetail", services.Count,
                    rows.FirstOrDefault(r => r.GetValueOrDefault("type") == "master")?.GetValueOrDefault("node") ?? "-"));
    }

    /// <summary>"db-01 (vm:101)" — 볼 수 없는 게스트면 번호만.</summary>
    private string HaGuest(string sid)
    {
        var guest = _overview!.Guests.FirstOrDefault(g => sid.EndsWith($":{g.VmId}", StringComparison.Ordinal));
        return guest is { Name.Length: > 0 } ? $"{guest.Name} ({sid})" : sid;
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
    private static async Task<T?> OrNull<T>(Task<T> request) where T : class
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

/// <summary>노드 한 줄 — 사용량에 주소와 구독을 더했다.</summary>
public sealed partial class SummaryNode(PveNode node, string detail) : ObservableObject
{
    public PveNode Node { get; } = node;

    [ObservableProperty] public partial string Detail { get; set; } = detail;
}

/// <param name="Bar">막대로 보일 사용률(0~100) — 없으면 막대를 두지 않는다.</param>
/// <param name="CanChoose">무엇을 셀지 고르는 단추를 둔다.</param>
public sealed record SummaryTile(string Label, string Value, double? Bar, string Detail, bool CanChoose = false)
{
    public bool HasBar => Bar is not null;

    public double Percent => Bar ?? 0;
}

/// <summary>한 부분의 상태 — 색을 정하는 뜻, 이름, 짧은 설명.</summary>
public sealed record SummaryState(StatusLevel Level, string Name, string Detail = "");
