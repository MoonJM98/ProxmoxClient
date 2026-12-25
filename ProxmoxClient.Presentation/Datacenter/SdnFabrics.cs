using System.Net.Http;
using System.Text.RegularExpressions;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     SDN 패브릭(PVE 9) — cluster/sdn/fabrics/fabric·node. OpenFabric·OSPF 를 만들고 고친다.
///     그 밖의 프로토콜(WireGuard 등)은 목록·삭제만 한다(칸 형식을 모르는 설정을 보내지 않게).
///     노드 인터페이스는 한 줄에 하나 "name=ens19[,ip=10.0.0.1/31]" 로 적고, 배열로 키를 반복해 보낸다.
/// </summary>
internal static partial class SdnFabrics
{

    internal static readonly IReadOnlyList<TableColumn> FabricColumns =
    [
        new() { Key = "id", HeaderKey = "Table_Id", Width = 110 },
        new() { Key = "protocol", HeaderKey = "DcFabric_Protocol", Width = 110, Format = SdnTypes.Name },
        new() { Key = "ip_prefix", HeaderKey = "DcFabric_Ip4Prefix", Width = 150 },
        new() { Key = "ip6_prefix", HeaderKey = "DcFabric_Ip6Prefix", Width = 170 },
        new() { Key = "area", HeaderKey = "DcFabric_Area", Width = 0 },
        ..SdnPending.StateColumns
    ];

    private static readonly IReadOnlyList<TableColumn> NodeColumns =
    [
        new() { Key = "node_id", HeaderKey = "Table_Node", Width = 110 },
        new() { Key = "ip", HeaderKey = "DcFabric_NodeIp", Width = 130 },
        new() { Key = "ip6", HeaderKey = "DcFabric_NodeIp6", Width = 170 },
        new() { Key = "interfaces", HeaderKey = "DcFabric_Interfaces", Width = 0 },
        ..SdnPending.StateColumns
    ];

    internal static bool IsSupported(string protocol)
    {
        return protocol is "openfabric" or "ospf";
    }

