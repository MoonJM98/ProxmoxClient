using ProxmoxClient.Core.Models;

namespace ProxmoxClient.UI.Services;

public enum GuestFilter
{
    All,
    Running,
    Stopped
}

/// <summary>게스트 목록 검색 조건 — PC 와 휴대폰이 함께 쓴다.</summary>
public static class GuestSearch
{
    /// <summary>
    ///     공백으로 나눈 낱말이 모두 이름·번호·노드·태그·풀 가운데 어딘가에 있으면 맞다.
    ///     <c>node:pve1</c>·<c>tag:prod</c>·<c>pool:dev</c>·<c>kind:vm</c> 은 그 값과 똑같은 것만(pve10 은 빼고).
    /// </summary>
    public static bool Matches(PveResource guest, string? query)
    {
        return Rank(guest, query) is not null;
    }

    /// <summary>얼마나 잘 맞나(작을수록 위). 맞지 않으면 null.</summary>
    public static int? Rank(PveResource guest, string? query)
    {
        var words = new List<string>();
        foreach (var word in (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (Exact(guest, word) is not { } matches) words.Add(word);
            else if (!matches) return null;
        return FindRank.Of(string.Join(' ', words), guest.Name, guest.VmId, [guest.Node, guest.Pool, ..guest.Tags]);
    }

    /// <summary>칸을 정한 낱말이면 맞는지, 아니면 null.</summary>
    private static bool? Exact(PveResource guest, string word)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return word.ToLowerInvariant().Split(':', 2) switch
        {
            ["node", var node] => guest.Node.Equals(node, comparison),
            ["tag", var tag] => guest.Tags.Any(t => t.Equals(tag, comparison)),
            ["pool", var pool] => string.Equals(guest.Pool, pool, comparison),
            ["kind", var kind] => guest.Kind.Label().Equals(kind, comparison),
            _ => null
        };
    }

    /// <summary>'중지됨'에는 템플릿과 일시 정지된 게스트를 섞지 않는다.</summary>
    public static bool Matches(PveResource guest, GuestFilter filter)
    {
        return filter switch
        {
            GuestFilter.Running => guest.IsRunning,
            GuestFilter.Stopped => guest.Status == "stopped" && !guest.IsTemplate,
            _ => true
        };
    }
}
