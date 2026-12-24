using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     알림 규칙(matcher) — 어떤 알림을 어느 대상으로 보낼지. 웹(9.3+)에서 만든 조건(expression)은 문장으로 보이기만 하고
///     그대로 둔다: 옛 조건 칸과 함께 보내면 서버가 거절한다.
/// </summary>
internal static class NotificationMatchers
{
    private static readonly string[] Severities = ["info", "notice", "warning", "error", "unknown"];

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 150 },
        new() { Key = "_condition", HeaderKey = "Dc2_Condition", Width = 0, Mobile = MobileColumn.Summary },
        new() { Key = "target", HeaderKey = "DcNotify_Targets", Width = 140, Mobile = MobileColumn.Summary },
        new() { Key = "disable", HeaderKey = "Table_Enabled", Width = 60, Format = TableFormats.InverseFlag, Mobile = MobileColumn.Status },
        new() { Key = "origin", HeaderKey = "DcNotify_Origin", Width = 100, Format = NotificationActions.OriginName },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 160 }
    ];

    public static TableSpec Table(ProxmoxApiClient api, string? lacking)
    {
        return new TableSpec(async () => (await api.Notifications.ListMatchersAsync()).Select(matcher =>
                new Dictionary<string, string>(matcher) { ["_condition"] = MatcherConditions.Describe(matcher) }).ToList(),
            Columns, "DcNotify_MatchersHint", Actions(api).Needing(lacking));
    }

    private static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => EditAsync(api, null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditAsync(api, row!["name"], owner)
            },
            .. NotificationActions.RemoveActions(row => api.Notifications.DeleteMatcherAsync(row["name"]))
        ];
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, string? name, object? owner)
    {
        var config = name is null ? new Dictionary<string, string>() : await api.Notifications.GetMatcherAsync(name);
        var targets = (await api.Notifications.ListTargetsAsync()).Select(t => (t["name"], t["name"])).ToList();
        var expression = Value(config, "expression");

        var fields = new List<FormField>();
        if (name is null) fields.Add(new FormField { Key = "name", LabelKey = "Table_Name", Required = true });
        fields.AddRange(
        [
            new FormField { Key = "enable", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
                Initial = Value(config, "disable") is "1" ? "0" : "1" },
            new FormField { Key = "target", LabelKey = "DcNotify_Targets", Kind = FormFieldKind.MultiChoice,
                Choices = targets, Initial = Value(config, "target").Replace('\n', ','), Required = true }
        ]);
        if (expression.Length > 0)
            fields.Add(new FormField { Key = "_condition", LabelKey = "Dc2_Condition", Kind = FormFieldKind.Section,
                Hint = $"{MatcherConditions.FromExpression(expression)}\n{UiText.T("Dc2_ConditionKept")}" });
        else
            fields.AddRange(await ConditionFieldsAsync(api, config));
        fields.Add(new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Value(config, "comment") });

        var title = name is null ? UiText.T("DcNotify_AddMatcher") : UiText.T("DcNotify_EditMatcher", name);
        return await SubmitAsync(owner, title, fields, values =>
        {
            var form = values.Where(kv => kv.Key != "enable" && !kv.Key.StartsWith('_'))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            form["disable"] = values["enable"] == "1" ? "0" : "1";
            if (values.TryGetValue("_exact", out var exact))
                form["match-field"] = MatcherConditions.JoinFields(exact, values["_regex"]);
            if (values.TryGetValue("_days", out var days))
                form["match-calendar"] = MatcherConditions.JoinSchedule(days, values["_time"]);
            return name is null
                ? api.Notifications.CreateMatcherAsync(NonEmpty(form))
                : api.Notifications.UpdateMatcherAsync(name, UpdateForm(form), DigestGuard.Of(config));
        }, name is null ? "DcNotify_Added" : "DcNotify_Updated", titleIsKey: false);
    }

    private static async Task<IReadOnlyList<FormField>> ConditionFieldsAsync(ProxmoxApiClient api,
        IReadOnlyDictionary<string, string> config)
    {
        var fields = new List<FormField>
        {
            new() { Key = "match-severity", LabelKey = "DcNotify_Severity", Kind = FormFieldKind.MultiChoice,
                Choices = Severities.Select(s => (s, MatcherConditions.SeverityName(s))).ToList(), Hint = UiText.T("Dc2_AnyIfNone"),
                Initial = Value(config, "match-severity").Replace('\n', ',').Replace(" ", "") }
        };

        // 고르는 칸으로 나타낼 수 없는 조건은 적힌 글자 그대로 고친다
        var known = await KnownValuesAsync(api);
        if (known.Count > 0 && MatcherConditions.SplitFields(Value(config, "match-field")) is var (exact, regex))
            fields.AddRange(
            [
                new FormField { Key = "_exact", LabelKey = "Dc2_MatchValues", Kind = FormFieldKind.MultiChoice, Choices = known,
                    Initial = exact, Hint = UiText.T("Dc2_MatchValuesHint") },
                new FormField { Key = "_regex", LabelKey = "Dc2_MatchRegex", Kind = FormFieldKind.Multiline, CanLoadFile = false,
                    Initial = regex, Hint = UiText.T("Dc2_MatchRegexHint"), Advanced = regex.Length == 0 }
            ]);
        else
            fields.Add(new FormField { Key = "match-field", LabelKey = "DcNotify_MatchField", Kind = FormFieldKind.Multiline,
                CanLoadFile = false, Initial = Value(config, "match-field"), Hint = UiText.T("DcNotify_MatchFieldHint") });

        if (MatcherConditions.SplitSchedule(Value(config, "match-calendar")) is var (days, time))
            fields.AddRange(
            [
                new FormField { Key = "_days", LabelKey = "Dc2_Days", Kind = FormFieldKind.MultiChoice, Initial = days,
                    Choices = MatcherConditions.DayChoices, Hint = UiText.T("Dc2_DaysHint") },
                new FormField { Key = "_time", LabelKey = "Dc2_TimeRange", Initial = time, Check = MatcherConditions.CheckTime,
                    Hint = UiText.T("Dc2_TimeRangeHint") }
            ]);
        else
            fields.Add(new FormField { Key = "match-calendar", LabelKey = "DcNotify_MatchCalendar", Kind = FormFieldKind.Multiline,
                CanLoadFile = false, Initial = Value(config, "match-calendar"), Hint = UiText.T("DcNotify_MatchCalendarHint") });

        fields.AddRange(
        [
            new FormField { Key = "mode", LabelKey = "Table_Mode", Kind = FormFieldKind.Choice,
                Initial = Value(config, "mode") is "any" ? "any" : "all",
                Choices = [("all", "DcNotify_ModeAll"), ("any", "DcNotify_ModeAny")] },
            new FormField { Key = "invert-match", LabelKey = "DcNotify_Invert", Kind = FormFieldKind.Bool,
                Initial = Value(config, "invert-match") is "1" or "true" ? "1" : "0" }
        ]);
        return fields;
    }

    /// <summary>서버가 아는 필드와 값(8.2+) — 읽을 수 없으면 비어 있고, 그때는 글자로 적는다.</summary>
    private static async Task<IReadOnlyList<(string, string)>> KnownValuesAsync(ProxmoxApiClient api)
    {
        if (!api.Notifications.IsSupported(nameof(NotificationsApi.MatcherFieldValuesAsync))) return [];

        try
        {
            return (await api.Notifications.MatcherFieldValuesAsync()).Select(row =>
            {
                var name = MatcherConditions.FieldIs(row["field"], [row["value"]]);
                return ($"{row["field"]}={row["value"]}", Value(row, "comment") is { Length: > 0 } comment ? $"{name} - {comment}" : name);
            }).ToList();
        }
        catch (ProxmoxApiException ex)
        {
            PresentationLog.Warn($"[알림] 필드 값을 읽지 못함: {ex.Message}");
            return [];
        }
    }
}
