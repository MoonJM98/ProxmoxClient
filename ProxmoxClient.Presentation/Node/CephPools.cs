using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드 Ceph 의 풀 탭 — 목록과 만들기·편집·삭제.</summary>
internal static class CephPools
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "pool_name", HeaderKey = "Table_Name", Width = 0 },
        new() { Key = "percent_used", HeaderKey = "CephTab_UsedPercent", Width = 90, Format = TableFormats.Percent, Mobile = MobileColumn.Summary,
            MobileText = CardText.Named("percent_used", "NodeDisks_Used", TableFormats.Percent) },
        new() { Key = "bytes_used", HeaderKey = "NodeDisks_Used", Width = 90, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary },
        new() { Key = "_copies", HeaderKey = "St_PoolCopies", Width = 90, Mobile = MobileColumn.Summary },
        new() { Key = "_pgs", HeaderKey = "CephTab_PgNum", Width = 80 },
        new() { Key = "pg_autoscale_mode", HeaderKey = "CephTab_Autoscale", Width = 90, Format = AutoscaleName },
        new() { Key = "crush_rule_name", HeaderKey = "CephTab_CrushRule", Width = 130 }
    ];

    public static TableSpec Create(ProxmoxApiClient api, string node, bool canEdit)
    {
        return new TableSpec(async () => (await CephTabs.Guard(() => api.Ceph.ListPoolsAsync(node))).Select(Shown).ToList(),
            Columns, "CephTab_PoolsHint",
            [
                Add(api, node).NeedingModify(canEdit), Edit(api, node).NeedingModify(canEdit), Status(api, node), Delete(api, node).NeedingModify(canEdit)
            ]);
    }

    /// <summary>복제 수와 최소("3/2"), PG 수와 서버가 맞추려는 수("64 → 128").</summary>
    internal static Row Shown(Row pool)
    {
        var (now, best) = (Value(pool, "pg_num"), Value(pool, "pg_num_final"));
        return new Dictionary<string, string>(pool)
        {
            ["_copies"] = $"{Value(pool, "size")}/{Value(pool, "min_size")}",
            ["_pgs"] = best.Length == 0 || best == now ? now : $"{now} → {best}"
        };
    }

    private static string AutoscaleName(string mode) => mode.Length == 0 ? mode : UiText.T("St_Autoscale_" + mode);

    private static TableAction Add(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "Action_Add", IconKey = "IconPlus",
            Run = async (_, owner) => await SubmitTaskAsync(api, owner, UiText.T("CephTab_AddPool"),
                Fields(null, await api.Ceph.CrushRulesAsync(node)),
                values => api.Ceph.CreatePoolAsync(node, CreateForm(values)), "CephTab_PoolCreated", Validate)
        };
    }

    private static TableAction Edit(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, IsDefault = true,
            Run = async (row, owner) =>
            {
                var name = row!["pool_name"];
                var fields = Fields(row, await api.Ceph.CrushRulesAsync(node));
                return await SubmitTaskAsync(api, owner, UiText.T("CephPool_EditTitle", name), fields,
                    values => Changed(fields, values) is { Count: > 0 } changed
                        ? api.Ceph.UpdatePoolAsync(node, name, changed)
                        : Task.FromResult(string.Empty), "CephPool_Updated", Validate);
            }
        };
    }

    /// <summary>풀 상태(7.4+) — 사용량·자동 조정 등 서버가 주는 값을 그대로.</summary>
    private static TableAction Status(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "CephPool_Status", IconKey = "IconList", NeedsSelection = true,
            Requires = api.Ceph.Feature(nameof(Core.Api.Domains.CephApi.PoolStatusJsonAsync)),
            Run = async (row, owner) => AppUi.ShowText(owner,
                UiText.T("CephPool_StatusTitle", row!["pool_name"]),
                await api.Ceph.PoolStatusJsonAsync(node, row["pool_name"]))
        };
    }

    private static TableAction Delete(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
            Run = (row, owner) =>
            {
                var name = row!["pool_name"];
                return SubmitTaskAsync(api, owner, UiText.T("CephTab_DeletePoolTitle", name),
                [
                    new FormField { Key = "remove_storages", LabelKey = "NodeDisks_CleanupConfig", Kind = FormFieldKind.Bool, Initial = "1" },
                    TypeToConfirmField(expected: name)
                ], values => api.Ceph.DeletePoolAsync(node, name, values["remove_storages"] == "1"), "CephTab_PoolDeleted", TypedMatches(name));
            }
        };
    }

    /// <param name="pool">고칠 풀. null 이면 만들기.</param>
    internal static IReadOnlyList<FormField> Fields(Row? pool, IReadOnlyList<string> rules)
    {
        var isErasure = pool is not null && Value(pool, "type") == "erasure"; // 만든 뒤에는 복제 수·규칙을 바꿀 수 없다
        List<FormField> fields = [];
        if (pool is null)
            fields.Add(new FormField { Key = "name", LabelKey = "Table_Name", Required = true,
                Check = name => name.Any(letter => letter is ':' or '/' || char.IsWhiteSpace(letter)) ? UiText.T("St_PoolBadName") : null });
        fields.Add(isErasure
            ? new FormField { Key = "erasure", LabelKey = "St_PoolErasure", Kind = FormFieldKind.Section,
                Hint = UiText.T("St_PoolErasureHint", Value(pool!, "size"), Value(pool!, "crush_rule_name")) }
            : new FormField { Key = "size", LabelKey = "CephTab_Size", Initial = Now("size", "3"), Required = true, Number = new NumberRange(1, 7),
                Hint = UiText.T("St_PoolSizeHint") });
        fields.Add(new FormField { Key = "min_size", LabelKey = "CephTab_MinSize", Initial = Now("min_size", "2"), Required = true,
            Number = new NumberRange(1, 7), Hint = UiText.T(isErasure ? "St_PoolMinPartsHint" : "St_PoolMinSizeHint") });
        fields.Add(new FormField { Key = "risky", LabelKey = "St_PoolRisky", Kind = FormFieldKind.Notice,
            Hint = UiText.T("St_PoolRiskyHint"),
            VisibleWhen = values => IsRisky(isErasure ? Value(pool!, "size") : Value(values, "size"), Value(values, "min_size")) });
        fields.Add(new FormField { Key = "pg_autoscale_mode", LabelKey = "CephTab_Autoscale", Kind = FormFieldKind.Choice,
            Initial = Now("pg_autoscale_mode", "on"), Hint = UiText.T("St_PoolAutoscaleHint"),
            Choices = [("on", "St_Autoscale_on"), ("warn", "St_Autoscale_warn"), ("off", "St_Autoscale_off")] });
        if (pool is null)
            fields.Add(new FormField { Key = "add_storages", LabelKey = "NodeDisks_AddStorage", Kind = FormFieldKind.Bool, Initial = "1" });
        if (!isErasure && rules.Count > 0)
            fields.Add(new FormField { Key = "crush_rule", LabelKey = "CephTab_CrushRule", Kind = FormFieldKind.Choice, Advanced = true,
                Initial = Now("crush_rule_name"), Hint = UiText.T("St_PoolRuleHint"),
                Choices = [.. pool is null ? [("", "St_PoolRuleDefault")] : Array.Empty<(string, string)>(), .. rules.Select(rule => (rule, rule))] });
        fields.Add(new FormField { Key = "pg_num", LabelKey = "CephTab_PgNum", Initial = Now("pg_num", "128"), Required = true, Advanced = true,
            Number = new NumberRange(1, 32768), Hint = UiText.T("St_PoolPgHint") });
        fields.Add(new FormField { Key = "pg_num_min", LabelKey = "St_PoolMinPgs", Initial = Now("pg_num_min"), Advanced = true,
            Number = new NumberRange(0, 32768), Hint = UiText.T("St_PoolMinPgsHint") });
        fields.Add(new FormField { Key = "target_size_ratio", LabelKey = "CephPool_TargetRatio", Initial = Now("target_size_ratio"), Advanced = true,
            Number = new NumberRange(0, Step: 0.1, Decimals: true), Hint = UiText.T("St_PoolRatioHint") });
        fields.Add(new FormField { Key = "target_size", LabelKey = "St_PoolTargetSize", Initial = InGiB(Now("target_size")), Advanced = true,
            Number = new NumberRange(0, Step: 100, Decimals: true), Hint = UiText.T("St_PoolTargetSizeHint") });
        return fields;

        // 정하지 않은 값(0)은 빈칸으로 둔다
        string Now(string key, string whenNew = "") => pool is null ? whenNew : Value(pool, key) is "0" ? string.Empty : Value(pool, key);
    }

    /// <summary>디스크가 하나만 고장 나도 데이터를 잃을 수 있는 설정인가 — Ceph 문서는 최소 복제 수 1 을 쓰지 말라고 한다.</summary>
    internal static bool IsRisky(string size, string minSize)
    {
        return int.TryParse(minSize, out var min) && (min == 1 || (int.TryParse(size, out var all) && min * 2 < all));
    }

    internal static Dictionary<string, string> CreateForm(Row values)
    {
        return NonEmpty(values).ToDictionary(value => value.Key, value => Sent(value.Key, value.Value));
    }

    /// <summary>바꾼 칸만. 비운 칸은 0(정하지 않음)이다.</summary>
    internal static Dictionary<string, string> Changed(IReadOnlyList<FormField> fields, Row values)
    {
        return fields.Where(field => field.IsInput && values[field.Key] != field.Initial)
            .ToDictionary(field => field.Key, field => Sent(field.Key, values[field.Key] is { Length: > 0 } value ? value : "0"));
    }

    private static string Sent(string key, string value) => key == "target_size" ? value + "G" : value;

    private static string InGiB(string bytes)
    {
        return long.TryParse(bytes, out var size) ? (size / (double)(1L << 30)).ToString("0.###", CultureInfo.InvariantCulture) : string.Empty;
    }

    private static string? Validate(Row values)
    {
        return int.TryParse(Value(values, "size"), out var size) && int.TryParse(values["min_size"], out var min) && min > size
            ? UiText.T("CephPool_MinOverSize")
            : null;
    }
}
