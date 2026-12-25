using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.ViewModels;

public enum GuestSort
{
    Id,
    Name,
    Cpu,
    Memory,
    NodeCpu,
    NodeMemory
}

/// <summary>휴대폰 게스트 목록의 정렬과 필터 — null 은 거르지 않음.</summary>
public sealed record GuestListOptions
{
    public GuestSort Sort { get; init; }

    public ResourceKind? Kind { get; init; }

    public string? Node { get; init; }

    public string? Pool { get; init; }

    public string? Tag { get; init; }

    public bool IsDefault => this == new GuestListOptions();

    /// <summary>노드에서 차지하는 몫으로 정렬했다 — 줄에도 그 값을 보인다.</summary>
    public bool SortsByNode => Sort is GuestSort.NodeCpu or GuestSort.NodeMemory;

    public IEnumerable<PveResource> Apply(IEnumerable<PveResource> guests)
    {
        var matched = guests.Where(g => (Kind is null || g.Kind == Kind) && (Node is null || g.Node == Node)
                                        && (Pool is null || g.Pool == Pool) && (Tag is null || g.Tags.Contains(Tag)));
        var favoritesFirst = matched.OrderByDescending(g => g.IsFavorite);
        return Sort switch
        {
            GuestSort.Name => favoritesFirst.ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            GuestSort.Cpu => favoritesFirst.ThenByDescending(g => g.CpuUsagePercent),
            GuestSort.Memory => favoritesFirst.ThenByDescending(g => g.MemBytes),
            GuestSort.NodeCpu => favoritesFirst.ThenByDescending(g => g.NodeCpuPercent),
            GuestSort.NodeMemory => favoritesFirst.ThenByDescending(g => g.NodeMemPercent),
            _ => favoritesFirst.ThenBy(g => g.VmId)
        };
    }

    /// <summary>걸린 것마다 칩 하나 — 목록 위에 보이고, 누르면 그것만 풀린다.</summary>
    public IReadOnlyList<FilterChip> Chips()
    {
        var chips = new List<FilterChip>();
        if (Sort != GuestSort.Id) chips.Add(new FilterChip(L.T("Phone_SortedBy", SortName(Sort)), this with { Sort = GuestSort.Id }));
        if (Kind is { } kind) chips.Add(new FilterChip(kind.Label(), this with { Kind = null }));
        if (Node is not null) chips.Add(new FilterChip(Node, this with { Node = null }));
        if (Pool is not null) chips.Add(new FilterChip($"{L.T("Table_Pool")} {Pool}", this with { Pool = null }));
        if (Tag is not null) chips.Add(new FilterChip(Tag, this with { Tag = null }));
        return chips;
    }

    public static string SortName(GuestSort sort)
    {
        return L.T(sort switch
        {
            GuestSort.Memory => "Common_Memory",
            GuestSort.NodeCpu or GuestSort.NodeMemory => $"Shell_{sort}",
            _ => $"Phone_Sort{sort}"
        });
    }
}

/// <summary>걸린 정렬·필터 하나 — <paramref name="Without" /> 은 이것을 푼 뒤의 설정.</summary>
public sealed record FilterChip(string Text, GuestListOptions Without);
