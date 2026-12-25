using System.Net.Http;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>패브릭 노드 — 노드마다 라우터 ID(ip·ip6)와 이웃과 잇는 인터페이스.</summary>
internal static partial class SdnFabrics
{
    private static readonly IReadOnlySet<string> NodeArrays = new HashSet<string> { "interfaces" };

    private static IReadOnlyList<TableAction> NodeActions(ProxmoxApiClient api, string fabric, string protocol)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => AddNodeAsync(api, fabric, protocol, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditNodeAsync(api, fabric, row!["node_id"], protocol, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
                Confirm = row => UiText.T("DcFabric_NodeDeleteConfirm", row!["node_id"]),
                Run = async (row, _) =>
                {
                    await api.Sdn.DeleteFabricNodeAsync(fabric, row!["node_id"]);
                    return UiText.T("DcFabric_NodeDeleted");
                }
            }
        ];
    }

    private static async Task<string?> AddNodeAsync(ProxmoxApiClient api, string fabric, string protocol,
        object? owner)
    {
        var nodes = (await api.GetNodesAsync()).Select(n => n.Node).Where(n => n.Length > 0)
            .Order(StringComparer.Ordinal).Select(n => (n, n)).ToList();
        IReadOnlyList<FormField> fields =
        [
            new FormField { Key = "node_id", LabelKey = "Table_Node", Kind = FormFieldKind.Choice, Choices = nodes,
                Initial = nodes.Count > 0 ? nodes[0].Item1 : string.Empty, Required = true },
            ..NodeFields(protocol, new Dictionary<string, string>(), PickInterface(null, new ChoiceSource("node_id", name => InterfacesAsync(api, name))))
        ];
        return await SubmitAsync(owner, "DcFabric_NodeAddTitle", fields, values =>
        {
            var pairs = NodePairs(values, protocol).Where(kv => kv.Key != "delete").ToList();
            return api.Sdn.CreateFabricNodeAsync(fabric, pairs);
        }, "DcFabric_NodeAdded", validate: values => ValidateNode(values, protocol));
    }

    private static async Task<string?> EditNodeAsync(ProxmoxApiClient api, string fabric, string nodeId,
        string protocol, object? owner)
    {
        var config = await api.Sdn.GetFabricNodeAsync(fabric, nodeId);
        var node = Value(config, "node_id");
        return await SubmitAsync(owner, UiText.T("DcFabric_NodeEditTitle", node),
            NodeFields(protocol, config, PickInterface(await InterfacesAsync(api, node), null)).ToList(),
            values => api.Sdn.UpdateFabricNodeAsync(fabric, nodeId, NodePairs(values, protocol), DigestGuard.Of(config)),
            "DcFabric_NodeUpdated", false, values => ValidateNode(values, protocol));
    }

    /// <summary>노드의 인터페이스 — 첫 항목은 '골라 주세요'. 꺼진 노드처럼 읽지 못하면 비운다(이름을 적을 수는 있다).</summary>
    private static async Task<IReadOnlyList<(string Value, string Label)>> InterfacesAsync(ProxmoxApiClient api, string node)
    {
        try
        {
            var names = (await api.Nodes.NetworkAsync(node)).Interfaces.Select(row => Value(row, "iface")).Order(StringComparer.Ordinal);
            return [("", "FormDialog_Pick"), .. names.Select(name => (name, name))];
        }
        catch (ProxmoxApiException ex)
        {
            PresentationLog.Warn($"[SDN] {node} 인터페이스 조회 실패: {ex.Message}");
            return [];
        }
    }

    private static FormField PickInterface(IReadOnlyList<(string, string)>? choices, ChoiceSource? from) =>
        LinePicker.Create("interfaces", "Dc2_FabricPick", "Dc2_FabricPickHint",
            (lines, name) => lines.Exists(line => Interface(line).Get("name") == name) ? null : $"name={name}", choices, from);

    private static IEnumerable<FormField> NodeFields(string protocol, IReadOnlyDictionary<string, string> config, FormField picker)
    {
        yield return new FormField { Key = "ip", LabelKey = "DcFabric_NodeIp", Initial = Value(config, "ip"),
            Hint = UiText.T("DcFabric_NodeIpHint") };
        if (protocol == "openfabric")
            yield return new FormField { Key = "ip6", LabelKey = "DcFabric_NodeIp6", Initial = Value(config, "ip6") };
        yield return picker;
        yield return new FormField { Key = "interfaces", LabelKey = "DcFabric_Interfaces",
            Kind = FormFieldKind.Multiline, CanLoadFile = false, Required = true,
            Initial = string.Join('\n', Lines(Value(config, "interfaces")).Select(PropertyString.FromJsonObject)),
            Hint = UiText.T(protocol == "ospf" ? "DcFabric_InterfacesHintOspf" : "DcFabric_InterfacesHint") };
    }

    /// <summary>인터페이스 줄 → "name=…[,ip=…]" (이름만 적은 줄은 name= 을 붙인다).</summary>
    internal static List<KeyValuePair<string, string>> NodePairs(IReadOnlyDictionary<string, string> values,
        string protocol)
    {
        var normalized = values.Where(kv => !kv.Key.StartsWith('_')).ToDictionary(kv => kv.Key,
            kv => kv.Key == "interfaces"
                ? string.Join('\n', Lines(kv.Value).Select(Interface))
                : kv.Value, StringComparer.Ordinal);
        return UpdatePairs(normalized, protocol, NodeArrays);
    }

    private static PropertyString Interface(string line) => PropertyString.Parse(line.Contains('=') ? line : $"name={line}");

    internal static string? ValidateNode(IReadOnlyDictionary<string, string> values, string protocol)
    {
        if (Value(values, "ip").Length == 0 && Value(values, "ip6").Length == 0)
            return UiText.T("DcFabric_NeedNodeIp");
        foreach (var line in Lines(Value(values, "interfaces")))
        {
            var p = Interface(line);
            if (p.Get("name").Length == 0) return UiText.T("DcFabric_BadInterface", line);
            if (protocol == "ospf" && p.Get("ip6").Length > 0) return UiText.T("DcFabric_BadInterface", line);
        }

        return null;
    }
}
