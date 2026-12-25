namespace ProxmoxClient.Presentation.Shared;

/// <summary>
///     Proxmox 고정 선택지 목록(값, 라벨). 라벨에는 리소스 키를 넣고 채울 때 번역한다 — 제품명처럼 키가 없는 라벨은 원문 그대로.
/// </summary>
public static class ChoiceLists
{
    public static readonly (string Value, string Label)[] NicModels =
    [
        ("virtio", "Choice_NicVirtio"),
        ("e1000", "Intel E1000"),
        ("e1000e", "Intel E1000E"),
        ("rtl8139", "Realtek RTL8139"),
        ("vmxnet3", "VMware vmxnet3")
    ];

    public static readonly (string Value, string Label)[] FirewallActions =
    [
        ("ACCEPT", "Choice_FwAccept"),
        ("DROP", "Choice_FwDrop"),
        ("REJECT", "Choice_FwReject")
    ];

    /// <summary>자주 쓰는 IP 프로토콜(IANA 이름) — 목록에 없는 것은 이름이나 번호로 적는다.</summary>
    public static readonly (string Value, string Label)[] FirewallProtocols =
    [
        ("tcp", ""), ("udp", ""), ("icmp", "Sec_ProtoPing4"), ("ipv6-icmp", "Sec_ProtoPing6"), ("igmp", "Sec_ProtoMulticast"),
        ("sctp", ""), ("dccp", ""), ("udplite", ""),
        ("esp", "Sec_ProtoIpsec"), ("ah", "Sec_ProtoIpsec"), ("gre", "Sec_ProtoTunnel"), ("ipip", "Sec_ProtoTunnel"),
        ("ipencap", "Sec_ProtoTunnel"), ("ipv6", "Sec_ProtoTunnel"), ("etherip", "Sec_ProtoTunnel"), ("l2tp", "Sec_ProtoTunnel"),
        ("ospf", "Sec_ProtoRouting"), ("eigrp", "Sec_ProtoRouting"), ("isis", "Sec_ProtoRouting"), ("pim", "Sec_ProtoRouting"),
        ("vrrp", "Sec_ProtoFailover")
    ];

    /// <summary>자주 쓰는 ICMP 유형(RFC 792·4443·4861).</summary>
    public static readonly (string Value, string Label)[] FirewallIcmpTypes =
    [
        ("echo-request", "Sec_IcmpPing"), ("echo-reply", "Sec_IcmpPong"), ("destination-unreachable", "Sec_IcmpUnreachable"),
        ("port-unreachable", "Sec_IcmpPort"), ("time-exceeded", "Sec_IcmpTime"), ("parameter-problem", "Sec_IcmpProblem"),
        ("redirect", "Sec_IcmpRedirect"), ("router-solicitation", "Sec_IcmpRouterAsk"), ("router-advertisement", "Sec_IcmpRouter"),
        ("fragmentation-needed", "Sec_IcmpFragment"), ("timestamp-request", "Sec_IcmpClockAsk"), ("timestamp-reply", "Sec_IcmpClock"),
        ("packet-too-big", "Sec_IcmpTooBig"), ("neighbour-solicitation", "Sec_IcmpNeighbourAsk"), ("neighbour-advertisement", "Sec_IcmpNeighbour")
    ];
}
