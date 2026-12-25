using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>SDN 부가 설정 — 라우팅 컨트롤러(EVPN·BGP·IS-IS), IP 관리(IPAM), DNS 연동.</summary>
internal static class SdnExtras
{
    private static readonly NumberRange Asn = new(0, uint.MaxValue);

    private static readonly IReadOnlyList<TableColumn> ControllerColumns =
    [
        new() { Key = "controller", HeaderKey = "Table_Name", Width = 140 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 70, Format = SdnTypes.Name },
        new() { Key = "asn", HeaderKey = "DcSdn_Asn", Width = 90, MobileText = CardText.Named("asn", "DcSdn_Asn") },
        new() { Key = "peers", HeaderKey = "DcSdn_Peers", Width = 0 },
        new() { Key = "node", HeaderKey = "Table_Node", Width = 100 },
        ..SdnPending.StateColumns
    ];

    private static readonly IReadOnlyList<TableColumn> IpamColumns =
    [
        new() { Key = "ipam", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 90, Format = SdnTypes.Name },
        new() { Key = "url", HeaderKey = "StorageDownload_Url", Width = 0 }
    ];

    private static readonly IReadOnlyList<TableColumn> DnsColumns =
    [
        new() { Key = "dns", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 90, Format = SdnTypes.Name },
        new() { Key = "url", HeaderKey = "StorageDownload_Url", Width = 0 },
        new() { Key = "ttl", HeaderKey = "DcSdn_Ttl", Width = 70 }
    ];

    public static TableSpec Controllers(ProxmoxApiClient api, string? lacking)
    {
        IReadOnlyList<TableAction> actions =
        [
            Add(api, "controllers", "controller", "DcSdn_AddController", ["evpn", "bgp", "isis"],
                (type, c) => ControllerFieldsAsync(api, type, c), "DcSdn_AddControllerType"),
            Edit(api, "controllers", "controller", (type, c) => ControllerFieldsAsync(api, type, c)),
            Delete(api, "controllers", "controller")
        ];
        return new TableSpec(() => SdnPending.RowsAsync(api.Sdn.ListAsync("controllers", pending: true)), ControllerColumns,
            "DcSdn_ControllersHint", SdnPending.Editable(actions.Needing(lacking))) { Banner = SdnPending.Banner(api, lacking) };
    }

    public static TableSpec Ipams(ProxmoxApiClient api, string? lacking)
    {
        IReadOnlyList<TableAction> actions =
        [
            Add(api, "ipams", "ipam", "DcSdn_AddIpam", ["netbox", "phpipam"], (type, c) => Task.FromResult(IpamFields(type, c))),
            Edit(api, "ipams", "ipam", (type, c) => Task.FromResult(IpamFields(type, c))) with
            {
                AppliesTo = row => Value(row, "type") != "pve", BlockedKey = "Sec_IpamBuiltIn"
            },
            Delete(api, "ipams", "ipam")
        ];
        return new TableSpec(() => api.Sdn.ListAsync("ipams"), IpamColumns, "DcSdn_IpamHint",
            [..actions.Needing(lacking), SdnPending.IpamStatus(api, lacking)]);
    }

    public static TableSpec Dns(ProxmoxApiClient api, string? lacking)
    {
        IReadOnlyList<TableAction> actions =
        [
            Add(api, "dns", "dns", "DcSdn_AddDns", ["powerdns"], (_, c) => Task.FromResult(DnsFields(c))),
            Edit(api, "dns", "dns", (_, c) => Task.FromResult(DnsFields(c))),
            Delete(api, "dns", "dns")
        ];
        return new TableSpec(() => api.Sdn.ListAsync("dns"), DnsColumns, "DcSdn_DnsHint", actions.Needing(lacking));
    }

    /// <summary>추가 — 유형이 여럿이면 먼저 고른다. 칸은 수정과 같고(설정 없이), 이름을 함께 받는다.</summary>
    private static TableAction Add(ProxmoxApiClient api, string collection, string idKey, string titleKey, string[] types,
        Func<string, IReadOnlyDictionary<string, string>?, Task<List<FormField>>> fields, string? typeTitleKey = null)
    {
        return new TableAction
        {
            LabelKey = "Action_Add", IconKey = "IconPlus",
            Run = async (_, owner) =>
            {
                var type = types[0];
                if (types.Length > 1)
                {
                    var picked = await AppUi.FormAsync(owner, UiText.T(titleKey),
                    [
                        new FormField { Key = "type", LabelKey = "Table_Type", Kind = FormFieldKind.Choice, Initial = type, Choices = SdnTypes.Choices(types) }
                    ]);
                    if (picked is null) return null;
                    type = picked["type"];
                }

                return await SubmitAsync(owner, UiText.T(typeTitleKey ?? titleKey, SdnTypes.Name(type)),
                    [new FormField { Key = idKey, LabelKey = "Table_Name", Required = true }, ..await fields(type, null)], values =>
                    {
                        var form = NonEmpty(values);
                        form["type"] = type;
                        return api.Sdn.CreateAsync(collection, form);
                    }, "DcSdn_Added", titleIsKey: false, target: api.Sdn.Feature(nameof(SdnApi.CreateAsync)));
            }
        };
    }

    private static TableAction Delete(ProxmoxApiClient api, string collection, string idKey)
    {
        return DeleteAction(row => UiText.T("DcSdn_DeleteConfirm", row[idKey]),
            row => api.Sdn.DeleteAsync(collection, row[idKey]), "DcSdn_Deleted");
    }

