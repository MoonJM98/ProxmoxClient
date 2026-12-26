using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Datacenter;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>
///     휴대폰 카드의 글(<see cref="TableColumn.MobileText" />) — 표에서는 열 이름이 뜻을 알려 주지만 카드에는 값만 남아,
///     이름 없는 숫자와 서버의 말을 풀어 쓴다.
/// </summary>
internal static partial class CardText
{
    /// <summary>열 이름과 함께 — "태그 100", "만료 2027-10-19 13:32".</summary>
    public static Func<Row, string> Named(string key, string headerKey, Func<string, string>? format = null)
    {
        return row =>
        {
            var text = format is null ? Value(row, key) : format(Value(row, key));
            return text.Length > 0 ? $"{UiText.T(headerKey)} {text}" : string.Empty;
        };
    }

    /// <summary>쉼표로 붙어 온 목록 — 줄이 바뀔 자리를 둔다.</summary>
    public static Func<Row, string> Listed(string key)
    {
        return row => string.Join(", ", Split(Value(row, key)));
    }

    private static string[] Split(string list)
    {
        return list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static string Joined(params string[] parts)
    {
        return string.Join(" · ", parts.Where(part => part.Length > 0));
    }

    // ------------------------------------------------------------ 데이터센터

    /// <summary>리소스 매핑 — 첫 노드의 장치와 나머지 개수.</summary>
    public static string Mapping(Row row)
    {
        var devices = MappingActions.Devices(Value(row, "map"));
        return devices.Count > 1 ? UiText.T("Mb_AndMore", devices[0], devices.Count - 1) : devices.FirstOrDefault(string.Empty);
    }

    /// <summary>일정 — 서버의 말 대신 입력 창에서 고르는 이름으로.</summary>
    public static string Schedule(Row row)
    {
        return ScheduleField.NameOf(Value(row, "schedule"));
    }

    /// <summary>번호 목록 → "101 db-01 외 1" — 지워졌거나 볼 권한이 없는 게스트는 번호만.</summary>
    public static string Guests(string vmids, IReadOnlyDictionary<string, PveResource>? known)
    {
        var ids = Split(vmids);
        var first = ids.FirstOrDefault(string.Empty);
        if (known?.GetValueOrDefault(first) is { } guest) first = $"{first} {guest.Name}";
        return ids.Length > 1 ? UiText.T("Mb_AndMore", first, ids.Length - 1) : first;
    }

    public static string Replication(Row row)
    {
        return $"{Value(row, "source")} → {Value(row, "target")}";
    }

    /// <summary>클러스터 로그 — 작업 번호(UPID) 대신 어떤 작업인지.</summary>
    public static string LogMessage(Row row)
    {
        var text = Upid().Replace(Value(row, "msg"), match =>
        {
            var task = ProxmoxApiClient.ParseUpid(match.Value);
            var key = "TaskType_" + task.Type;
            return Joined(UiText.T(key) is var name && name == key ? task.Type : name, task.Id);
        });
        return text.StartsWith("starting task ", StringComparison.Ordinal) ? UiText.T("Mb_LogTaskStart", text["starting task ".Length..])
            : text.StartsWith("end task ", StringComparison.Ordinal) ? UiText.T("Mb_LogTaskEnd", text["end task ".Length..])
            : text;
    }

    [GeneratedRegex(@"UPID:\S+")]
    private static partial Regex Upid();

    // ------------------------------------------------------------ 접근 제어

    /// <summary>만료가 지난 사용자의 상태 낱말 — 아니면 비워 사용·사용 안 함을 그대로 보인다.</summary>
    public static string Expired(Row row)
    {
        return long.TryParse(Value(row, "expire"), out var at) && at > 0 && at < DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            ? "expired"
            : string.Empty;
    }

    /// <summary>다음 실행 — 꺼진 작업은 뺀다(카드에는 '사용 안 함' 칩이 있다).</summary>
    public static string NextRun(Row row)
    {
        return long.TryParse(Value(row, "next-run"), out _) ? Named("next-run", "Table_NextRun", TableFormats.NextRun)(row) : string.Empty;
    }

    public static string Role(Row row)
    {
        return Value(row, "roleid");
    }

    public static string AclPropagate(Row row)
    {
        return Value(row, "propagate") == "0" ? UiText.T("Mb_AclHere") : string.Empty;
    }

    /// <summary>역할의 권한 — 기본 제공 역할은 이름이 뜻을 알려 주므로 개수만.</summary>
    public static string Privileges(Row row)
    {
        var names = Value(row, "privs").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        var count = UiText.T("Mb_PrivCount", names.Length);
        return Value(row, "special") == "1" ? Joined(UiText.T("Table_BuiltIn"), count) : Joined(count, string.Join(", ", names));
    }

    /// <summary>인증 영역의 종류 — 내장 영역(pam·pve)은 서버의 설명이 같은 말이라 설명이 없을 때만.</summary>
    public static string RealmKind(Row row)
    {
        var type = Value(row, "type");
        return type is "pam" or "pve" && Value(row, "comment").Length > 0 ? string.Empty : RealmActions.TypeName(type);
    }

    public static string RealmTfa(Row row)
    {
        return PropertyString.Parse(Value(row, "tfa"), "type").Get("type") switch
        {
            "" => string.Empty,
            "oath" => UiText.T("Mb_TfaRequired", "TOTP"),
            "yubico" => UiText.T("Mb_TfaRequired", "Yubico"),
            var other => UiText.T("Mb_TfaRequired", other)
        };
    }

    /// <summary>2단계 인증의 설명 — 복구 키는 서버가 종류를 그대로 적어 둔다.</summary>
    public static string TfaDescription(Row row)
    {
        return Value(row, "type") == "recovery" ? string.Empty : Value(row, "description");
    }

    // ------------------------------------------------------------ 방화벽

    /// <summary>규칙의 차례·동작·방향 — "#2 ACCEPT · 수신", "#3 보안 그룹 web".</summary>
    public static string FirewallTitle(Row row)
    {
        var place = $"#{Value(row, "pos")}";
        var action = Value(row, "action");
        return Value(row, "type") switch
        {
            "group" => $"{place} {UiText.T("FwRule_SecurityGroup")} {action}",
            "in" => Joined($"{place} {action}", UiText.T("Sec_FwIn")),
            "out" => Joined($"{place} {action}", UiText.T("Sec_FwOut")),
            "forward" => Joined($"{place} {action}", UiText.T("Sec_FwForward")),
            _ => $"{place} {action}"
        };
    }

    /// <summary>규칙의 조건 — "출발 10.0.0.0/8 → 목적 dmz · tcp/22 · 인터페이스 net0 · 설명".</summary>
    public static string FirewallRule(Row row)
    {
        var addresses = string.Join(" → ", new[] { ("source", "Mb_FwFrom"), ("dest", "Mb_FwTo") }
            .Where(end => Value(row, end.Item1).Length > 0).Select(end => UiText.T(end.Item2, Value(row, end.Item1))));
        var port = Value(row, "dport") + Value(row, "icmp-type"); // ICMP 는 포트 대신 유형이 있다
        var protocol = Value(row, "proto") + (port.Length > 0 ? "/" + port : string.Empty);
        return Joined(addresses, Value(row, "macro"), protocol, Named("sport", "FwRule_SourcePort")(row),
            Named("iface", "FwRule_Iface")(row), Value(row, "comment"));
    }
}
