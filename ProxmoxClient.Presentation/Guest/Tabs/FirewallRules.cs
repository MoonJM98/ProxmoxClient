using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Guest.Tabs;

/// <summary>
///     방화벽 규칙 목록(웹 UI grid/FirewallRules.js) — 추가·수정·복사(FirewallRules.Edit.cs), 켜고 끄기·옮기기(FirewallRules.Order.cs),
///     보안 그룹 넣기, 삭제.
///     데이터센터·노드·게스트·보안 그룹이 범위(<see cref="FirewallScope" />)만 달리해 함께 쓴다.
/// </summary>
internal static partial class FirewallRules
{
    /// <summary>먼저 볼 것(무엇을 어느 포트로)부터 — 설명 뒤는 드물게 쓰는 칸이다.</summary>
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "pos", HeaderKey = "FirewallWindow_06", Width = 44 },
        new() { Key = "enable", HeaderKey = "FirewallWindow_05", Width = 50, Format = TableFormats.Flag, Mobile = MobileColumn.Status },
        new() { Key = "errors", HeaderKey = "Tables_State_error", MaxWidth = 220, IsProblem = true, HideWhenEmpty = true, Format = Reason,
            Mobile = MobileColumn.Detail },
        new() { Key = "type", HeaderKey = "FirewallWindow_07", Width = 50, Format = Direction },
        new() { Key = "action", HeaderKey = "FirewallWindow_08", Width = 60, Colored = true, Mobile = MobileColumn.Title,
            MobileText = CardText.FirewallTitle },
        new() { Key = "macro", HeaderKey = "FirewallWindow_09", Width = 60, HideWhenEmpty = true },
        new() { Key = "proto", HeaderKey = "FirewallWindow_10", Width = 60, Blank = ByMacroOrAny },
        // 카드의 요약(규칙 전체)을 맡은 열은 좁은 표에서 늦게 빠진다
        new() { Key = "dport", HeaderKey = "Sec_DestPort", Width = 60, MaxWidth = 130, Blank = ByMacroOrAny, Mobile = MobileColumn.Summary,
            MobileText = CardText.FirewallRule },
        new() { Key = "source", HeaderKey = "FirewallWindow_12", Width = 60, MaxWidth = 160, Blank = Any },
        new() { Key = "dest", HeaderKey = "FwRule_Dest", Width = 60, MaxWidth = 160, Blank = Any },
        new() { Key = "comment", HeaderKey = "FirewallWindow_13", Width = 0 },
        new() { Key = "sport", HeaderKey = "FwRule_SourcePort", Width = 60, MaxWidth = 150, HideWhenEmpty = true },
        new() { Key = "iface", HeaderKey = "FwRule_Iface", Width = 60, HideWhenEmpty = true },
        new() { Key = "log", HeaderKey = "FwRule_Log", Width = 60, HideWhenEmpty = true, Format = level => level == "nolog" ? string.Empty : level }
    ];

    /// <param name="canEdit">false 면 작업을 두지 않는다.</param>
    /// <param name="lacking">바꾸는 데 모자란 권한 — 있으면 작업을 까닭과 함께 끈다.</param>
    public static TableSpec Create(ProxmoxApiClient api, FirewallScope scope, bool canEdit = true, string? lacking = null)
    {
        var editable = canEdit && lacking is null;
        IReadOnlyList<IReadOnlyDictionary<string, string>> rules = [];
        IReadOnlyList<TableAction> switches = [Switch(api, scope, true), Switch(api, scope, false)];
        return new TableSpec(async () => rules = (await api.Firewall.ListRulesAsync(scope)).OrderBy(Pos).ToList(),
            editable ? Columns.Select(c => c.Key == "enable" ? c with { Press = switches } : c).ToList() : Columns,
            editable ? "FwRule_Hint" : "Sec_FwRulesHint",
            canEdit ? Actions(api, scope, switches, () => rules).Needing(lacking) : null)
        {
            Banner = () => Task.FromResult(Problems(rules)),
            Reorder = editable ? (_, next) => MoveBefore(api, scope, next, rules.Count) : null
        };
    }

    private static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, FirewallScope scope, IReadOnlyList<TableAction> switches,
        Func<IReadOnlyList<IReadOnlyDictionary<string, string>>> rules)
    {
        // 자주 쓰는 추가·편집·삭제만 버튼으로, 나머지는 '더 보기', 위·아래는 아이콘만
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => EditAsync(api, scope, null, owner, copy: false)
            },
            ..switches,
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => IsGroup(row!)
                    ? EditGroupAsync(api, scope, row!, owner)
                    : EditAsync(api, scope, row, owner, copy: false)
            },
            // 규칙은 자리 번호로 가리킨다 — 목록을 읽을 때 받은 digest 를 보내, 그 사이 목록이 바뀌었으면 서버가 거절하게 한다
            DeleteAction(row => UiText.T("FirewallWindow_M07", Pos(row), DescribeWithComment(row)),
                row => api.Firewall.DeleteRuleAsync(scope, Value(row, "pos"), DigestGuard.Of(row)),
                "FirewallWindow_M09"),
            new TableAction
            {
                LabelKey = "FwRule_Copy", IconKey = "IconCopy", NeedsSelection = true, MenuKey = More,
                Run = (row, owner) => IsGroup(row!)
                    ? InsertGroupAsync(api, scope, row, owner)
                    : EditAsync(api, scope, row, owner, copy: true)
            },
            ..scope.TakesGroups
                ? [new TableAction { LabelKey = "FwRule_InsertGroup", IconKey = "IconShield", MenuKey = More, Run = (_, owner) => InsertGroupAsync(api, scope, null, owner) }]
                : Array.Empty<TableAction>(),
            ..Moves(api, scope, rules)
        ];
    }

    private static bool IsGroup(IReadOnlyDictionary<string, string> row)
    {
        return Value(row, "type") == "group";
    }

    // ------------------------------------------------------------ 보안 그룹 넣기

    private static async Task<IReadOnlyList<(string, string)>> GroupChoicesAsync(ProxmoxApiClient api)
    {
        return (await api.Firewall.ListGroupsAsync())
            .Select(g => (Value(g, "group"), Value(g, "comment") is { Length: > 0 } c
                ? $"{Value(g, "group")} - {c}"
                : Value(g, "group")))
            .ToList();
    }

    /// <summary>보안 그룹을 규칙으로 넣는다(type=group, action=그룹 이름) — 복사도 같은 창.</summary>
    private static async Task<string?> InsertGroupAsync(ProxmoxApiClient api, FirewallScope scope,
        IReadOnlyDictionary<string, string>? copyFrom, object? owner)
    {
        var groups = await GroupChoicesAsync(api);
        if (groups.Count == 0) return UiText.T("FwRule_NoGroups");
        string V(string key) => copyFrom is null ? string.Empty : Value(copyFrom, key);

        return await SubmitAsync(owner, UiText.T("FwRule_InsertGroup"), GroupFields(scope, groups, V, copyFrom is null),
            values => api.Firewall.CreateRuleAsync(scope, NonEmpty(GroupForm(values))), "FirewallWindow_M05",
            titleIsKey: false);
    }

    private static async Task<string?> EditGroupAsync(ProxmoxApiClient api, FirewallScope scope,
        IReadOnlyDictionary<string, string> row, object? owner)
    {
        var groups = await GroupChoicesAsync(api);
        return await SubmitAsync(owner, UiText.T("FwRule_EditTitle", Value(row, "pos")),
            Marked(GroupFields(scope, groups, key => Value(row, key), false), row),
            values => api.Firewall.UpdateRuleAsync(scope, Value(row, "pos"), UpdateForm(GroupForm(values)),
                DigestGuard.Of(row)),
            "FwRule_Updated", titleIsKey: false);
    }

    private static List<FormField> GroupFields(FirewallScope scope, IReadOnlyList<(string, string)> groups, Func<string, string> value,
        bool isNew)
    {
        return
        [
            new FormField { Key = "action", LabelKey = "FwRule_SecurityGroup", Kind = FormFieldKind.Choice,
                Choices = groups, Initial = value("action"), Required = true },
            new FormField { Key = "iface", LabelKey = "FwRule_Iface", Initial = value("iface"), Trim = true,
                Hint = UiText.T("FwRule_IfaceHint"), VisibleWhen = _ => scope.HasInterfaces },
            new FormField { Key = "enable", LabelKey = "FirewallWindow_17", Kind = FormFieldKind.Bool,
                Initial = isNew || value("enable") == "1" ? "1" : "0" },
            new FormField { Key = "comment", LabelKey = "FirewallWindow_13", Initial = value("comment") }
        ];
    }

    private static Dictionary<string, string> GroupForm(IReadOnlyDictionary<string, string> values)
    {
        var form = values.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        form["type"] = "group";
        return form;
    }
}
