using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Core.Api;

public sealed partial class ProxmoxApiClient
{
    /// <summary>게스트 IP 주소 — 알 수 없으면(에이전트 없음·옛 PVE) 빈 목록.</summary>
    public async Task<IReadOnlyList<string>> GetGuestAddressesAsync(string node, ResourceKind kind, int vmid,
        CancellationToken ct = default)
    {
        try
        {
            return (await GetGuestNetworkAsync(node, kind, vmid, ct).ConfigureAwait(false)).Addresses;
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or NotSupportedException
                                       or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>
    ///     게스트의 네트워크 카드와 IP — VM 은 게스트 에이전트, CT 는 서버(8.1+)에 묻는다. 서버가 거절하면 까닭을 가려 담고,
    ///     통신 실패는 그대로 던진다.
    /// </summary>
    public async Task<GuestNetwork> GetGuestNetworkAsync(string node, ResourceKind kind, int vmid, CancellationToken ct = default)
    {
        try
        {
            return new GuestNetwork(kind == ResourceKind.Qemu
                ? await Guests.AgentInterfacesAsync(node, vmid, ct).ConfigureAwait(false)
                : await Guests.CtInterfacesAsync(node, vmid, ct).ConfigureAwait(false));
        }
        catch (ProxmoxApiException ex) when (kind == ResourceKind.Qemu && ex.StatusCode == 500)
        {
            var config = await GetGuestPendingAsync(node, kind, vmid, ct).ConfigureAwait(false);
            var reason = !IsAgentOn(config.Current)
                ? IsAgentOn(config.Effective) ? NoAddressReason.AgentPending : NoAddressReason.AgentOff
                : IsSilent(ex.Message) ? NoAddressReason.AgentSilent
                : NoAddressReason.Refused; // 막아 둔 명령 등은 서버의 말을 그대로 보인다
            return new GuestNetwork([], reason, ex.Message);
        }
        catch (ProxmoxApiException ex) when (ex.StatusCode != 0) // 0 은 통신 실패
        {
            return new GuestNetwork([], NoAddressReason.Refused, ex.Message);
        }

        static bool IsAgentOn(IReadOnlyDictionary<string, string> config) =>
            PropertyString.Parse(config.GetValueOrDefault("agent"), "enabled").IsOn("enabled");

        static bool IsSilent(string message) =>
            message.Contains("agent is not running", StringComparison.OrdinalIgnoreCase)
            || message.Contains("timeout", StringComparison.OrdinalIgnoreCase);
    }
}
