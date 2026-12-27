using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>게스트의 IP 를 보이는 말과 네트워크 카드 표 — PC 상세·게스트 요약·휴대폰이 함께 쓴다.</summary>
internal static class GuestNetworkView
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 90 },
        new() { Key = "mac", HeaderKey = "GuestAgent_Mac", Width = 150 },
        new() { Key = "ipv4", HeaderKey = "GuestAgent_Ipv4", Width = 160, Full = card => Lines(card["ipv4"]) },
        new() { Key = "ipv6", HeaderKey = "GuestAgent_Ipv6", Width = 0, Full = card => Lines(card["ipv6"]) }
    ];

    /// <summary>복사해 하나씩 쓰기 좋게 주소마다 한 줄.</summary>
    internal static string Lines(string addresses) => addresses.Replace(", ", "\n");

    /// <summary>주소를 모르는 까닭을 두어 낱말로.</summary>
    public static string Short(GuestNetwork network) => UiText.T(network.Reason switch
    {
        NoAddressReason.AgentOff => "Gs_AgentOff",
        NoAddressReason.AgentPending => "Gs_AgentPending",
        NoAddressReason.AgentSilent => "Gs_AgentSilent",
        NoAddressReason.Refused => "Gs_NetworkRefused",
        _ => "Gs_NoAddress"
    });

    /// <summary>까닭과 할 일 — 서버가 거절했으면 서버의 말 그대로.</summary>
    public static string Hint(GuestNetwork network) => network.Reason switch
    {
        NoAddressReason.AgentOff => UiText.T("Gs_AgentOffHint"),
        NoAddressReason.AgentPending => UiText.T("Gs_AgentPendingHint"),
        NoAddressReason.AgentSilent => UiText.T("Gs_AgentSilentHint"),
        NoAddressReason.Refused => network.Error,
        _ => UiText.T("Guest_AddressesNone")
    };

    /// <summary>카드마다 이름·MAC·주소를 창으로 연다.</summary>
    public static string? Show(ProxmoxApiClient api, PveResource guest, object? owner)
    {
        var isCt = guest.Kind == ResourceKind.Lxc;
        return AppUi.ShowView(owner, UiText.T("Gs_NetworkTitle", $"{guest.VmId} {guest.Name}"),
            new TableSpec(async () =>
            {
                var network = await api.GetGuestNetworkAsync(guest.Node, guest.Kind, guest.VmId);
                if (network.Interfaces.Count == 0) throw new ProxmoxApiException(Hint(network));

                return network.Interfaces.Select(card => new Dictionary<string, string>
                {
                    ["name"] = card.Name, ["mac"] = card.Mac,
                    ["ipv4"] = string.Join(", ", card.Addresses.Where(a => !a.Contains(':'))),
                    ["ipv6"] = string.Join(", ", card.Addresses.Where(a => a.Contains(':')))
                }).ToList();
            }, Columns, isCt ? "GuestAgent_CtNetworkHint" : "GuestAgent_DetailsHint"));
    }
}
