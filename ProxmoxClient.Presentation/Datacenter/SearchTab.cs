using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     데이터센터 "검색" 탭 — 클러스터의 모든 리소스(노드·게스트·저장소·풀·SDN)를 한 표에 모아 필터로 찾는다.
///     서버가 권한에 맞게 걸러 주므로 누구에게나 보인다.
/// </summary>
internal static class SearchTab
{
    internal static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "type", HeaderKey = "Table_Type", Width = 80, Format = TypeName, Mobile = MobileColumn.Summary },
        new() { Key = "description", HeaderKey = "Table_Name", Width = 200, Mobile = MobileColumn.Title },
        new() { Key = "vmid", HeaderKey = "Table_Id", Width = 60, Mobile = MobileColumn.Summary },
        new() { Key = "node", HeaderKey = "Table_Node", Width = 90, Mobile = MobileColumn.Summary },
        new() { Key = "status", HeaderKey = "Table_State", Width = 80, Mobile = MobileColumn.Status },
        new() { Key = "tags", HeaderKey = "MainWindow_23", Width = 90, Format = GuestTags.Text, HideWhenEmpty = true, Mobile = MobileColumn.Summary },
        new() { Key = "pool", HeaderKey = "Table_Pool", Width = 90, HideWhenEmpty = true, Mobile = MobileColumn.Summary },
        new() { Key = "cpu", HeaderKey = "Table_Cpu", Width = 70, Format = TableFormats.Percent },
        new() { Key = "memusage", HeaderKey = "Table_MemoryUsage", Width = 100, Format = TableFormats.Percent },
        new() { Key = "diskusage", HeaderKey = "Table_DiskUsage", Width = 100, Format = TableFormats.Percent },
        new() { Key = "nodecpu", HeaderKey = "Shell_NodeCpu", Width = 100, Format = TableFormats.Percent },
        new() { Key = "nodemem", HeaderKey = "Shell_NodeMemory", Width = 100, Format = TableFormats.Percent },
        new() { Key = "uptime", HeaderKey = "Table_Uptime", Width = 0, Format = TableFormats.Uptime }
    ];

    internal static string TypeName(string raw)
    {
        return raw switch
        {
            "qemu" => "VM",
            "lxc" => "CT",
            "node" => UiText.T("Table_Node"),
            "storage" => UiText.T("Table_Storage"),
            "pool" => UiText.T("Table_Pool"),
            _ => "SDN" // PVE 9 는 SDN 영역이 type=network
        };
    }

    /// <param name="open">행을 두 번 눌렀을 때 그 리소스 창을 여는 동작(없으면 두 번 눌러도 아무 일도 없다).</param>
    /// <param name="actions">표 위 버튼(클러스터 일괄 작업 등).</param>
    public static TableSpec Create(ProxmoxApiClient api,
        Action<IReadOnlyDictionary<string, string>, object?>? open,
        IReadOnlyList<TableAction>? actions = null)
    {
        return new TableSpec(
            async () => ToSearchRows(await api.Cluster.ResourcesAsync()),
            Columns, "DcSearch_Hint", actions, filterable: true, open: open)
        {
            IsLive = true,
            CanOpen = CanOpen
        };
    }

    /// <summary>SDN 은 따로 볼 화면이 없다.</summary>
    internal static bool CanOpen(IReadOnlyDictionary<string, string> row) => row["type"] is not ("sdn" or "network");

    /// <summary>노드 하나의 게스트만.</summary>
    public static TableSpec GuestsOf(ProxmoxApiClient api, string node, Action<IReadOnlyDictionary<string, string>, object?> open)
    {
        return new TableSpec(
            async () => ToSearchRows(await api.Cluster.ResourcesAsync())
                .Where(row => row["type"] is "qemu" or "lxc" && row["node"] == node).ToList(),
            Columns.Where(column => column.Key != "node").ToList(),
            "Nh_GuestsHint", filterable: true, open: open)
        {
            IsLive = true
        };
    }

    /// <summary>서버 행에 설명·사용률(0~1)을 덧붙인 새 행을 만든다. 꺼진 게스트의 0 은 빈 막대 대신 비운다.</summary>
    internal static List<IReadOnlyDictionary<string, string>> ToSearchRows(IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
    {
        var nodes = rows.Where(row => row["type"] == "node").ToDictionary(row => row["node"]);
        return rows.Select(IReadOnlyDictionary<string, string> (row) =>
        {
            var isGuest = row["type"] is "qemu" or "lxc";
            var isOff = isGuest && !PveResource.IsOn(row.GetValueOrDefault("status")); // 일시정지한 VM 은 메모리를 쓰고 있다
            var node = isGuest && !isOff ? nodes.GetValueOrDefault(row.GetValueOrDefault("node", "")) : null;
            return new Dictionary<string, string>(row)
            {
                ["description"] = Describe(row),
                // 서버는 템플릿도 stopped 라고 한다 — 켤 수 있는 게스트로 보이지 않게
                ["status"] = row.GetValueOrDefault("template") == "1" ? "template" : row.GetValueOrDefault("status", ""),
                ["cpu"] = isOff ? string.Empty : row.GetValueOrDefault("cpu", ""),
                ["memusage"] = isOff ? string.Empty : Ratio(Number(row, "mem"), Number(row, "maxmem")),
                // VM 의 디스크 사용량은 서버가 모른다(늘 0)
                ["diskusage"] = isOff || row["type"] == "qemu" ? string.Empty : Ratio(Number(row, "disk"), Number(row, "maxdisk")),
                ["nodecpu"] = Ratio(Number(row, "cpu") * Number(row, "maxcpu"), Number(node, "maxcpu")),
                ["nodemem"] = Ratio(Number(row, "memhost") ?? Number(row, "mem"), Number(node, "maxmem"))
            };
        }).ToList();
    }

    /// <summary>게스트는 이름, 저장소·SDN 은 "이름 (노드)", 풀·노드는 그 이름.</summary>
    private static string Describe(IReadOnlyDictionary<string, string> row)
    {
        string Value(string key) => row.TryGetValue(key, out var v) ? v : string.Empty;
        var node = Value("node");
        return Value("type") switch
        {
            "qemu" or "lxc" => Value("name"),
            "storage" => WithNode(Value("storage"), node),
            "sdn" or "network" => WithNode(ClusterTabs.SdnName(row), node), // PVE 9 는 SDN 영역이 type=network
            "pool" => Value("pool"),
            _ => node
        };
    }

    private static string WithNode(string name, string node)
    {
        return string.IsNullOrEmpty(node) ? name : $"{name} ({node})";
    }

    private static double? Number(IReadOnlyDictionary<string, string>? row, string key)
    {
        return double.TryParse(row?.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    private static string Ratio(double? used, double? max)
    {
        return max > 0 && used is not null ? (used / max).Value.ToString("R", CultureInfo.InvariantCulture) : string.Empty;
    }
}
