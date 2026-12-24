namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>SDN 에 쓰는 유형의 이름 — 영역·컨트롤러·IPAM·DNS 의 유형과 패브릭의 프로토콜. 모르는 것은 그대로 보인다.</summary>
internal static class SdnTypes
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["simple"] = "Simple", ["vlan"] = "VLAN", ["qinq"] = "QinQ", ["vxlan"] = "VXLAN", ["evpn"] = "EVPN",
        ["bgp"] = "BGP", ["isis"] = "IS-IS",
        ["pve"] = "Proxmox VE", ["netbox"] = "NetBox", ["phpipam"] = "phpIPAM", ["powerdns"] = "PowerDNS",
        ["openfabric"] = "OpenFabric", ["ospf"] = "OSPF", ["wireguard"] = "WireGuard"
    };

    public static string Name(string type) => Names.GetValueOrDefault(type, type);

    public static IReadOnlyList<(string, string)> Choices(params string[] types) => types.Select(type => (type, Name(type))).ToList();
}
