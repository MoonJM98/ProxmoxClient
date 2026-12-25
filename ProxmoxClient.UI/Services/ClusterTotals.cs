using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>지금 봐야 할 문제 하나 — 누르면 <see cref="Target" />(게스트·노드·스토리지, 없으면 작업 목록)을 연다.</summary>
public sealed record ClusterProblem(StatusLevel Level, string Text, object? Target);

/// <summary>클러스터 전체 합계와 지금 볼 문제 — PC 첫 화면·휴대폰·데이터센터 요약이 함께 쓴다.</summary>
/// <param name="Halted">일시정지·오류로 멈췄거나 노드가 끊겨 모르는 게스트.</param>
public sealed record ClusterTotals(
    int Nodes, int NodesOnline, int Running, int Stopped, int Halted, int Templates,
    int Cores, double CpuPercent, long MemUsed, long MemTotal, long StorageUsed, long StorageTotal,
    IReadOnlyList<ClusterProblem> Problems)
{
    private const int MemoryLimit = 90;
    private static readonly TimeSpan FailedTaskAge = TimeSpan.FromHours(24);

    public double MemPercent => Format.Ratio(MemUsed, MemTotal);

    public double StoragePercent => Format.Ratio(StorageUsed, StorageTotal);

    /// <summary>공유 스토리지는 노드마다 한 줄씩 와도 하나다.</summary>
    public static string StorageKey(PveStorage storage) => storage.IsShared ? storage.Storage : storage.Id;

    /// <param name="uncounted">용량 합계에 넣지 않을 스토리지(<see cref="StorageKey" />) — 문제는 그래도 알린다.</param>
    /// <param name="withHa">HA 표를 따로 읽어 그 문제를 스스로 적는 화면은 뺀다.</param>
    public static ClusterTotals From(IReadOnlyCollection<PveResource> guests, IReadOnlyCollection<PveNode> nodes,
        IReadOnlyCollection<PveStorage> storages, IEnumerable<PveTask> tasks, IReadOnlyCollection<string>? uncounted = null, bool withHa = true)
    {
        var online = nodes.Where(n => n.IsOnline).ToList();
        var cores = online.Sum(n => n.CpuCount);
        var distinct = storages.Where(s => s.IsActive).DistinctBy(StorageKey).ToList();
        var counted = distinct.Where(s => uncounted?.Contains(StorageKey(s)) != true).ToList();
        return new ClusterTotals(nodes.Count, online.Count,
            guests.Count(g => g.IsRunning), guests.Count(g => !g.IsTemplate && g.Status == "stopped"),
            guests.Count(g => !g.IsTemplate && !g.IsRunning && g.Status != "stopped"), guests.Count(g => g.IsTemplate),
            cores, cores == 0 ? 0 : online.Sum(n => n.CpuUsagePercent * n.CpuCount) / cores,
            online.Sum(n => n.MemBytes), online.Sum(n => n.MaxMemBytes),
            counted.Sum(s => s.DiskBytes), counted.Sum(s => s.MaxDiskBytes),
            FindProblems(guests, nodes, storages, distinct, tasks, withHa));
    }

    private static List<ClusterProblem> FindProblems(IReadOnlyCollection<PveResource> guests, IReadOnlyCollection<PveNode> nodes,
        IEnumerable<PveStorage> storages, IEnumerable<PveStorage> distinct, IEnumerable<PveTask> tasks, bool withHa)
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

        if (CountFailed(tasks) is var failed and > 0) problems.Add(new ClusterProblem(StatusLevel.Error, L.T("Problem_TasksFailed", failed), null));

        return [.. problems.OrderByDescending(p => p.Level)];
    }

    /// <summary>최근 작업 가운데 지난 하루에 실패한 수 — 서버의 목록에는 노드마다 25개뿐이라 하루치를 다 센 것은 아니다.</summary>
    public static int CountFailed(IEnumerable<PveTask> tasks)
    {
        var since = DateTime.UtcNow - FailedTaskAge;
        return tasks.Count(t => StatusNames.TaskLevel(t.Status) == StatusLevel.Error && t.StartTimeUtc >= since);
    }
}
