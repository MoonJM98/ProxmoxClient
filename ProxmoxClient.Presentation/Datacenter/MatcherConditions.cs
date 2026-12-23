using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     알림 규칙의 조건 — 웹(9.3+)은 expression 하나(JSON 나무)에, 예전에는 match-* 칸들에 둔다. 둘은 함께 쓸 수 없다.
/// </summary>
internal static partial class MatcherConditions
{
    private static readonly string[] Days = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    /// <summary>한 문장으로 — "(월~금 9-17 또는 심각도 경고·오류) 그리고 유형 = 백업". 조건이 없으면 '모든 알림'.</summary>
    public static string Describe(IReadOnlyDictionary<string, string> matcher)
    {
        if (Value(matcher, "expression") is { Length: > 0 } expression) return FromExpression(expression);

        // 목록은 여러 값을 ", " 로 이어 준다
        var parts = new List<string>();
        if (Value(matcher, "match-severity") is { Length: > 0 } severities)
            parts.Add(Severity(severities.Split(',', StringSplitOptions.TrimEntries)));
        parts.AddRange(Value(matcher, "match-field").Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(Field));
        parts.AddRange(Value(matcher, "match-calendar").Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(Schedule));
        if (parts.Count == 0) return UiText.T("Dc2_CondAlways");

        var inverted = Value(matcher, "invert-match") is "1" or "true";
        var text = Join(parts, Value(matcher, "mode") == "any" ? "Dc2_CondOr" : "Dc2_CondAnd", nested: inverted);
        return inverted ? UiText.T("Dc2_CondNot", text) : text;
    }

    /// <summary>모르는 모양이 하나라도 있으면 원문 그대로 — 뜻을 잘못 전하지 않는다.</summary>
    internal static string FromExpression(string expression)
    {
        try
        {
            using var json = JsonDocument.Parse(expression);
            return Sentence(json.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return expression;
        }
    }

    private static string Sentence(JsonElement node, bool nested = false)
    {
        var rule = node.EnumerateObject().Single();
        return rule.Name switch
        {
            "all-of" => Join(Children(rule.Value), "Dc2_CondAnd", nested),
            "any-of" => Join(Children(rule.Value), "Dc2_CondOr", nested),
            "one-of" => UiText.T("Dc2_CondOne", string.Join(" / ", Children(rule.Value))),
            "not" => UiText.T("Dc2_CondNot", Sentence(rule.Value, nested: true)),
            "constant" => UiText.T(rule.Value.GetBoolean() ? "Dc2_CondAlways" : "Dc2_CondNever"),
            "match" => Match(rule.Value),
            _ => throw new FormatException(rule.Name)
        };
    }

    private static List<string> Children(JsonElement nodes)
    {
        var children = nodes.EnumerateArray().Select(node => Sentence(node, nested: true)).ToList();
        return children.Count > 0 ? children : throw new FormatException("empty");
    }

    private static string Match(JsonElement match)
    {
        return match.GetProperty("type").GetString() switch
        {
            "severity" => Severity(Texts(match.GetProperty("severities"))),
            "calendar" => Schedule(match.GetProperty("schedule").GetString()!),
            "field" => match.TryGetProperty("regex", out var regex)
                ? $"{FieldName(match.GetProperty("field").GetString()!)} ~ {regex.GetString()}"
                : FieldIs(match.GetProperty("field").GetString()!, Texts(match.GetProperty("values"))),
            var type => throw new FormatException(type)
        };

        static IEnumerable<string> Texts(JsonElement list) => list.EnumerateArray().Select(text => text.GetString()!);
    }

    /// <summary>여럿을 이을 때만 괄호로 묶는다.</summary>
    private static string Join(IReadOnlyList<string> parts, string joinKey, bool nested)
    {
        var text = string.Join($" {UiText.T(joinKey)} ", parts);
        return nested && parts.Count > 1 ? $"({text})" : text;
    }

    private static string Severity(IEnumerable<string> severities)
    {
        return UiText.T("Dc2_CondSeverity", string.Join("·", severities.Select(SeverityName)));
    }

    public static string SeverityName(string severity)
    {
        return severity is "info" or "notice" or "warning" or "error" or "unknown" ? UiText.T("Dc2_Severity_" + severity) : severity;
    }

    /// <summary>"exact:type=vzdump,fencing" · "regex:hostname=^pve"</summary>
    private static string Field(string condition)
    {
        var (kind, rest) = Cut(condition, ':');
        var (field, value) = Cut(rest, '=');
        return kind == "regex" ? $"{FieldName(field)} ~ {value}" : FieldIs(field, value.Split(','));
    }

    /// <summary>"유형 = 백업, 복제 작업" — 서버는 필드와 유형의 이름을 주지 않는다. 모르는 것은 그대로 보인다.</summary>
    public static string FieldIs(string field, IEnumerable<string> values)
    {
        return $"{FieldName(field)} = {string.Join(", ", field == "type" ? values.Select(TypeName) : values)}";
    }

    private static string FieldName(string field)
    {
        return field switch
        {
            "type" => UiText.T("Table_Type"), "hostname" => UiText.T("DcSdn_Hostname"), "job-id" => UiText.T("DcBackup_JobId"), _ => field
        };
    }

    private static string TypeName(string type)
    {
        return type is "vzdump" or "replication" or "fencing" or "package-updates" or "system-mail" or "multipath"
            ? UiText.T("Dc2_NotifyType_" + type) : type;
    }

    /// <summary>"mon..fri 9-17" → "월~금 9-17"</summary>
    private static string Schedule(string schedule)
    {
        return DayWord().Replace(schedule, day => DayName(Array.IndexOf(Days, day.Value))).Replace("..", "~");
    }

    [GeneratedRegex(@"\b(mon|tue|wed|thu|fri|sat|sun)\b")]
    private static partial Regex DayWord();

    private static string DayName(int day)
    {
        return CultureInfo.CurrentUICulture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((day + 1) % 7));
    }

