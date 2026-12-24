using System.Text.Json;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Guest.Tabs;

/// <summary>방화벽 규칙을 목록에서 바로 — 켜고 끄기, 옮기기, 칸이 비었을 때의 뜻, 서버가 알린 잘못.</summary>
internal static partial class FirewallRules
{
    private const string More = "GuestLife_MoreMenu";

    // ------------------------------------------------------------ 켜고 끄기

    /// <summary>켜기·끄기 — 다른 칸은 보내지 않아 그대로 남는다.</summary>
    private static TableAction Switch(ProxmoxApiClient api, FirewallScope scope, bool on)
    {
        return new TableAction
        {
            LabelKey = on ? "Sec_TurnOn" : "Sec_TurnOff", IconKey = "IconPower", NeedsSelection = true, MenuKey = More,
            AppliesTo = row => Value(row, "enable") == "1" != on,
            Confirm = row => UiText.T(on ? "Sec_RuleOnConfirm" : "Sec_RuleOffConfirm", Pos(row!), Describe(row!)),
            Run = async (row, _) =>
            {
                await api.Firewall.UpdateRuleAsync(scope, Value(row!, "pos"),
                    new Dictionary<string, string> { ["enable"] = on ? "1" : "0" }, DigestGuard.Of(row));
                return UiText.T(on ? "Sec_RuleOn" : "Sec_RuleOff");
            }
        };
    }

    // ------------------------------------------------------------ 옮기기

    private static IEnumerable<TableAction> Moves(ProxmoxApiClient api, FirewallScope scope,
        Func<IReadOnlyList<IReadOnlyDictionary<string, string>>> rules)
    {
        var up = Move(api, scope, "FwRule_MoveUp", "Sec_PlaceUp", pos => pos - 1) with
        {
            IconOnly = true, AppliesTo = row => Pos(row) > 0, BlockedKey = "FwRule_AlreadyTop"
        };
        return
        [
            Move(api, scope, "Sec_MoveTop", "Sec_PlaceTop", _ => 0) with { MenuKey = More, AppliesTo = up.AppliesTo },
            up,
            Move(api, scope, "FwRule_MoveDown", "Sec_PlaceDown", pos => pos + 2) with
            {
                IconKey = "IconArrowDown", IconOnly = true, AppliesTo = row => Pos(row) < rules().Count - 1, BlockedKey = "Sec_AlreadyBottom"
            },
            new TableAction
            {
                LabelKey = "Cm_RuleMove", IconKey = "IconList", NeedsSelection = true, MenuKey = More,
                AppliesTo = _ => rules().Count > 1, BlockedKey = "Cm_RuleAlone",
                Run = (row, owner) => MoveToAsync(api, scope, rules(), row!, owner)
            }
        ];
    }

    /// <summary>여러 칸을 한 번에 옮긴다 — 제자리인 '이 규칙 앞'과 '바로 다음 규칙 앞'은 고를 수 없다.</summary>
    private static async Task<string?> MoveToAsync(ProxmoxApiClient api, FirewallScope scope,
        IReadOnlyList<IReadOnlyDictionary<string, string>> rules, IReadOnlyDictionary<string, string> row, object? owner)
    {
        var pos = Pos(row);
        var places = rules.Where(rule => Pos(rule) > 0 && Pos(rule) != pos && Pos(rule) != pos + 1)
            .Select(rule => (Value(rule, "pos"), UiText.T("Cm_RuleBefore", Pos(rule), DescribeWithComment(rule)))).ToList();
        if (pos > 0) places.Insert(0, ("0", "Cm_RuleTop"));
        if (pos < rules.Count - 1) places.Add(($"{rules.Count}", "Cm_RuleBottom"));

        var chosen = await AppUi.SubmitFormAsync(owner, UiText.T("Cm_RuleMoveTitle", pos, Describe(row)),
        [
            new FormField { Key = "moveto", LabelKey = "Cm_RulePlace", Kind = FormFieldKind.Choice, Choices = places, Required = true }
        ], values => api.Firewall.UpdateRuleAsync(scope, $"{pos}", values, DigestGuard.Of(row)));
        return chosen is null ? null : Moved(pos, int.Parse(chosen["moveto"]));
    }

    private static string DescribeWithComment(IReadOnlyDictionary<string, string> rule) =>
        Value(rule, "comment") is { Length: > 0 } comment ? $"{Describe(rule)} · {comment}" : Describe(rule);

    /// <summary>끌어다 놓기 — 놓은 자리 바로 뒤의 규칙 앞으로, 없으면 맨 아래로.</summary>
    private static TableAction MoveBefore(ProxmoxApiClient api, FirewallScope scope, IReadOnlyDictionary<string, string>? next, int count)
    {
        return next is null
            ? Move(api, scope, "Sec_Move", "Sec_PlaceBottom", _ => count)
            : Move(api, scope, "Sec_Move", "Sec_PlaceBefore", _ => Pos(next));
    }