    /// <summary>패브릭은 SDN.Allocate, 그 안의 노드는 노드의 Sys.Modify 까지 있어야 고친다.</summary>
    public static IReadOnlyList<TableAction> Fabrics(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var lacking = permissions.Missing("SDN.Allocate");
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => lacking, Run = (_, owner) => AddAsync(api, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = _ => lacking,
                Run = (row, owner) => EditAsync(api, row!, owner)
            },
            new TableAction
            {
                LabelKey = "DcFabric_Nodes", IconKey = "IconServer", NeedsSelection = true,
                Run = (row, owner) =>
                {
                    var id = row!["id"];
                    Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> Load() => api.Sdn.ListFabricNodesAsync(id, pending: true);
                    return Task.FromResult(AppUi.ShowView(owner, UiText.T("DcFabric_NodesTitle", id),
                        new TableSpec(() => SdnPending.RowsAsync(Load()), NodeColumns, "DcFabric_NodesHint",
                            IsSupported(Value(row, "protocol"))
                                ? SdnPending.Editable(NodeActions(api, id, row["protocol"]).Needing(permissions.MissingOf("SDN.Allocate", "Sys.Modify")))
                                : null)
                        {
                            Banner = SdnPending.Banner(api, lacking, Load)
                        }));
                }
            },
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true, Lacks = _ => lacking,
                Confirm = row => UiText.T("DcFabric_DeleteConfirm", row!["id"]),
                Run = async (row, _) =>
                {
                    await api.Sdn.DeleteFabricAsync(row!["id"]);
                    return UiText.T("DcFabric_Deleted");
                }
            }
        ];
    }

    private static async Task<string?> AddAsync(ProxmoxApiClient api, object? owner)
    {
        var picked = await AppUi.FormAsync(owner, UiText.T("DcFabric_AddTitle"),
        [
            new FormField { Key = "id", LabelKey = "Table_Id", Required = true, Hint = UiText.T("DcFabric_IdHint") },
            new FormField { Key = "protocol", LabelKey = "DcFabric_Protocol", Kind = FormFieldKind.Choice,
                Choices = SdnTypes.Choices("openfabric", "ospf"), Initial = "openfabric" }
        ], values => IdPattern().IsMatch(values["id"]) ? null : UiText.T("DcFabric_IdHint"));
        if (picked is null) return null;

        var (id, protocol) = (picked["id"], picked["protocol"]);
        return await SubmitAsync(owner, UiText.T("DcFabric_AddTypeTitle", id, SdnTypes.Name(protocol)),
            FabricFields(protocol, new Dictionary<string, string>()).ToList(), values =>
            {
                var form = NonEmpty(values);
                form["id"] = id;
                form["protocol"] = protocol;
                return api.Sdn.CreateFabricAsync(form);
            }, "DcFabric_Added", false, ValidateFabric);
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string> row,
        object? owner)
    {
        var protocol = Value(row, "protocol");
        if (!IsSupported(protocol)) return UiText.T("DcFabric_Unsupported", SdnTypes.Name(protocol));

        var config = await api.Sdn.GetFabricAsync(row["id"]);
        return await SubmitAsync(owner, UiText.T("DcFabric_EditTitle", row["id"]),
            FabricFields(protocol, config).ToList(),
            values => api.Sdn.UpdateFabricAsync(row["id"],
                UpdatePairs(values, protocol, new HashSet<string>()), DigestGuard.Of(config)),
            "DcFabric_Updated", false, ValidateFabric);
    }

    internal static IEnumerable<FormField> FabricFields(string protocol, IReadOnlyDictionary<string, string> config)
    {
        FormField Text(string key, string labelKey, string? hintKey = null, bool required = false,
            NumberRange? number = null) =>
            new() { Key = key, LabelKey = labelKey, Initial = Value(config, key), Required = required,
                Hint = hintKey is null ? null : UiText.T(hintKey), Number = number };

        yield return Text("ip_prefix", "DcFabric_Ip4Prefix", "DcFabric_PrefixHint", required: protocol == "ospf"); // OSPF 는 IPv4 만 다룬다
        if (protocol == "ospf")
        {
            yield return Text("area", "DcFabric_Area", "DcFabric_AreaHint", true);
            yield break;
        }

        yield return Text("ip6_prefix", "DcFabric_Ip6Prefix", "DcFabric_PrefixHint");
        yield return Text("hello_interval", "DcFabric_Hello", "DcFabric_HelloHint", number: new NumberRange(1, 600));
        yield return Text("csnp_interval", "DcFabric_Csnp", "DcFabric_CsnpHint", number: new NumberRange(1, 600));
    }

    internal static string? ValidateFabric(IReadOnlyDictionary<string, string> values)
    {
        foreach (var key in new[] { "hello_interval", "csnp_interval" })
            if (Value(values, key) is { Length: > 0 } v && !(int.TryParse(v, out var n) && n > 0))
                return UiText.T("DcMetrics_BadNumber");
        foreach (var key in new[] { "ip_prefix", "ip6_prefix" })
            if (Value(values, key) is { Length: > 0 } v && !v.Contains('/'))
                return UiText.T("DcFabric_PrefixHint");
        return values.ContainsKey("ip6_prefix") && Value(values, "ip_prefix").Length == 0
                                                 && Value(values, "ip6_prefix").Length == 0
            ? UiText.T("DcFabric_NeedPrefix")
            : null;
    }

    /// <summary>
    ///     수정 값 → 요청 쌍: 프로토콜(구성 형식 태그)을 함께 보내고, 비운 칸은 delete 를 키 반복(배열)으로,
    ///     arrayKeys 의 값은 줄마다 키를 반복한다.
    /// </summary>
    internal static List<KeyValuePair<string, string>> UpdatePairs(IReadOnlyDictionary<string, string> values,
        string protocol, IReadOnlySet<string> arrayKeys)
    {
        var pairs = new List<KeyValuePair<string, string>> { new("protocol", protocol) };
        foreach (var (key, value) in values)
        {
            if (value.Trim().Length == 0)
                pairs.Add(new KeyValuePair<string, string>("delete", key));
            else if (arrayKeys.Contains(key))
                pairs.AddRange(Lines(value).Select(line => new KeyValuePair<string, string>(key, line)));
            else
                pairs.Add(new KeyValuePair<string, string>(key, value.Trim()));
        }

        return pairs;
    }

    internal static IEnumerable<string> Lines(string text)
    {
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{0,7}$")]
    private static partial Regex IdPattern();
}