    private static (string Before, string After) Cut(string text, char separator)
    {
        var at = text.IndexOf(separator);
        return at < 0 ? (text, string.Empty) : (text[..at], text[(at + 1)..]);
    }

    // ------------------------------------------------------------ 고르는 칸과 서버 값

    public static IReadOnlyList<(string, string)> DayChoices => Days.Select((day, i) => (day, DayName(i))).ToList();

    /// <summary>
    ///     "exact:필드=값,값" 줄은 고를 수 있는 "필드=값" 들로, "regex:필드=식" 줄은 "필드=식" 으로.
    ///     고르기로 나타낼 수 없으면(한 필드가 여러 줄 — 모두 맞아야 한다는 뜻) null 이고, 글자로 고친다.
    /// </summary>
    internal static (string Exact, string Regex)? SplitFields(string lines)
    {
        var exact = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var regex = new List<string>();
        foreach (var line in lines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var (kind, rest) = Cut(line, ':');
            var (field, values) = Cut(rest, '=');
            if (kind == "regex") regex.Add(rest);
            else if (kind != "exact" || !exact.TryAdd(field, values.Split(',', StringSplitOptions.TrimEntries))) return null;
        }

        return (string.Join(',', exact.SelectMany(field => field.Value.Select(value => $"{field.Key}={value}"))), string.Join('\n', regex));
    }

    /// <summary>같은 필드의 값은 한 줄에 — 그 가운데 하나면 맞는 조건이 된다.</summary>
    internal static string JoinFields(string exact, string regex)
    {
        var picked = exact.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(pair => Cut(pair, '='))
            .GroupBy(pair => pair.Before, pair => pair.After).Select(field => $"exact:{field.Key}={string.Join(',', field)}");
        var typed = regex.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.StartsWith("regex:", StringComparison.Ordinal) ? line : "regex:" + line);
        return string.Join('\n', picked.Concat(typed));
    }

    /// <summary>요일과 시간대 하나("mon..fri 9-17")면 고르는 칸으로 나눈다 — 그 밖의 모양은 null(글자로 고친다).</summary>
    internal static (string Days, string Time)? SplitSchedule(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return (string.Empty, string.Empty);
        if (words.Length > 2 || text.Contains('\n') || !TimeRange().IsMatch(words[^1])) return null;
        if (words.Length == 1) return (string.Empty, words[0]);

        var days = new List<string>();
        foreach (var part in words[0].Split(','))
        {
            var (first, last) = Cut(part, '.');
            var (from, to) = (Array.IndexOf(Days, first), last.Length == 0 ? Array.IndexOf(Days, first) : Array.IndexOf(Days, last.TrimStart('.')));
            if (from < 0 || to < from) return null;
            days.AddRange(Days[from..(to + 1)]);
        }

        return (string.Join(',', days), words[1]);
    }

    internal static string JoinSchedule(string days, string time)
    {
        var picked = days.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(day => Array.IndexOf(Days, day)).Order().ToList();
        if (picked.Count is 0 or 7) return time;

        var isRange = picked.Count > 2 && picked[^1] - picked[0] == picked.Count - 1;
        var text = isRange ? $"{Days[picked[0]]}..{Days[picked[^1]]}" : string.Join(',', picked.Select(day => Days[day]));
        return $"{text} {(time.Length > 0 ? time : "0:00-23:59")}";
    }

    /// <summary>시간대 칸의 형식 검사 — 틀렸으면 알릴 글.</summary>
    public static string? CheckTime(string time)
    {
        return TimeRange().IsMatch(time) ? null : UiText.T("Dc2_BadTimeRange");
    }

    [GeneratedRegex(@"^([01]?\d|2[0-3])(:[0-5]\d)?-([01]?\d|2[0-3])(:[0-5]\d)?$")]
    private static partial Regex TimeRange();
}
