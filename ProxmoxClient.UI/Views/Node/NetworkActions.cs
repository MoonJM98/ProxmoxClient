using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Node;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>노드 네트워크 편집 — 고친 것은 대기 설정에만 적히고, 표 위의 안내에서 적용하거나 취소한다(<see cref="NetworkChanges" />).</summary>
internal static class NetworkActions
{
    private static readonly IReadOnlyList<(string, string)> BondModes =
    [
        ("active-backup", "active-backup"), ("balance-rr", "balance-rr"), ("balance-xor", "balance-xor"),
        ("broadcast", "broadcast"), ("802.3ad", "802.3ad (LACP)"), ("balance-tlb", "balance-tlb"),
        ("balance-alb", "balance-alb")
    ];

    private static readonly IReadOnlyList<(string, string)> HashPolicies =
        [("", "Lk_NetHashDefault"), ("layer2", "Lk_NetHash2"), ("layer2+3", "Lk_NetHash23"), ("layer3+4", "Lk_NetHash34")];

    public static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, string node)
    {
        return
        [
            new TableAction
            {
                LabelKey = "NodeNetwork_AddBridge", IconKey = "IconPlus",
                Run = (_, owner) => EditAsync(api, node, null, "bridge", null, owner)
            },
            new TableAction
            {
                LabelKey = "NodeNetwork_AddBond", IconKey = "IconPlus",
                Run = (_, owner) => EditAsync(api, node, null, "bond", null, owner)
            },
            new TableAction
            {
                LabelKey = "NodeNetwork_AddVlan", IconKey = "IconPlus",
                Run = (_, owner) => EditAsync(api, node, null, "vlan", null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = async (row, owner) =>
                {
                    // 모든 칸을 보내는데 서버에 digest 가 없다 — 표를 읽은 뒤 다른 사람이 고친 것을 되돌리지 않게 다시 읽는다
                    var current = await api.Nodes.InterfaceAsync(node, row!["iface"]);
                    return await EditAsync(api, node, row["iface"], Value(current, "type"), current, owner);
                }
            },
            DeleteAction(row => Loc.T("NodeNetwork_DeleteConfirm", row["iface"], node),
                row => api.Nodes.DeleteInterfaceAsync(node, row["iface"]), "NodeNetwork_Deleted")
        ];
    }

    /// <summary>name 과 row 가 null 이면 새 인터페이스. 유형마다 필요한 칸만 보인다.</summary>
    private static async Task<string?> EditAsync(ProxmoxApiClient api, string node, string? name, string type,
        IReadOnlyDictionary<string, string>? row, object? owner)
    {
        string Initial(string key, string fallback = "") => row is null ? fallback : Value(row, key);

        var devices = (await api.Nodes.NetworkAsync(node)).Interfaces;
        var free = string.Join(' ', NetworkForm.Free(devices));
        var freeHint = free.Length > 0 ? Loc.T("Lk_NetFree", free) : null;
        var fields = new List<FormField>();
        if (row is null)
            fields.Add(new FormField
            {
                Key = "iface", LabelKey = "Table_Name", Required = true,
                Initial = NetworkForm.NextName(type, devices), Check = text => NetworkForm.NameProblem(type, text, devices),
                Hint = type == "vlan" ? Loc.T("NodeNetwork_VlanNameHint") : null
            });

        fields.Add(new FormField { Key = "cidr", LabelKey = "Table_Cidr", Initial = Initial("cidr") });
        fields.Add(new FormField { Key = "gateway", LabelKey = "Table_Gateway", Initial = Initial("gateway") });
        fields.Add(new FormField { Key = "cidr6", LabelKey = "NodeNetwork_Cidr6", Initial = Initial("cidr6") });
        fields.Add(new FormField { Key = "gateway6", LabelKey = "NodeNetwork_Gateway6", Initial = Initial("gateway6") });

        if (type == "bridge")
        {
            fields.Add(new FormField
            {
                Key = "bridge_ports", LabelKey = "NodeNetwork_BridgePorts", Initial = Initial("bridge_ports"), Hint = freeHint
            });
            fields.Add(new FormField
            {
                Key = "bridge_vlan_aware", LabelKey = "NodeNetwork_VlanAware", Kind = FormFieldKind.Bool,
                Initial = Initial("bridge_vlan_aware", "0")
            });
            fields.Add(new FormField
            {
                Key = "bridge_vids", LabelKey = "Lk_NetVids", Hint = Loc.T("Lk_NetVidsHint"), Placeholder = NetworkForm.AllVlans,
                Initial = Initial("bridge_vids") is NetworkForm.AllVlans ? "" : Initial("bridge_vids"), Check = NetworkForm.VlansProblem,
                VisibleWhen = values => values["bridge_vlan_aware"] == "1"
            });
        }
        else if (type == "vlan")
        {
            // 서버가 이름에서 정하는 값은 적어도 버려진다
            fields.Add(new FormField
            {
                Key = "vlan-raw-device", LabelKey = "NodeNetwork_VlanRawDevice", Initial = Initial("vlan-raw-device"), Required = true,
                VisibleWhen = values => NetworkForm.NeedsVlanDevice(name ?? values["iface"])
            });
            fields.Add(new FormField
            {
                Key = "vlan-id", LabelKey = "NodeNetwork_VlanId", Initial = Initial("vlan-id"), Number = NumberRange.Vlan, Required = true,
                VisibleWhen = values => NetworkForm.NeedsVlanId(name ?? values["iface"])
            });
        }
        else if (type == "bond")
        {
            fields.Add(new FormField { Key = "slaves", LabelKey = "NodeNetwork_Slaves", Initial = Initial("slaves"), Hint = freeHint });
            fields.Add(new FormField
            {
                Key = "bond_mode", LabelKey = "NodeNetwork_BondMode", Kind = FormFieldKind.Choice, Choices = BondModes,
                Initial = Initial("bond_mode", "active-backup")
            });
            fields.Add(new FormField
            {
                Key = "bond-primary", LabelKey = "Lk_NetPrimary", Hint = Loc.T("Lk_NetPrimaryHint"), Initial = Initial("bond-primary"),
                Suggest = values => Task.FromResult<IReadOnlyList<(string, string)>>([.. NetworkForm.List(values["slaves"]).Select(slave => (slave, ""))]),
                VisibleWhen = values => values["bond_mode"] == "active-backup"
            });
            fields.Add(new FormField
            {
                Key = "bond_xmit_hash_policy", LabelKey = "Lk_NetHash", Hint = Loc.T("Lk_NetHashHint"), Kind = FormFieldKind.Choice,
                Choices = HashPolicies, Initial = Initial("bond_xmit_hash_policy"),
                VisibleWhen = values => values["bond_mode"] is "balance-xor" or "802.3ad"
            });
        }

        fields.Add(new FormField { Key = "mtu", LabelKey = "NodeNetwork_Mtu", Initial = Initial("mtu"), Number = new NumberRange(1280, 65520) });
        fields.Add(new FormField { Key = "comments", LabelKey = "Table_Comment", Initial = Initial("comments") });
        fields.Add(new FormField
        {
            Key = "autostart", LabelKey = "Table_Autostart", Kind = FormFieldKind.Bool,
            Initial = Initial("autostart", "1")
        });

        var title = name is null
            ? Loc.T(type switch { "bond" => "NodeNetwork_AddBond", "vlan" => "NodeNetwork_AddVlan", _ => "NodeNetwork_AddBridge" })
            : Loc.T("NodeNetwork_EditTitle", name);

        return await SubmitAsync(owner, title, fields, input =>
        {
            var values = input.ToDictionary(kv => kv.Key, kv => kv switch
            {
                // 서버는 이 값이 오기만 하면(0 이어도) VLAN 인식을 켠다 — 끈 것은 빈 값으로 두어 빼거나 지운다
                { Key: "bridge_vlan_aware", Value: "0" } => "",
                { Key: "bridge_vids" } => string.Join(' ', NetworkForm.List(kv.Value)), // 설정 파일에 적은 대로 들어간다
                _ => kv.Value
            });
            var form = name is null ? NonEmpty(values) : UpdateForm(values);
            form["type"] = type;
            return name is null
                ? api.Nodes.CreateInterfaceAsync(node, form)
                : api.Nodes.UpdateInterfaceAsync(node, name, form);
        }, name is null ? "NodeNetwork_Added" : "NodeNetwork_Updated", titleIsKey: false, validate: Validate,
            target: api.Nodes.Feature(nameof(NodesApi.UpdateInterfaceAsync)));
    }

    /// <summary>주소 칸(IPv4·IPv6 CIDR·게이트웨이)을 미리 검사한다.</summary>
    internal static string? Validate(IReadOnlyDictionary<string, string> values)
    {
        string V(string key) => values.TryGetValue(key, out var v) ? v.Trim() : string.Empty;
        if (V("cidr").Length > 0 && !GuestInputChecks.IsCidr(V("cidr"), AddressFamily.InterNetwork))
            return Loc.T("NodeNetwork_BadCidr", V("cidr"));
        if (V("cidr6").Length > 0 && !GuestInputChecks.IsCidr(V("cidr6"), AddressFamily.InterNetworkV6))
            return Loc.T("NodeNetwork_BadCidr", V("cidr6"));
        if (V("gateway").Length > 0
            && !(IPAddress.TryParse(V("gateway"), out var gw) && gw.AddressFamily == AddressFamily.InterNetwork))
            return Loc.T("NodeNetwork_BadGateway", V("gateway"));
        if (V("gateway6").Length > 0
            && !(IPAddress.TryParse(V("gateway6"), out var gw6) && gw6.AddressFamily == AddressFamily.InterNetworkV6))
            return Loc.T("NodeNetwork_BadGateway", V("gateway6"));
        if (V("bond-primary").Length > 0 && !NetworkForm.List(V("slaves")).Contains(V("bond-primary")))
            return Loc.T("Lk_NetPrimaryBad", V("bond-primary"));
        return null;
    }
}
