using System.Text.Json;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     HA 규칙(PVE 9 이상, HA 그룹을 대신한다) — 노드 선호(node-affinity)와 리소스 동거/분리(resource-affinity).
/// </summary>
internal static class HaRuleActions
{
    private const string NodeAffinity = "node-affinity";
    public const string ResourceAffinity = "resource-affinity";

    public static IReadOnlyList<TableColumn> Columns { get; } =
    [
        new() { Key = "rule", HeaderKey = "Table_Name", Width = 130 },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 100, Mobile = MobileColumn.Status },
        new() { Key = "_affinity", HeaderKey = "DcHaRules_Affinity", Width = 120, Mobile = MobileColumn.Summary },
        new() { Key = "resources", HeaderKey = "DcHaRules_Resources", Width = 160, Mobile = MobileColumn.Summary,
            MobileText = CardText.Listed("resources") },
        new() { Key = "nodes", HeaderKey = "Table_Nodes", Width = 130, Mobile = MobileColumn.Summary, Format = PriorityList.Describe },
        new() { Key = "strict", HeaderKey = "DcHaRules_Strict", Width = 60, Format = TableFormats.Flag },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0, Mobile = MobileColumn.Summary }
    ];

    /// <summary>규칙·그룹의 노드 칸 — 노드를 고르고 우선순위를 적는다.</summary>
    /// <param name="hasPriorities">우선순위가 쓰이는가 — 피할 노드에는 뜻이 없다.</param>
    public static async Task<FormField> NodesFieldAsync(ProxmoxApiClient api, string nodes,
        Func<IReadOnlyDictionary<string, string>, bool>? hasPriorities = null)
    {
        return new FormField
        {
            Key = "nodes", LabelKey = "Table_Nodes", Required = true, Initial = nodes, HasPriorities = true, PrioritiesWhen = hasPriorities,
            Choices = (await api.GetNodesAsync()).Select(node => node.Node).Order().Select(node => (node, node)).ToList(),
            Check = PriorityList.Problem, Hint = UiText.T("DcHaRules_NodesHint"), // 형식 안내는 글로 적는 WPF 에만 보인다
            LiveHint = values => hasPriorities?.Invoke(values) == false ? null : UiText.T("Cm_PriorityHint")
        };
    }

    public static TableSpec Table(ProxmoxApiClient api, string? lacking)
    {
        IReadOnlyList<IReadOnlyDictionary<string, string>> rules = [];
        // 충돌하면 서버가 적용하지 않는다 — 까닭은 볼 권한만 있어도 본다
        var reasons = new TableAction
        {
            LabelKey = "Dc2_RuleReasons", IconKey = "IconAlertTriangle", NeedsSelection = true,
            AppliesTo = row => Conflicts(row).Count > 0, BlockedKey = "Dc2_RuleNoConflict",
            Run = (row, owner) => Task.FromResult(AppUi.ShowText(owner, UiText.T("Dc2_RuleReasons"),
                string.Join("\n\n", (row is null ? rules : [row]).Where(r => Conflicts(r).Count > 0)
                    .Select(r => string.Join('\n', [r["rule"], .. Conflicts(r).Select(reason => "  " + reason)])))))
        };
        return new TableSpec(async () => rules = (await api.Ha.ListRulesAsync()).Select(Describe).ToList(), Columns,
            "DcHaRules_Hint", [.. Actions(api).Needing(lacking), reasons])
        {
            Banner = () => Task.FromResult(rules.Count(rule => Conflicts(rule).Count > 0) is > 0 and var count
                ? new TableBanner(UiText.T("Dc2_RuleConflicts", count), IsError: true, reasons with { NeedsSelection = false })
                : null)
        };
    }

    private static IReadOnlyDictionary<string, string> Describe(IReadOnlyDictionary<string, string> rule)
    {
        var apart = Value(rule, "affinity") == "negative";
        return new Dictionary<string, string>(rule)
        {
            ["_state"] = Value(rule, "disable") is "1" ? "disabled" : Conflicts(rule).Count > 0 ? "conflict" : "ok",
            ["_affinity"] = UiText.T(rule["type"] == NodeAffinity
                ? apart ? "Dc2_NodesAvoid" : "Dc2_NodesPrefer"
                : apart ? "DcHaRules_Apart" : "DcHaRules_Together")
        };
    }

    /// <summary>충돌한 까닭("항목: 까닭") — 서버가 항목마다 까닭 목록을 준다.</summary>
    internal static IReadOnlyList<string> Conflicts(IReadOnlyDictionary<string, string> rule)
    {
        if (Value(rule, "errors") is not { Length: > 0 } errors) return [];

        using var json = JsonDocument.Parse(errors);
        return json.RootElement.EnumerateObject().SelectMany(field => field.Value.ValueKind == JsonValueKind.Array
            ? field.Value.EnumerateArray().Select(reason => $"{field.Name}: {reason}")
            : [$"{field.Name}: {field.Value}"]).ToList();
    }

    private static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "DcHaRules_AddNode", IconKey = "IconServer",
                Run = (_, owner) => EditAsync(api, NodeAffinity, null, owner)
            },
            new TableAction
            {
                LabelKey = "DcHaRules_AddResource", IconKey = "IconCopy",
                Run = (_, owner) => EditAsync(api, ResourceAffinity, null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditAsync(api, Value(row!, "type"), row, owner)
            },
            DeleteAction(row => UiText.T("DcHaRules_DeleteConfirm", row["rule"]),
                row => api.Ha.DeleteRuleAsync(row["rule"]), "DcHaRules_Deleted")
        ];
    }

    /// <summary>row 가 null 이면 새 규칙. 규칙 유형은 만든 뒤 바꿀 수 없어 편집 때는 행의 유형을 그대로 쓴다.</summary>
    private static async Task<string?> EditAsync(ProxmoxApiClient api, string type,
        IReadOnlyDictionary<string, string>? row, object? owner)
    {
        // 서버는 기본값인 칸을 보내지 않는다 — 빈칸이면 기본값이다
        string Initial(string key, string fallback = "") => row is not null && Value(row, key) is { Length: > 0 } value ? value : fallback;

        var fields = new List<FormField>();
        if (row is null) fields.Add(new FormField { Key = "rule", LabelKey = "Table_Name", Required = true });
        // 규칙 대상은 HA 로 관리 중인 리소스에서 고른다(웹 UI 와 같다)
        var names = (await api.Cluster.ResourcesAsync("vm")).ToLookup(HaActions.SidOf, guest => Value(guest, "name"));
        var sids = (await api.Ha.ListResourcesAsync()).Select(r => r["sid"]).Order(StringComparer.Ordinal)
            .Select(sid => (sid, names[sid].FirstOrDefault() is { Length: > 0 } name ? $"{sid} ({name})" : sid)).ToList();
        fields.Add(new FormField
        {
            Key = "resources", LabelKey = "DcHaRules_Resources", Kind = FormFieldKind.MultiChoice, Choices = sids,
            Required = true, Initial = Initial("resources").Replace(" ", "")
        });

        if (type == NodeAffinity)
        {
            fields.Add(new FormField
            {
                Key = "affinity", LabelKey = "DcHaRules_Affinity", Kind = FormFieldKind.Choice,
                Initial = Initial("affinity", "positive"), Requires = api.Ha.AvoidNodes,
                Choices = [("positive", "Dc2_NodesPrefer"), ("negative", "Dc2_NodesAvoid")]
            });
            fields.Add(await NodesFieldAsync(api, Initial("nodes"), values => Value(values, "affinity") != "negative"));
            fields.Add(new FormField
            {
                Key = "strict", LabelKey = "DcHaRules_Strict", Kind = FormFieldKind.Bool,
                Initial = Initial("strict", "0"), Hint = UiText.T("Dc2_StrictHint")
            });
        }
        else
        {
            fields.Add(new FormField
            {
                Key = "affinity", LabelKey = "DcHaRules_Affinity", Kind = FormFieldKind.Choice,
                Initial = Initial("affinity", "positive"),
                Choices = [("positive", "DcHaRules_Together"), ("negative", "DcHaRules_Apart")]
            });
        }

        fields.Add(new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Initial("comment") });
        fields.Add(new FormField
        {
            Key = "enabled", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
            Initial = Initial("disable") is "1" ? "0" : "1"
        });

        var title = row is null
            ? UiText.T(type == NodeAffinity ? "DcHaRules_AddNode" : "DcHaRules_AddResource")
            : UiText.T("DcHaRules_EditTitle", row["rule"]);

        var name = row is null ? string.Empty : row["rule"];
        var done = await SubmitAsync(owner, title, fields, values =>
        {
            var edited = values.Where(kv => kv.Key != "enabled")
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            edited["disable"] = values["enabled"] == "1" ? "0" : "1";
            name = values.GetValueOrDefault("rule", name);
            // 노드 규칙의 관계는 나중에 생긴 값이라 바꿨을 때만 보낸다
            if (type == NodeAffinity && edited.GetValueOrDefault("affinity") == Initial("affinity", "positive"))
                edited.Remove("affinity");

            if (row is null)
            {
                var form = NonEmpty(edited);
                form["type"] = type;
                return api.Ha.CreateRuleAsync(form);
            }

            var update = UpdateForm(edited);
            update["type"] = type;
            return api.Ha.UpdateRuleAsync(row["rule"], update, DigestGuard.Of(row));
        }, row is null ? "DcHaRules_Added" : "DcHaRules_Updated", titleIsKey: false);
        if (done is null) return null;

        var saved = (await api.Ha.ListRulesAsync()).FirstOrDefault(rule => rule["rule"] == name);
        return saved is not null && Conflicts(saved).Count > 0 ? $"{done} {UiText.T("Dc2_RuleSavedConflict")}" : done;
    }
}