    /// <summary>옮기기 — moveto 는 '그 번호 규칙 앞'(옮기기 전 번호)이고, 규칙 개수를 주면 맨 아래다.</summary>
    private static TableAction Move(ProxmoxApiClient api, FirewallScope scope, string labelKey, string placeKey, Func<int, int> before)
    {
        return new TableAction
        {
            LabelKey = labelKey, IconKey = "IconArrowUp", NeedsSelection = true,
            Confirm = row => UiText.T("Sec_MoveConfirm", Pos(row!), Describe(row!), UiText.T(placeKey, before(Pos(row!)))),
            Run = async (row, _) =>
            {
                var (pos, moveTo) = (Pos(row!), before(Pos(row!)));
                await api.Firewall.UpdateRuleAsync(scope, pos.ToString(),
                    new Dictionary<string, string> { ["moveto"] = moveTo.ToString() }, DigestGuard.Of(row));
                return Moved(pos, moveTo);
            }
        };
    }

    private static string Moved(int pos, int moveTo) => UiText.T("FwRule_Moved", pos, moveTo > pos ? moveTo - 1 : moveTo);

    private static int Pos(IReadOnlyDictionary<string, string> row)
    {
        return int.TryParse(Value(row, "pos"), out var pos) ? pos : int.MaxValue;
    }

    /// <summary>묻는 글에 적을 규칙 — 예: ACCEPT tcp 22, 보안 그룹 web.</summary>
    private static string Describe(IReadOnlyDictionary<string, string> row)
    {
        return string.Join(' ', new[]
        {
            IsGroup(row) ? UiText.T("FwRule_SecurityGroup") : string.Empty, Value(row, "action"), Value(row, "macro"), Value(row, "proto"),
            Value(row, "dport"), Value(row, "icmp-type")
        }.Where(part => part.Length > 0));
    }

    // ------------------------------------------------------------ 보이는 글

    private static string Direction(string type)
    {
        return type switch
        {
            "in" => UiText.T("Sec_FwIn"),
            "out" => UiText.T("Sec_FwOut"),
            "forward" => UiText.T("Sec_FwForward"),
            "group" => UiText.T("Sec_FwGroup"),
            _ => type
        };
    }

    /// <summary>주소 칸이 비면 모두. 보안 그룹 줄은 그 그룹의 규칙이 정한다.</summary>
    private static string Any(IReadOnlyDictionary<string, string> row)
    {
        return IsGroup(row) ? string.Empty : UiText.T("Sec_FwAny");
    }

    /// <summary>프로토콜·포트 칸이 비면 모두 — 매크로가 있으면 매크로가 정하고, ICMP 는 포트 대신 유형이 있다.</summary>
    private static string ByMacroOrAny(IReadOnlyDictionary<string, string> row)
    {
        return Value(row, "macro").Length > 0 ? UiText.T("Sec_FwByMacro")
            : Value(row, "icmp-type") is { Length: > 0 } type ? type
            : Any(row);
    }

    // ------------------------------------------------------------ 서버가 알린 잘못

    /// <summary>예: {"dport":"invalid port"} → 목적지 포트: invalid port. 모르는 모양이면 그대로.</summary>
    internal static string Reason(string errors)
    {
        var reasons = Reasons(errors);
        return reasons.Count == 0 ? errors : string.Join(" · ", reasons.Select(r => $"{NameOf(r.Key)}: {r.Value}"));
    }

    /// <summary>errors(JSON) — 칸 → 까닭.</summary>
    private static Dictionary<string, string> Reasons(string errors)
    {
        if (errors.Length == 0) return [];
        try
        {
            using var json = JsonDocument.Parse(errors);
            return json.RootElement.EnumerateObject().ToDictionary(error => error.Name, error => $"{error.Value}".Trim());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>수정 창에서도 잘못된 칸에 그 까닭을 보인다.</summary>
    private static List<FormField> Marked(List<FormField> fields, IReadOnlyDictionary<string, string> row)
    {
        var reasons = Reasons(Value(row, "errors"));
        foreach (var field in fields) field.Problem = reasons.GetValueOrDefault(field.Key);
        return fields;
    }

    private static string NameOf(string key)
    {
        return Columns.FirstOrDefault(c => c.Key == key) is { } column ? UiText.T(column.HeaderKey) : key;
    }

    private static TableBanner? Problems(IReadOnlyList<IReadOnlyDictionary<string, string>> rules)
    {
        var count = rules.Count(row => Value(row, "errors").Length > 0);
        return count == 0 ? null : new TableBanner(UiText.T("Sec_RuleProblems", count), IsError: true);
    }
}
