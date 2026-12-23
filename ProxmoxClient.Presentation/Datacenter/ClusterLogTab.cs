using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>클러스터 로그(웹 UI 아래 'Cluster log') — 노드·사용자별 최근 기록. 새 기록이 위에 온다.</summary>
internal static class ClusterLogTab
{
    /// <summary>한 번에 읽을 줄 수(웹 UI 와 같은 수준).</summary>
    private const int MaxLines = 500;

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "time", HeaderKey = "ClusterLog_Time", Width = 150, Format = TableFormats.EpochDate, Mobile = MobileColumn.Summary },
        new() { Key = "node", HeaderKey = "Table_Node", Width = 90, Mobile = MobileColumn.Summary },
        new() { Key = "tag", HeaderKey = "ClusterLog_Service", Width = 100, Mobile = MobileColumn.Summary },
        new() { Key = "pid", HeaderKey = "Dc2_LogPid", Width = 60, Mobile = MobileColumn.Detail },
        new() { Key = "user", HeaderKey = "ClusterLog_User", Width = 120, Mobile = MobileColumn.Summary },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 80, Mobile = MobileColumn.Status },
        new() { Key = "msg", HeaderKey = "ClusterLog_Message", Width = 0, Mobile = MobileColumn.Title, MobileText = CardText.LogMessage }
    ];

    public static TableSpec Create(ProxmoxApiClient api)
    {
        return new TableSpec(async () => (await api.Cluster.LogAsync(MaxLines))
                .OrderByDescending(r => r.TryGetValue("time", out var t) && long.TryParse(t, out var n) ? n : 0)
                .Select(WithSeverity)
                .ToList(),
            Columns, "ClusterLog_Hint")
        {
            IsLive = true,
            RowFilters =
            [
                new RowFilter("Cluster_FilterAll", _ => true),
                new RowFilter("Dc2_LogWarnings", row => row["_state"].Length > 0),
                new RowFilter("Dc2_LogErrors", row => row["_state"] == "error")
            ]
        };
    }

    /// <summary>경고·오류인 줄만 표시한다 — pri 는 syslog 등급(0 가장 심함 … 3 오류, 4 경고, 7 디버그).</summary>
    private static IReadOnlyDictionary<string, string> WithSeverity(IReadOnlyDictionary<string, string> row)
    {
        var severity = row.TryGetValue("pri", out var pri) && int.TryParse(pri, out var level)
            ? level <= 3 ? "error" : level == 4 ? "warning" : string.Empty
            : string.Empty;
        return new Dictionary<string, string>(row) { ["_state"] = severity };
    }
}
