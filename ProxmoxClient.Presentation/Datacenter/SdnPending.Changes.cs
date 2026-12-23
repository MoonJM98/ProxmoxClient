using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>SDN 목록에서 적용 전 변경을 보이는 칸과 안내.</summary>
internal static partial class SdnPending
{
    /// <summary>상태(추가됨·바뀜·삭제됨)와, 바뀐 것은 무엇이 어떻게 바뀌는지.</summary>
    public static readonly IReadOnlyList<TableColumn> StateColumns =
    [
        new() { Key = "state", HeaderKey = "Table_State", Width = 90 },
        new() { Key = "changes", HeaderKey = "Sec_SdnChanged", Width = 100, HideWhenEmpty = true, Mobile = MobileColumn.Detail }
    ];

    private static readonly Dictionary<string, string> Names = new()
    {
        ["zone"] = "DcSdn_Zone", ["bridge"] = "DcSdn_Bridge", ["nodes"] = "Table_Nodes", ["mtu"] = "NodeNetwork_Mtu",
        ["ipam"] = "DcSdn_Ipam", ["dns"] = "DcSdn_Dns", ["reversedns"] = "DcSdn_ReverseDns", ["dnszone"] = "DcSdn_DnsZone",
        ["dhcp"] = "DcSdn_AutoDhcp", ["vlan-protocol"] = "DcSdn_VlanProtocol", ["peers"] = "DcSdn_Peers",
        ["controller"] = "DcSdn_Controller", ["vrf-vxlan"] = "DcSdn_VrfVxlan", ["exitnodes"] = "DcSdn_ExitNodes",
        ["exitnodes-primary"] = "DcSdn_ExitPrimary", ["exitnodes-local-routing"] = "DcSdn_ExitLocalRouting",
        ["advertise-subnets"] = "DcSdn_AdvertiseSubnets", ["disable-arp-nd-suppression"] = "DcSdn_NoArpSuppression",
        ["mac"] = "DcSdn_VnetMac", ["rt-import"] = "DcSdn_RtImport", ["alias"] = "DcSdn_Alias", ["tag"] = "DcSdn_Tag",
        ["vlanaware"] = "NodeNetwork_VlanAware", ["isolate-ports"] = "DcSdn_IsolatePorts", ["gateway"] = "Table_Gateway",
        ["snat"] = "DcSdn_Snat", ["dhcp-range"] = "DcSdn_DhcpRange", ["dhcp-dns-server"] = "DcSdn_DhcpDns",
        ["dnszoneprefix"] = "DcSdn_DnsZonePrefix", ["asn"] = "DcSdn_Asn", ["node"] = "Table_Node", ["ebgp"] = "DcSdn_Ebgp",
        ["loopback"] = "DcSdn_Loopback", ["ebgp-multihop"] = "DcSdn_EbgpMultihop",
        ["bgp-multipath-as-path-relax"] = "DcSdn_MultipathRelax", ["isis-domain"] = "DcSdn_IsisDomain",
        ["isis-net"] = "DcSdn_IsisNet", ["isis-ifaces"] = "DcSdn_IsisIfaces", ["ip_prefix"] = "DcFabric_Ip4Prefix",
        ["ip6_prefix"] = "DcFabric_Ip6Prefix", ["area"] = "DcFabric_Area", ["hello_interval"] = "DcFabric_Hello",
        ["csnp_interval"] = "DcFabric_Csnp", ["ip"] = "DcFabric_NodeIp", ["ip6"] = "DcFabric_NodeIp6",
        ["interfaces"] = "DcFabric_Interfaces", ["fabric"] = "Sec_SdnFabric", ["action"] = "FirewallWindow_08", ["match"] = "SdnRoute_Match",
        ["set"] = "SdnRoute_Set", ["call"] = "SdnRoute_Call", ["exit-action"] = "SdnRoute_ExitAction"
    };

    private static readonly HashSet<string> Switches =
    [
        "vlanaware", "isolate-ports", "snat", "ebgp", "bgp-multipath-as-path-relax", "exitnodes-local-routing", "advertise-subnets",
        "disable-arp-nd-suppression"
    ];

    /// <summary>목록을 적용하면 될 값으로 — 바뀐 것은 옛 값과 함께 changes 칸에 적는다.</summary>
    public static async Task<IReadOnlyList<Row>> RowsAsync(Task<IReadOnlyList<Row>> list)
    {
        return (await list).Select(row =>
        {
            var (merged, changes) = PendingRow.Read(row);
            return changes.Count == 0
                ? merged
                : new Dictionary<string, string>(merged) { ["changes"] = string.Join(" · ", changes.Select(Describe)) };
        }).ToList();
    }

    /// <summary>예: MTU: 1500 → 9000.</summary>
    private static string Describe((string Key, string Old, string New) change)
    {
        string Text(string value) => Switches.Contains(change.Key) ? UiText.T(value == "1" ? "Sec_On" : "Sec_Off")
            : value.Length == 0 ? UiText.T("Sec_NoValue")
            : value;
        var name = Names.TryGetValue(change.Key, out var key) ? UiText.T(key) : change.Key;
        return $"{name}: {Text(change.Old)} → {Text(change.New)}";
    }

    /// <summary>지우고 적용하지 않은 것은 서버 설정에 이미 없다 — 고치거나 다시 지울 수 없다.</summary>
    public static IReadOnlyList<TableAction> Editable(IReadOnlyList<TableAction> actions)
    {
        return actions.Select(a => a.NeedsSelection
            ? a with { AppliesTo = row => Value(row, "state") != "deleted", BlockedKey = "Sec_SdnDeleted" }
            : a).ToList();
    }

    /// <summary>적용하지 않은 변경이 몇 개인지 알리고, 그 자리에서 미리 보고 적용하거나 되돌린다.</summary>
    /// <param name="shown">서브넷·패브릭 노드의 목록 — VNet·패브릭마다 따로 읽으므로 보고 있는 것만 센다.</param>
    public static Func<Task<TableBanner?>> Banner(ProxmoxApiClient api, bool canEdit, Func<Task<IReadOnlyList<Row>>>? shown = null)
    {
        return async () =>
        {
            var lists = new List<Task<IReadOnlyList<Row>>>(
                new[] { "zones", "vnets", "controllers" }.Select(collection => api.Sdn.ListAsync(collection, pending: true)));
            if (api.Sdn.Feature(nameof(SdnApi.ListFabricsAsync)).IsAvailable) lists.Add(api.Sdn.ListFabricsAsync(pending: true));
            if (api.SdnRouting.Feature(nameof(SdnRoutingApi.ListPrefixListsAsync)).IsAvailable)
                lists.AddRange([api.SdnRouting.ListPrefixListsAsync(), api.SdnRouting.ListRouteMapEntriesAsync()]);
            if (shown is not null) lists.Add(shown());
            var count = (await Task.WhenAll(lists)).Sum(rows => rows.Count(row => Value(row, "state").Length > 0));
            return count == 0 ? null : new TableBanner(UiText.T("Sec_SdnChanges", count), Actions: canEdit ? Actions(api) : []);
        };
    }
}
