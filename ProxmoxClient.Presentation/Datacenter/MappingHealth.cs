using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>매핑이 노드의 실제 장치와 맞는지 — 맞지 않으면 그 매핑을 쓰는 게스트가 켜지지 않는다.</summary>
internal static class MappingHealth
{
    /// <summary>매핑마다 상태(_state)와 까닭(_problem)을 붙인다. 답하지 않는 노드는 '확인 못 함'이고 목록은 그대로 보인다.</summary>
    public static async Task<IReadOnlyList<Row>> ListAsync(ProxmoxApiClient api, string kind)
    {
        var rows = await api.Mappings.ListAsync(kind);
        if (rows.Count == 0) return rows;

        var status = (await api.GetNodesAsync()).ToDictionary(node => node.Node, node => node.IsOnline);
        var checks = (await Task.WhenAll(rows.SelectMany(Nodes).Distinct().Select(CheckAsync))).ToDictionary(check => check.Node);
        return rows.Select(row =>
        {
            var nodes = Nodes(row).Select(node => checks[node]).ToList();
            var wrong = nodes.Where(check => check.Problems?.ContainsKey(row["id"]) == true).ToList();
            var unknown = nodes.Where(check => check.Problems is null).ToList();
            return (Row)new Dictionary<string, string>(row, StringComparer.Ordinal)
            {
                ["_state"] = wrong.Count > 0 ? "error: " + Names(wrong) : unknown.Count > 0 ? "warning: " + Names(unknown) : "ok",
                ["_problem"] = string.Join('\n', wrong.Select(check => $"{check.Node}: {check.Problems![row["id"]]}")
                    .Concat(unknown.Select(check => check.Failure)))
            };
        }).ToList();

        async Task<NodeCheck> CheckAsync(string node)
        {
            if (!status.TryGetValue(node, out var isOnline)) return new NodeCheck(node, null, UiText.T("FormDialog_NotInList", node));
            if (!isOnline) return new NodeCheck(node, null, $"{node}: {UiText.T("Status_Offline")}");
            try
            {
                return new NodeCheck(node, await api.Mappings.ProblemsAsync(kind, node));
            }
            catch (ProxmoxApiException ex)
            {
                return new NodeCheck(node, null, $"{node}: {ex.Message}");
            }
        }

        static string Names(IEnumerable<NodeCheck> checks) => string.Join(", ", checks.Select(check => check.Node));
    }

    public static string StateName(string state) => state.Split(": ") is [var level, var nodes]
        ? UiText.T(level == "error" ? "Cm_MappingWrong" : "Cm_MappingUnknown", nodes)
        : UiText.T("Tables_State_ok");

    /// <summary>매핑에 적힌 노드들 — 한 노드에 장치가 여럿일 수 있다.</summary>
    public static IEnumerable<string> Nodes(Row row) =>
        MappingActions.Entries(Value(row, "map")).Select(entry => entry.Get("node")).Distinct();

    /// <param name="Problems">맞지 않는 매핑과 까닭. 확인하지 못했으면 null 이고 까닭은 Failure.</param>
    private sealed record NodeCheck(string Node, IReadOnlyDictionary<string, string>? Problems, string Failure = "");
}
