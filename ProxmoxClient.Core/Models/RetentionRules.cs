namespace ProxmoxClient.Core.Models;

/// <summary>백업 보관 규칙(prune-backups) — 최근·매일 등 종류마다 남기는 개수. 모두 보관이면 비어 있다.</summary>
public sealed record RetentionRules(IReadOnlyList<(string Key, int Count)> Items)
{
    /// <summary>정리하지 않고 백업할 때 서버가 받아 주는 (보호 안 된) 백업 수. 규칙이 없으면 0.</summary>
    public int Limit => Items.Sum(r => r.Count);

    /// <param name="value">"keep-last=3,keep-weekly=2"</param>
    public static RetentionRules Parse(string? value)
    {
        var rules = PropertyString.Parse(value);
        return new RetentionRules(rules.IsOn("keep-all")
            ? []
            : rules.Items.Select(r => (r.Key, Count: int.TryParse(r.Value, out var count) ? count : 0)).Where(r => r.Count > 0).ToList());
    }
}
