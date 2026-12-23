namespace ProxmoxClient.Presentation.Shared;

/// <summary>바로 찾기의 순서 — 번호·이름이 같은 것, 그것으로 시작하는 것, 이름 안에 있는 것, 곁들인 글(노드·태그·풀)에 있는 것.</summary>
public static class FindRank
{
    private const int Lowest = 3;

    /// <summary>
    ///     얼마나 잘 맞나(작을수록 위). 공백으로 나눈 낱말이 모두 어딘가에 있어야 한다 — 하나라도 없으면 null.
    ///     낱말이 여럿이면 가장 잘 맞은 것을 따른다("web pve1" 은 이름이 web 으로 시작하는 pve1 의 게스트가 먼저다).
    /// </summary>
    public static int? Of(string? query, string name, int? number, IEnumerable<string?> more)
    {
        var words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return Lowest;

        var ranks = words.Select(word => RankOf(word, name, number?.ToString() ?? string.Empty, more)).ToList();
        return ranks.Contains(null) ? null : ranks.Min();
    }

    private static int? RankOf(string word, string name, string number, IEnumerable<string?> more)
    {
        const StringComparison comparison = StringComparison.CurrentCultureIgnoreCase;
        if (number == word || name.Equals(word, comparison)) return 0;
        if (number.StartsWith(word, StringComparison.Ordinal) || name.StartsWith(word, comparison)) return 1;
        if (number.Contains(word, StringComparison.Ordinal) || name.Contains(word, comparison)) return 2;
        return more.Any(text => text?.Contains(word, comparison) == true) ? Lowest : null;
    }
}