    /// <summary>
    ///     수정 — 서버 설정을 읽어 유형별 칸을 채운다(이름·유형은 바꿀 수 없다). 비밀(토큰·키)은 비우면 그대로 둔다.
    /// </summary>
    private static TableAction Edit(ProxmoxApiClient api, string collection, string idKey,
        Func<string, IReadOnlyDictionary<string, string>?, Task<List<FormField>>> fields)
    {
        return new TableAction
        {
            LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
            Run = async (row, owner) =>
            {
                var id = row![idKey];
                var config = await api.Sdn.GetAsync(collection, id);
                var shown = await fields(config.TryGetValue("type", out var t) ? t : string.Empty, config);
                return await SubmitAsync(owner, UiText.T("DcSdn_EditTitle", row[idKey]), shown,
                    values => api.Sdn.UpdateAsync(collection, id, SdnActions.Edited(shown, values, config), DigestGuard.Of(config)),
                    "DcSdn_Updated", titleIsKey: false, target: api.Sdn.Feature(nameof(SdnApi.UpdateAsync)));
            }
        };
    }

    private static string C(IReadOnlyDictionary<string, string>? config, string key)
    {
        return config?.GetValueOrDefault(key) ?? string.Empty;
    }

    /// <summary>비밀 값(토큰·키) — 만들 때는 꼭 적고, 고칠 때 비우면 그대로 둔다.</summary>
    private static FormField Secret(string key, string labelKey, bool isCreate) => new()
    {
        Key = key, LabelKey = labelKey, Kind = FormFieldKind.Password, Required = isCreate, Hint = isCreate ? null : UiText.T("StorageHint_KeepSecret")
    };

    private static async Task<List<FormField>> ControllerFieldsAsync(ProxmoxApiClient api, string type, IReadOnlyDictionary<string, string>? c)
    {
        async Task<FormField> NodeAsync() => new()
        {
            Key = "node", LabelKey = "Table_Node", Kind = FormFieldKind.Choice, Required = true, Initial = C(c, "node"),
            Choices = (await api.GetNodesAsync()).Select(n => (n.Node, n.Node)).ToList()
        };

        return type switch
        {
            "evpn" =>
            [
                new FormField { Key = "asn", LabelKey = "DcSdn_Asn", Required = true, Initial = c is null ? "65000" : C(c, "asn"),
                    Number = Asn },
                ..await SdnActions.UnderlayFieldsAsync(api, C(c, "peers"), C(c, "fabric"))
            ],
            "bgp" =>
            [
                await NodeAsync(),
                new FormField { Key = "asn", LabelKey = "DcSdn_Asn", Required = true, Initial = C(c, "asn"),
                    Number = Asn },
                new FormField { Key = "peers", LabelKey = "DcSdn_Peers", Required = true, Initial = C(c, "peers") },
                new FormField { Key = "ebgp", LabelKey = "DcSdn_Ebgp", Kind = FormFieldKind.Bool,
                    Initial = C(c, "ebgp") is "1" ? "1" : "0" },
                new FormField { Key = "loopback", LabelKey = "DcSdn_Loopback", Initial = C(c, "loopback"),
                    Advanced = true },
                new FormField { Key = "ebgp-multihop", LabelKey = "DcSdn_EbgpMultihop",
                    Initial = C(c, "ebgp-multihop"), Advanced = true, Number = new NumberRange(1, 255) },
                new FormField { Key = "bgp-multipath-as-path-relax", LabelKey = "DcSdn_MultipathRelax",
                    Kind = FormFieldKind.Bool, Initial = C(c, "bgp-multipath-as-path-relax") is "1" ? "1" : "0",
                    Advanced = true }
            ],
            _ =>
            [
                await NodeAsync(),
                new FormField { Key = "isis-domain", LabelKey = "DcSdn_IsisDomain", Required = true,
                    Initial = C(c, "isis-domain") },
                new FormField { Key = "isis-net", LabelKey = "DcSdn_IsisNet", Required = true,
                    Initial = C(c, "isis-net") },
                new FormField { Key = "isis-ifaces", LabelKey = "DcSdn_IsisIfaces", Required = true,
                    Initial = C(c, "isis-ifaces") },
                new FormField { Key = "loopback", LabelKey = "DcSdn_Loopback", Initial = C(c, "loopback"),
                    Advanced = true }
            ]
        };
    }

    private static List<FormField> IpamFields(string type, IReadOnlyDictionary<string, string>? c)
    {
        var fields = new List<FormField>
        {
            new() { Key = "url", LabelKey = "StorageDownload_Url", Required = true, Initial = C(c, "url") },
            Secret("token", "DcMetrics_Token", c is null),
            new() { Key = "fingerprint", LabelKey = "Table_Fingerprint", Initial = C(c, "fingerprint"),
                Advanced = true }
        };
        if (type == "phpipam")
            fields.Add(new FormField { Key = "section", LabelKey = "DcSdn_Section", Required = true,
                Initial = C(c, "section"), Number = new NumberRange(0) });
        return fields;
    }

    private static List<FormField> DnsFields(IReadOnlyDictionary<string, string>? c)
    {
        return
        [
            new FormField { Key = "url", LabelKey = "StorageDownload_Url", Required = true, Initial = C(c, "url") },
            Secret("key", "DcSdn_ApiKey", c is null),
            new FormField { Key = "ttl", LabelKey = "DcSdn_Ttl", Initial = C(c, "ttl"), Number = new NumberRange(0) },
            new FormField { Key = "fingerprint", LabelKey = "Table_Fingerprint", Initial = C(c, "fingerprint"),
                Advanced = true }
        ];
    }
}
