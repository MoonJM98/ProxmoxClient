using System.Text.Json;
using ProxmoxClient.Core.Api;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Core.Models;

/// <summary>
///     SDN 목록(pending=1)의 한 줄 — 서버는 이미 적용한 값을 윗단에, 고쳐 두고 적용하지 않은 값을 pending(JSON 객체)에 준다.
///     state 는 new·changed·deleted 다. 새로 만든 것은 값이 pending 에만 있고, 지운 칸은 pending 에 "deleted" 로 온다.
/// </summary>
public static class PendingRow
{
    /// <summary>적용하면 될 값으로 덮은 행과, 고친 것이면 바뀐 칸(비면 빈 글).</summary>
    public static (Row Row, IReadOnlyList<(string Key, string Old, string New)> Changes) Read(Row row)
    {
        var state = row.GetValueOrDefault("state");
        if (state is not ("new" or "changed") || !row.TryGetValue("pending", out var json) || json.Length == 0) return (row, []);

        var merged = new Dictionary<string, string>(row);
        merged.Remove("pending");
        var changes = new List<(string, string, string)>();
        using var pending = JsonDocument.Parse(json);
        foreach (var property in pending.RootElement.EnumerateObject())
        {
            var old = row.GetValueOrDefault(property.Name, string.Empty);
            var value = ProxmoxApiClient.ToText(property.Value);
            if (value == "deleted") value = string.Empty;
            if (state == "changed" && old != value) changes.Add((property.Name, old, value));
            merged[property.Name] = value;
        }

        return (merged, changes);
    }
}
