using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>지금 봐야 할 문제 하나 — 누르면 <see cref="Target" />(게스트·노드·스토리지, 없으면 작업 목록)을 연다.</summary>
public sealed record ClusterProblem(StatusLevel Level, string Text, object? Target);

/// <summary>클러스터 전체 합계와 지금 볼 문제 — PC 첫 화면·휴대폰·데이터센터 요약이 함께 쓴다.</summary>
/// <param name="Halted">일시정지·오류로 멈춘 게스트.</param>
/// <param name="Unknown">노드가 끊겨 상태를 모르는 게스트 — 멈춘 것이 아니다.</param>
public sealed record ClusterTotals(
    int Nodes, int NodesOnline, int Running, int Stopped, int Halted, int Unknown, int Templates,
    int Cores, double CpuPercent, long MemUsed, long MemTotal, long StorageUsed, long StorageTotal,
    IReadOnlyList<ClusterProblem> Problems)
{
    private const int MemoryLimit = 90;

    public double MemPercent => Format.Ratio(MemUsed, MemTotal);

    public double StoragePercent => Format.Ratio(StorageUsed, StorageTotal);

    /// <summary>" · 멈춤 1 · 알 수 없음 2 · 템플릿 1" — 실행·중지 뒤에 잇는다. 없는 것은 적지 않는다.</summary>
    public string OtherGuests => (Halted > 0 ? L.T("Main2_AndHalted", Halted) : "") + AndUnknown(Unknown)
        + (Templates > 0 ? L.T("Main2_AndTemplates", Templates) : "");

    /// <summary>" · 알 수 없음 2" — 실행 수만 적는 자리에서도 꺼진 노드의 게스트가 멈춘 것으로 읽히지 않게 잇는다.</summary>
    public static string AndUnknown(IEnumerable<PveResource> guests) => AndUnknown(guests.Count(IsUnknown));

    private static string AndUnknown(int count) => count > 0 ? L.T("Main2_AndUnknown", count) : "";

    private static bool IsUnknown(PveResource guest) => !guest.IsTemplate && guest.IsUnknown;

    /// <summary>공유 스토리지는 노드마다 한 줄씩 와도 하나다.</summary>
    public static string StorageKey(PveStorage storage) => storage.IsShared ? storage.Storage : storage.Id;

    /// <param name="failedTasks">아직 보지 않은 실패한 작업의 수(<see cref="RecentTasks.NewFailures" />).</param>
    /// <param name="uncounted">용량 합계에 넣지 않을 스토리지(<see cref="StorageKey" />) — 문제는 그래도 알린다.</param>
    /// <param name="withHa">HA 표를 따로 읽어 그 문제를 스스로 적는 화면은 뺀다.</param>
    public static ClusterTotals From(IReadOnlyCollection<PveResource> guests, IReadOnlyCollection<PveNode> nodes,
        IReadOnlyCollection<PveStorage> storages, int failedTasks, IReadOnlyCollection<string>? uncounted = null, bool withHa = true)
    {
        var online = nodes.Where(n => n.IsOnline).ToList();
        var cores = online.Sum(n => n.CpuCount);
        var distinct = storages.Where(s => s.IsActive).DistinctBy(StorageKey).ToList();
        var counted = distinct.Where(s => uncounted?.Contains(StorageKey(s)) != true).ToList();
        return new ClusterTotals(nodes.Count, online.Count,
            guests.Count(g => g.IsRunning), guests.Count(g => !g.IsTemplate && g.Status == "stopped"),
            guests.Count(g => !g.IsTemplate && !g.IsRunning && !g.IsUnknown && g.Status != "stopped"),
            guests.Count(IsUnknown), guests.Count(g => g.IsTemplate),
            cores, cores == 0 ? 0 : online.Sum(n => n.CpuUsagePercent * n.CpuCount) / cores,
            online.Sum(n => n.MemBytes), online.Sum(n => n.MaxMemBytes),
            counted.Sum(s => s.DiskBytes), counted.Sum(s => s.MaxDiskBytes),
            FindProblems(guests, nodes, storages, distinct, failedTasks, withHa));
    }

    private static List<ClusterProblem> FindProblems(IReadOnlyCollection<PveResource> guests, IReadOnlyCollection<PveNode> nodes,
        IEnumerable<PveStorage> storages, IEnumerable<PveStorage> distinct, int failedTasks, bool withHa)
    {
        var problems = new List<ClusterProblem>();
        foreach (var node in nodes)
            if (!node.IsOnline)
                problems.Add(new ClusterProblem(StatusLevel.Error, L.T("Problem_NodeOffline", node.Node), node));
            else if (Format.Ratio(node.MemBytes, node.MaxMemBytes) is var percent and >= MemoryLimit)
                problems.Add(new ClusterProblem(StatusLevel.Warning, L.T("Problem_NodeMemory", node.Node, (int)percent), node));

        foreach (var guest in guests.Where(g => StatusNames.ResourceLevel(g.Status) == StatusLevel.Error))
            problems.Add(new ClusterProblem(StatusLevel.Error,
                L.T("Problem_Guest", $"{guest.VmId} {guest.Name}", StatusNames.Resource(guest.Status)), guest));
        foreach (var guest in guests.Where(g => withHa && StatusNames.HaLevel(g.HaState) == StatusLevel.Error))
            problems.Add(new ClusterProblem(StatusLevel.Error,
                L.T("Problem_Guest", $"{guest.VmId} {guest.Name}", StatusNames.Ha(guest.HaState)), guest));

        var offline = nodes.Where(n => !n.IsOnline).Select(n => n.Node).ToHashSet(); // 그 저장소들은 노드 한 줄로 충분하다
        foreach (var storage in storages.Where(s => !s.IsActive && !offline.Contains(s.Node)))
            problems.Add(new ClusterProblem(StatusLevel.Error, L.T("Problem_StorageInactive", storage.Storage, storage.Node), storage));

        foreach (var storage in distinct)
            if (StatusNames.UsageLevel(storage.UsagePercent) is var level and not StatusLevel.Neutral)
                problems.Add(new ClusterProblem(level, L.T("Problem_StorageFull", storage.Storage, (int)storage.UsagePercent), storage));

        if (failedTasks > 0) problems.Add(new ClusterProblem(StatusLevel.Error, L.T("Problem_TasksFailed", failedTasks), null));

        return [.. problems.OrderByDescending(p => p.Level)];
    }
}
