using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>데이터센터 HA 목록(WPF DatacenterTables 의 HA 부분) — 리소스·상태·규칙.</summary>
internal static partial class DatacenterTables
{
    private static readonly string[] HaStatusOrder = ["quorum", "fencing", "master", "lrm"];

    private static readonly IReadOnlyList<TableColumn> HaStatusColumns =
    [
        new() { Key = "_name", HeaderKey = "Table_Name", Width = 160, Mobile = MobileColumn.Title },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 140, Mobile = MobileColumn.Status },
        new() { Key = "timestamp", HeaderKey = "Dc2_HaLastSeen", Width = 160, Format = TableFormats.EpochDate, Mobile = MobileColumn.Summary },
        new() { Key = "status", HeaderKey = "Dc2_HaMessage", Width = 0, Mobile = MobileColumn.Detail }
    ];

    /// <param name="rules">PVE 9 이상 — 그룹 대신 되돌아가기를 정한다.</param>
    private static IReadOnlyList<TableColumn> HaColumns(ProxmoxApiClient api, bool rules)
    {
        var columns = new List<TableColumn>
        {
            new() { Key = "sid", HeaderKey = "Table_Id", Width = 80, Mobile = MobileColumn.Summary },
            new() { Key = "_name", HeaderKey = "Table_Name", Width = 110, Mobile = MobileColumn.Title },
            new() { Key = "_state", HeaderKey = "Table_State", Width = 90, Mobile = MobileColumn.Status },
            new() { Key = "node", HeaderKey = "Table_Node", Width = 60, Mobile = MobileColumn.Summary },
            new() { Key = "request_state", HeaderKey = "DcHa_Requested", Width = 70, Format = HaActions.RequestName,
                Blank = _ => HaActions.RequestName("started") },
            new() { Key = "max_restart", HeaderKey = "Table_MaxRestart", Width = 60, Blank = _ => "1" },
            new() { Key = "max_relocate", HeaderKey = "Table_MaxRelocate", Width = 60, Blank = _ => "1" },
            rules
                ? new() { Key = "failback", HeaderKey = "Dc2_HaFailback", Width = 60, Format = TableFormats.EnabledFlag }
                : new() { Key = "group", HeaderKey = "Table_Group", Width = 120, Mobile = MobileColumn.Summary }
        };
        if (HaActions.Rebalance(api).IsAvailable)
            columns.Add(new() { Key = "auto-rebalance", HeaderKey = "Dc2_HaRebalance", Width = 60, Format = TableFormats.EnabledFlag });
        columns.Add(new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0, Mobile = MobileColumn.Summary });
        return columns;
    }

    /// <summary>
    ///     상태 한 마디 — 펜싱은 armed-state, 서비스는 state, 관리자·노드는 "노드 (상태, 시각)" 글에서 상태만.
    ///     HA 를 해제하면 관리자 글은 괄호 뒤에 그 사실이 붙는다 — 관리자가 살아 있다는 것보다 먼저 알려야 한다.
    ///     노드의 유지 보수는 요청한 때부터 보인다 — HA 관리자가 처리하고 노드가 따르기까지 시간이 걸린다.
    /// </summary>
    internal static string HaState(IReadOnlyDictionary<string, string> row)
    {
        if (Value(row, "armed-state") is { Length: > 0 } armed) return armed;
        if (Value(row, "state") is { Length: > 0 } state) return state;

        var text = Value(row, "status");
        var (open, close) = (text.IndexOf('('), text.IndexOf(')'));
        if (open < 0 || close < open) return text;

        if (new[] { "disarmed", "disarming" }.FirstOrDefault(text[close..].Contains) is { } released) return released;

        var word = text[(open + 1)..close].Split(',')[0];
        if (word.EndsWith("dead?", StringComparison.Ordinal)) return "dead"; // "old timestamp - dead?"
        if (Value(row, "maintenance-request-queued") == "1") return "maintenance queued";

        return Value(row, "maintenance-requested") == "1" && word != "maintenance mode" ? "maintenance requested" : word;
    }

    private static IReadOnlyDictionary<string, string> WithHaState(IReadOnlyDictionary<string, string> row)
    {
        return new Dictionary<string, string>(row)
        {
            ["_state"] = HaState(row),
            ["_name"] = Value(row, "type") switch
            {
                "quorum" => UiText.T("Table_Quorate"),
                "fencing" => UiText.T("Dc2_HaFencing"),
                "master" => UiText.T("Dc2_HaMaster", row["node"]),
                "lrm" => UiText.T("Dc2_HaNode", row["node"]),
                _ => row["id"]
            }
        };
    }

    public static TableSpec HaResources(ProxmoxApiClient api, string? lacking, bool rules)
    {
        IReadOnlyList<IReadOnlyDictionary<string, string>> status = [];
        return new TableSpec(async () =>
            {
                status = await OrEmptyAsync(api.Ha.StatusAsync());
                return await HaResourcesAsync(api, status);
            }, HaColumns(api, rules), "DcHa_Hint", HaActions.Resources(api, rules).Needing(lacking))
        {
            IsLive = true, Banner = () => Task.FromResult(HaActions.DisarmedBanner(api, lacking, status))
        };
    }

    /// <summary>
    ///     목록은 설정(요청한 상태)만 준다 — 실제 상태와 지금 있는 노드, 게스트 이름을 붙인다. 붙일 것을 못 읽어도 목록은 보인다.
    /// </summary>
    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> HaResourcesAsync(ProxmoxApiClient api,
        IReadOnlyList<IReadOnlyDictionary<string, string>> status)
    {
        var resources = await api.Ha.ListResourcesAsync();
        var actual = status.Where(row => row.ContainsKey("sid")).ToLookup(row => row["sid"]);
        var known = (await OrEmptyAsync(api.Cluster.ResourcesAsync("vm"))).ToLookup(HaActions.SidOf);
        return resources.Select(row =>
        {
            var sid = row["sid"];
            var service = actual[sid].FirstOrDefault();
            var guest = known[sid].FirstOrDefault();
            return new Dictionary<string, string>(row)
            {
                ["_state"] = service is null ? "unknown" : HaState(service),
                ["_name"] = guest is null ? sid : Value(guest, "name"),
                ["node"] = Value(service ?? guest ?? row, "node"),
                ["request_state"] = Value(row, "state")
            };
        }).ToList();
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> OrEmptyAsync(
        Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> read)
    {
        try
        {
            return await read;
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[HA] 상태를 읽지 못함: {ex.Message}");
            return [];
        }
    }

    /// <summary>관리자와 노드의 상태 — 게스트는 리소스 표에 있다.</summary>
    /// <param name="lacksMaintain">노드를 유지 보수에 넣고 빼는 데 모자란 권한 — HA 의 다른 일과 다르다.</param>
    public static TableSpec HaStatus(ProxmoxApiClient api, string? lacking, string? lacksMaintain)
    {
        IReadOnlyList<IReadOnlyDictionary<string, string>> status = [];
        return new TableSpec(async () =>
            {
                status = await api.Ha.StatusAsync();
                return status.Where(row => Value(row, "type") != "service")
                    .OrderBy(row => (uint)Array.IndexOf(HaStatusOrder, Value(row, "type"))) // 모르는 줄(-1)은 끝에
                    .ThenBy(row => Value(row, "node"), StringComparer.OrdinalIgnoreCase)
                    .Select(WithHaState).ToList();
            }, HaStatusColumns, "DcHa_StatusHint",
            [
                HaActions.ManagerStatus(api),
                .. HaActions.Maintenance(api, () => HaActions.IsDisarmed(HaActions.ArmedState(status))).Needing(lacksMaintain),
                .. new[] { HaActions.Arm(api), HaActions.Disarm(api) }.Needing(lacking)
            ])
        {
            IsLive = true, Banner = () => Task.FromResult(HaActions.DisarmedBanner(api, lacking, status))
        };
    }

    /// <summary>웹 UI 의 HA 화면 — 상태·리소스와, 서버 버전에 따라 규칙(PVE 9) 또는 그룹(PVE 8).</summary>
    public static DeferredSpec Ha(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return HaActions.View(api, permissions, HaResources);
    }
}
