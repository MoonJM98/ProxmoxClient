using System.Text.RegularExpressions;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Guest.Tabs;

/// <summary>
///     규칙 입력 창 — 방향·동작·매크로·인터페이스·프로토콜·출발지/포트·목적지/포트·ICMP 유형·로그 수준·설명·사용.
///     걸리는 곳과 프로토콜에 맞는 것만 두고, 서버가 거절할 조합은 보내기 전에 알린다.
/// </summary>
internal static partial class FirewallRules
{
    private static readonly (string, string)[] LogLevels =
    [
        ("", "FwRule_LogDefault"), ("nolog", "nolog"), ("emerg", "emerg"), ("alert", "alert"), ("crit", "crit"),
        ("err", "err"), ("warning", "warning"), ("notice", "notice"), ("info", "info"), ("debug", "debug")
    ];

    /// <summary>게스트를 거쳐 가는(forward) 트래픽은 없고, VNet 에는 그것만 있다.</summary>
    internal static IReadOnlyList<(string, string)> Directions(FirewallLevel level, bool canForward)
    {
        (string, string)[] inOut = [("in", "Choice_FwIn"), ("out", "Choice_FwOut")];
        (string, string)[] forward = [("forward", "Choice_FwForward")];
        return level == FirewallLevel.Vnet ? forward : level == FirewallLevel.Guest || !canForward ? inOut : [..inOut, ..forward];
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, FirewallScope scope,
        IReadOnlyDictionary<string, string>? row, object? owner, bool copy)
    {
        var (macroList, refList) = (MacroChoicesAsync(api), RefChoicesAsync(api, scope));
        var (macros, refs) = (await macroList, await refList);
        // forward 는 전달 정책과 함께 8.3 에서 생겼다
        var canForward = api.Firewall.Feature(nameof(FirewallApi.UpdateOptionsAsync), "policy_forward").IsAvailable;
        var directions = Directions(scope.Level, canForward);
        string V(string key) => row is null ? string.Empty : Value(row, key);
        var isNew = row is null || copy;
        var isIcmp = IsIcmp(V("proto"));

        var fields = new List<FormField>
        {
            new() { Key = "type", LabelKey = "FirewallWindow_07", Kind = FormFieldKind.Choice, Choices = directions,
                Initial = row is null ? directions[0].Item1 : V("type"),
                Hint = directions[^1].Item1 == "forward" ? UiText.T("Sec_ForwardHint") : null },
            new() { Key = "enable", LabelKey = "FirewallWindow_17", Kind = FormFieldKind.Bool,
                Initial = row is null || V("enable") == "1" ? "1" : "0" },
            new() { Key = "action", LabelKey = "FirewallWindow_08", Kind = FormFieldKind.Choice,
                Choices = scope.IsVnet ? ChoiceLists.FirewallActions.Where(a => a.Value != "REJECT").ToList() : ChoiceLists.FirewallActions,
                Initial = row is null ? "ACCEPT" : V("action") },
            new() { Key = "macro", LabelKey = "FirewallWindow_09", Kind = FormFieldKind.Choice, Choices = macros,
                Initial = V("macro"), Hint = UiText.T("FwRule_MacroHint") },
            new() { Key = "iface", LabelKey = "FwRule_Iface", Initial = V("iface"), Trim = true,
                Hint = UiText.T("FwRule_IfaceHint"), VisibleWhen = _ => scope.HasInterfaces },
            new() { Key = "proto", LabelKey = "FirewallWindow_10", Choices = ChoiceLists.FirewallProtocols, Initial = V("proto"),
                Hint = UiText.T("Sec_ProtoHint"), Check = ProtocolProblem, VisibleWhen = NoMacro },
            new() { Key = "icmp-type", LabelKey = "FwRule_IcmpType", Choices = ChoiceLists.FirewallIcmpTypes,
                Initial = V("icmp-type") is { Length: > 0 } type ? type : isIcmp ? V("dport") : string.Empty, // 옛 규칙은 유형이 포트 칸에 있다
                Hint = UiText.T("FwRule_IcmpHint"), VisibleWhen = v => NoMacro(v) && IsIcmp(v["proto"]) },
            new() { Key = "source", LabelKey = "FirewallWindow_12", Choices = refs, Initial = V("source"), Trim = true,
                Hint = UiText.T("FwRule_AddressHint") },
            new() { Key = "sport", LabelKey = "FwRule_SourcePort", Initial = V("sport"), Trim = true,
                Hint = UiText.T("FirewallWindow_15"), VisibleWhen = v => NoMacro(v) && !IsIcmp(v["proto"]) },
            new() { Key = "dest", LabelKey = "FwRule_Dest", Choices = refs, Initial = V("dest"), Trim = true,
                Hint = UiText.T("FwRule_AddressHint") },
            new() { Key = "dport", LabelKey = "Sec_DestPort", Initial = isIcmp ? string.Empty : V("dport"), Trim = true,
                Hint = UiText.T("FirewallWindow_15"), VisibleWhen = v => NoMacro(v) && !IsIcmp(v["proto"]) },
            new() { Key = "log", LabelKey = "FwRule_Log", Kind = FormFieldKind.Choice, Choices = LogLevels,
                Initial = V("log") },
            new() { Key = "comment", LabelKey = "FirewallWindow_13", Initial = V("comment") }
        };

        var title = row is null ? UiText.T("FirewallWindow_14")
            : copy ? UiText.T("FwRule_CopyTitle", V("pos")) : UiText.T("FwRule_EditTitle", V("pos"));
        return await SubmitAsync(owner, title, row is null ? fields : Marked(fields, row), values =>
        {
            var form = RuleForm(values);
            return isNew
                ? api.Firewall.CreateRuleAsync(scope, NonEmpty(form))
                : api.Firewall.UpdateRuleAsync(scope, V("pos"), UpdateForm(form), DigestGuard.Of(row));
        }, isNew ? "FirewallWindow_M05" : "FwRule_Updated", titleIsKey: false, validate: Problem);
    }

