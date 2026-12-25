using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ProxmoxClient.Core.Models;

/// <summary>게스트의 네트워크 카드 하나 — 주소는 "192.168.0.10/24" 모양, MAC 은 대문자.</summary>
public sealed record GuestInterface(string Name, string Mac, IReadOnlyList<string> Addresses)
{
    /// <summary>접속할 수 있는 주소 — 루프백·링크 로컬은 뺀다.</summary>
    public IEnumerable<string> Reachable =>
        Addresses.Where(address => IPAddress.TryParse(address.Split('/')[0], out var ip) && IsReachable(ip));

    private static bool IsReachable(IPAddress ip) =>
        !IPAddress.IsLoopback(ip) && !ip.IsIPv6LinkLocal
                                  && !(ip.AddressFamily == AddressFamily.InterNetwork
                                       && ip.GetAddressBytes() is [169, 254, ..]);

    /// <summary>VM(에이전트)과 CT 의 답을 같은 모양으로 — 8.x 의 CT 는 주소를 inet·inet6 하나씩만 준다.</summary>
    internal static IReadOnlyList<GuestInterface> Parse(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("result", out var result)) data = result;
        return data.ValueKind != JsonValueKind.Array
            ? []
            : data.EnumerateArray().Select(nic => new GuestInterface(
                Text(nic, "name"),
                (Text(nic, "hardware-address") is { Length: > 0 } mac ? mac : Text(nic, "hwaddr")).ToUpperInvariant(),
                nic.TryGetProperty("ip-addresses", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select(ip => $"{Text(ip, "ip-address")}/{Text(ip, "prefix")}").ToList()
                    : new[] { Text(nic, "inet"), Text(nic, "inet6") }.Where(address => address.Length > 0).ToList())).ToList();

        static string Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.ToString() : string.Empty;
    }
}

/// <summary>게스트 주소를 모르는 까닭.</summary>
public enum NoAddressReason
{
    /// <summary>답은 왔지만 쓸 주소가 없다.</summary>
    NoAddress,

    /// <summary>VM 옵션에서 게스트 에이전트가 꺼져 있다.</summary>
    AgentOff,

    /// <summary>옵션은 켰지만 재부팅하지 않아 아직 적용되지 않았다.</summary>
    AgentPending,

    /// <summary>켜져 있지만 게스트 안의 에이전트가 답하지 않는다.</summary>
    AgentSilent,

    /// <summary>서버가 거절했다(권한 등).</summary>
    Refused
}

/// <summary>게스트의 네트워크 카드와 IP 주소.</summary>
/// <param name="Reason">주소가 없을 때 그 까닭.</param>
/// <param name="Error">서버가 거절한 말.</param>
public sealed record GuestNetwork(IReadOnlyList<GuestInterface> Interfaces, NoAddressReason Reason = NoAddressReason.NoAddress,
    string Error = "")
{
    /// <summary>접속할 수 있는 주소 — IPv4 를 앞에.</summary>
    public IReadOnlyList<string> Addresses { get; } = Interfaces.SelectMany(card => card.Reachable)
        .Select(address => address.Split('/')[0])
        .Distinct()
        .OrderBy(address => IPAddress.Parse(address).AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
        .ToList();
}
