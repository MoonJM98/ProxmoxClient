using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     SDN 적용 전 변경 — 목록은 적용하면 될 값으로 보이고(SdnPending.Changes.cs), 미리 보기(9.1+)는 노드에서 바뀔 내용을,
///     되돌리기(9.0+)는 적용하지 않은 변경을 모두 버린다. IPAM 상태(8.1+)는 PVE IPAM 이 나눠 준 주소 목록.
/// </summary>
internal static partial class SdnPending
{
    private static readonly IReadOnlyList<TableColumn> IpamColumns =
    [
        new() { Key = "vnet", HeaderKey = "DcSdn_Vnet", Width = 100, Mobile = MobileColumn.Summary },
        new() { Key = "subnet", HeaderKey = "DcSdn_Subnet", Width = 140 },
        new() { Key = "ip", HeaderKey = "Table_Address", Width = 140, Mobile = MobileColumn.Title },
        new() { Key = "mac", HeaderKey = "GuestAgent_Mac", Width = 140 },
        new() { Key = "hostname", HeaderKey = "DcSdn_Hostname", Width = 120, Mobile = MobileColumn.Summary },
        new() { Key = "vmid", HeaderKey = "Table_Guest", Width = 0, Mobile = MobileColumn.Summary }
    ];

    /// <param name="lacking">적용하고 되돌리는 데 모자란 권한 — 미리 보기는 없어도 한다.</param>
    public static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, string? lacking)
    {
        return
        [
            new TableAction
            {
                LabelKey = "NodeNetwork_Apply", IconKey = "IconCheck", Lacks = _ => lacking, Run = (_, owner) => ApplyAsync(api, owner)
            },
            new TableAction
            {
                LabelKey = "DcSdn_DryRun", IconKey = "IconSearch",
                Requires = api.Sdn.Feature(nameof(SdnApi.DryRunAsync)),
                Run = (_, owner) => Task.FromResult(AppUi.ShowView(owner, UiText.T("DcSdn_DryRun"), AppParts.Current.SdnPreview(api)))
            },
            new TableAction
            {
                LabelKey = "DcSdn_Rollback", IconKey = "IconUndo", IsDanger = true, Lacks = _ => lacking,
                Requires = api.Sdn.Feature(nameof(SdnApi.RollbackAsync)),
                Confirm = _ => UiText.T("DcSdn_RollbackConfirm"),
                Run = async (_, _) => await RunTaskAsync(api, api.Sdn.RollbackAsync(), "DcSdn_RolledBack")
            }
        ];
    }

    /// <summary>적용 — 노드에서 고쳐 두고 적용하지 않은 네트워크 설정도 함께 적용되므로, 그런 노드를 알리고 묻는다.</summary>
    private static async Task<string?> ApplyAsync(ProxmoxApiClient api, object? owner)
    {
        var title = UiText.T("NodeNetwork_Apply");
        var text = UiText.T("DcSdn_ApplyConfirm");
        var nodes = await NodesWithNetworkChangesAsync(api);
        if (nodes.Count > 0) text += "\n\n" + UiText.T("Sec_SdnPendingNodes", string.Join(", ", nodes));
        if (!await AppUi.ConfirmAsync(owner, text, title, destructive: true)) return null;

        using var flow = AppUi.BeginWrite(title, confirmed: true);
        return await RunTaskAsync(api, api.Sdn.ApplyAsync(), "DcSdn_Applied");
    }

    /// <summary>적용하지 않은 네트워크 변경이 있는 노드. 볼 권한이 없거나 3초 안에 답하지 않은 노드는 뺀다.</summary>
    private static async Task<IReadOnlyList<string>> NodesWithNetworkChangesAsync(ProxmoxApiClient api)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var found = await Task.WhenAll((await api.GetNodesAsync()).Where(n => n.IsOnline).Select(async n =>
        {
            try
            {
                return (await api.Nodes.NetworkAsync(n.Node, limit.Token)).Changes.Trim().Length > 0 ? n.Node : null;
            }
            catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or OperationCanceledException)
            {
                return null;
            }
        }));
        return found.OfType<string>().Order().ToList();
    }

    /// <summary>VNet 방화벽(8.3+) — 전달 정책과 같은 판에 들어와 그 옵션이 있는 서버에서만 보인다.</summary>
    public static TableAction VnetFirewall(ProxmoxApiClient api, string? lacking)
    {
        return new TableAction
        {
            LabelKey = "GuestTab_Firewall", IconKey = "IconShield", NeedsSelection = true,
            Requires = api.Firewall.Feature(nameof(FirewallApi.UpdateOptionsAsync), "policy_forward"),
            Run = (row, owner) => Task.FromResult(AppUi.ShowView(owner,
                UiText.T("DcSdn_VnetFirewallTitle", row!["vnet"]), AppParts.Current.VnetFirewall(api, row["vnet"], lacking)))
        };
    }

    /// <summary>IP 매핑 추가·삭제(8.1+) — VNet 의 영역은 VNet 설정에서 찾는다.</summary>
    private static IReadOnlyList<TableAction> IpMappingActions(ProxmoxApiClient api)
    {
        var feature = api.Sdn.Feature(nameof(SdnApi.CreateVnetIpAsync));
        return
        [
            new TableAction
            {
                LabelKey = "DcSdn_IpAdd", IconKey = "IconPlus", Requires = feature,
                Run = async (_, owner) =>
                {
                    var vnets = await api.Sdn.ListAsync("vnets");
                    var choices = vnets.Select(v => (Value(v, "vnet"), $"{Value(v, "vnet")} ({Value(v, "zone")})"))
                        .ToList();
                    return await SubmitAsync(owner, "DcSdn_IpAdd",
                    [
                        new FormField { Key = "vnet", LabelKey = "DcSdn_Vnet", Kind = FormFieldKind.Choice,
                            Choices = choices, Required = true },
                        new FormField { Key = "ip", LabelKey = "Table_Address", Required = true, Trim = true },
                        new FormField { Key = "mac", LabelKey = "GuestAgent_Mac", Trim = true }
                    ], async values =>
                    {
                        var zone = vnets.Where(v => Value(v, "vnet") == values["vnet"]).Select(v => Value(v, "zone"))
                            .FirstOrDefault() ?? string.Empty;
                        if (zone.Length == 0) throw new InvalidOperationException(UiText.T("DcSdn_IpNoZone"));
                        await api.Sdn.CreateVnetIpAsync(values["vnet"], zone, values["ip"], values["mac"]);
                        return string.Empty;
                    }, "DcSdn_IpAdded");
                }
            },
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true, Requires = feature,
                AppliesTo = row => Value(row, "vnet").Length > 0, BlockedKey = "DcSdn_IpNoVnet",
                Confirm = row => UiText.T("DcSdn_IpDeleteConfirm", Value(row!, "ip")),
                Run = async (row, _) =>
                {
                    var vnet = Value(row!, "vnet");
                    var zone = Value(row!, "zone");
                    if (zone.Length == 0)
                        zone = (await api.Sdn.ListAsync("vnets")).Where(v => Value(v, "vnet") == vnet)
                            .Select(v => Value(v, "zone")).FirstOrDefault() ?? string.Empty;
                    if (zone.Length == 0) return UiText.T("DcSdn_IpNoZone");
                    await api.Sdn.DeleteVnetIpAsync(vnet, zone, Value(row!, "ip"), Value(row!, "mac"));
                    return UiText.T("DcSdn_IpDeleted");
                }
            }
        ];
    }

    public static TableAction IpamStatus(ProxmoxApiClient api, string? lacking)
    {
        return new TableAction
        {
            LabelKey = "DcSdn_IpamStatus", IconKey = "IconList", NeedsSelection = true,
            Requires = api.Sdn.Feature(nameof(SdnApi.IpamStatusAsync)),
            AppliesTo = row => Value(row, "type") is "" or "pve", BlockedKey = "DcSdn_IpamStatusPveOnly",
            Run = (row, owner) =>
            {
                var ipam = row!["ipam"];
                return Task.FromResult(AppUi.ShowView(owner, UiText.T("DcSdn_IpamStatusTitle", ipam),
                    new TableSpec(() => api.Sdn.IpamStatusAsync(ipam), IpamColumns, "DcSdn_IpamStatusHint",
                        IpMappingActions(api).Needing(lacking))));
            }
        };
    }
}
