using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드 네트워크 장치의 표 — 유형마다 다른 필드(포트와 슬레이브, IPv4 와 IPv6 …)를 한 열로 모아 보인다.</summary>
internal static class NetworkInterfaces
{
    /// <summary>묶은 장치들이 든 필드 — 유형마다 다르다.</summary>
    public static readonly string[] PortKeys = ["bridge_ports", "slaves", "ovs_ports", "ovs_bonds"];

    public static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "iface", HeaderKey = "Table_Name", Width = 90 },
        new() { Key = "_type", HeaderKey = "Table_Type", Width = 60, Mobile = MobileColumn.Summary },
        new() { Key = "active", HeaderKey = "Table_Active", Width = 60, Format = TableFormats.Flag, Mobile = MobileColumn.Status },
        new() { Key = "autostart", HeaderKey = "Table_Autostart", Width = 70, Format = TableFormats.Flag },
        new()
        {
            Key = "_address", HeaderKey = "Nh_Address", Width = 60, HideWhenEmpty = true, Mobile = MobileColumn.Summary,
            MobileText = row => row["_address"].Replace("\n", " · ")
        },
        new() { Key = "_gateway", HeaderKey = "Table_Gateway", Width = 60, HideWhenEmpty = true },
        new() { Key = "_ports", HeaderKey = "Table_Ports", Width = 60, HideWhenEmpty = true, Mobile = MobileColumn.Summary,
            MobileText = CardText.Named("_ports", "Table_Ports") },
        new() { Key = "_vlan", HeaderKey = "Nh_Vlan", Width = 60, HideWhenEmpty = true },
        new() { Key = "mtu", HeaderKey = "NodeNetwork_Mtu", Width = 60, HideWhenEmpty = true },
        new() { Key = "comments", HeaderKey = "Table_Comment", Width = 0, Format = text => text.Trim() }
    ];

    public static Row ToRow(Row device)
    {
        var mode = Value(device, "bond_mode");
        return new Dictionary<string, string>(device)
        {
            ["_type"] = TypeName(Value(device, "type")) + (mode.Length > 0 ? $" · {mode}" : string.Empty),
            ["_address"] = Lines(Address(string.Empty), Address("6")),
            ["_gateway"] = Lines(Value(device, "gateway"), Value(device, "gateway6")),
            ["_ports"] = PortKeys.Select(key => Value(device, key)).FirstOrDefault(ports => ports.Length > 0, ""),
            ["_vlan"] = Vlan(device)
        };

        // 앞 길이(/24)를 따로 주는 서버도 있다
        string Address(string family) => Value(device, "cidr" + family) is { Length: > 0 } cidr
            ? cidr
            : $"{Value(device, "address" + family)}/{Value(device, "netmask" + family)}".Trim('/');

        static string Lines(params string[] values) => string.Join('\n', values.Where(value => value.Length > 0));
    }

    /// <summary>VLAN 장치는 "40 · vmbr0", VLAN 을 아는 브리지는 "인식"(나르는 번호를 좁혔으면 그 번호도).</summary>
    private static string Vlan(Row device)
    {
        var ids = Value(device, "bridge_vids");
        var parts = Value(device, "bridge_vlan_aware") == "1"
            ? new[] { UiText.T("Nh_VlanAware"), ids == "2-4094" ? string.Empty : ids }
            : [Value(device, "vlan-id"), Value(device, "vlan-raw-device"), Value(device, "ovs_tag")];
        return string.Join(" · ", parts.Where(part => part.Length > 0));
    }

    private static string TypeName(string type)
    {
        return type switch
        {
            "eth" => UiText.T("Nh_IfaceEth"),
            "bridge" => UiText.T("Nh_IfaceBridge"),
            "bond" => UiText.T("Nh_IfaceBond"),
            "vlan" => UiText.T("Nh_Vlan"),
            "OVSBridge" => UiText.T("Nh_IfaceOvs", UiText.T("Nh_IfaceBridge")),
            "OVSBond" => UiText.T("Nh_IfaceOvs", UiText.T("Nh_IfaceBond")),
            "OVSPort" => UiText.T("Nh_IfaceOvs", UiText.T("Nh_IfacePort")),
            "OVSIntPort" => UiText.T("Nh_IfaceOvs", UiText.T("Nh_IfaceIntPort")),
            _ => type
        };
    }
}