    /// <summary>
    ///     매크로를 고르면 프로토콜·포트는 매크로가 정한다 — 웹 UI 처럼 그 칸들은 보내지 않는다.
    ///     ICMP 유형은 ICMP 프로토콜일 때만. 서버는 그 프로토콜을 이름으로만 알아보고, 번호로 적은 유형은 포트 칸으로 받는다.
    /// </summary>
    internal static Dictionary<string, string> RuleForm(IReadOnlyDictionary<string, string> values)
    {
        var form = values.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        form["proto"] = form["proto"].ToLowerInvariant() switch { "1" => "icmp", "58" => "ipv6-icmp", var name => name };
        if (!NoMacro(form))
        {
            form["proto"] = string.Empty;
            form["sport"] = string.Empty;
            form["dport"] = string.Empty;
        }

        if (!IsIcmp(form["proto"])) form["icmp-type"] = string.Empty;
        if (byte.TryParse(form["icmp-type"], out _)) (form["dport"], form["icmp-type"]) = (form["icmp-type"], string.Empty);
        return form;
    }

    /// <summary>서버가 받지 않는 조합.</summary>
    internal static string? Problem(IReadOnlyDictionary<string, string> values)
    {
        if (values["type"] == "forward" && values["action"] == "REJECT") return UiText.T("Sec_ForwardNoReject");

        var portsNeedProto = NoMacro(values) && (values["sport"].Length > 0 || values["dport"].Length > 0) && !HasPorts(values["proto"]);
        return portsNeedProto ? UiText.T("FwRule_PortsNeedProto") : null;
    }

    private static bool NoMacro(IReadOnlyDictionary<string, string> values) => values["macro"].Length == 0;

    // 프로토콜은 이름으로도 번호로도 적을 수 있다
    private static bool HasPorts(string proto) => proto.ToLowerInvariant()
        is "tcp" or "6" or "udp" or "17" or "dccp" or "33" or "sctp" or "132" or "udplite" or "136";

    private static bool IsIcmp(string proto) => proto.ToLowerInvariant() is "icmp" or "1" or "ipv6-icmp" or "icmpv6" or "58";

    internal static string? ProtocolProblem(string proto)
    {
        return ProtocolName().IsMatch(proto) || byte.TryParse(proto, out _) ? null : UiText.T("Sec_ProtoInvalid");
    }

    [GeneratedRegex(@"^[a-z][a-z0-9.+-]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProtocolName();

    // ------------------------------------------------------------ 고를 목록 — 못 읽어도 규칙은 만들 수 있다

    private static async Task<IReadOnlyList<(string, string)>> MacroChoicesAsync(ProxmoxApiClient api)
    {
        var list = new List<(string, string)> { ("", "FwRule_NoMacro") };
        try
        {
            list.AddRange((await api.Firewall.MacrosAsync())
                .Select(m => (Value(m, "macro"), $"{Value(m, "macro")} - {Value(m, "descr")}"))
                .Where(m => m.Item1.Length > 0)
                .OrderBy(m => m.Item1, StringComparer.OrdinalIgnoreCase));
        }
        catch (ProxmoxApiException)
        {
        }

        return list;
    }

    /// <summary>출발지·목적지에 쓸 수 있는 별칭·IP 집합(웹 UI 의 IPRefSelector).</summary>
    private static async Task<IReadOnlyList<(string, string)>> RefChoicesAsync(ProxmoxApiClient api, FirewallScope scope)
    {
        try
        {
            return (await api.Firewall.RefsAsync(scope)).Select(RefChoice).OrderBy(r => r.Item1.TrimStart('+'), StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (ProxmoxApiException)
        {
            return [];
        }
    }

    /// <summary>같은 이름이 데이터센터와 게스트에 다 있을 수 있어 범위를 붙인다. 범위를 알려 주지 않는 서버에서는 준 그대로.</summary>
    internal static (string, string) RefChoice(IReadOnlyDictionary<string, string> found)
    {
        var (isSet, scope) = (Value(found, "type") == "ipset", Value(found, "scope"));
        var place = scope switch
        {
            "dc" => UiText.T("DcWindow_Title"),
            "guest" => UiText.T("Table_Guest"),
            _ => scope.ToUpperInvariant()
        };
        return (scope.Length > 0 ? $"{(isSet ? "+" : "")}{scope}/{Value(found, "name")}" : Value(found, "ref"),
            string.Join(" · ", new[] { UiText.T(isSet ? "DcFirewall_IpSets" : "DcFirewall_Aliases"), place, Value(found, "comment") }
                .Where(part => part.Length > 0)));
    }
}
