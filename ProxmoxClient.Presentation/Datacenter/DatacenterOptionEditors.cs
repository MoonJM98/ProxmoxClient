using System.Globalization;
using System.Text.RegularExpressions;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     데이터센터 옵션의 여러 칸 편집기(웹 UI dc/OptionView.js) — 서버는 GET 에서 객체로 주고 PUT 에서는
///     <c>key=value,...</c> 문자열을 받으므로, 칸으로 나눠 고친 뒤 그 형식으로 다시 모은다. 모두 비우면 삭제(기본값).
/// </summary>
internal static partial class DatacenterOptionEditors
{
    private const int KibPerMib = 1024;

    [GeneratedRegex("^http://.*$")]
    private static partial Regex HttpProxyPattern();

    [GeneratedRegex(@"^[\w+.\-]+@[\w\-]+(\.[\w\-]+)*$")]
    private static partial Regex EmailPattern();

    /// <summary>유니캐스트(첫 바이트 짝수) 접두사 1~3바이트 — 웹 UI MacPrefix 검사와 같다.</summary>
    [GeneratedRegex("^[a-f0-9][02468ace](?::[a-f0-9]{2}){0,2}:?$", RegexOptions.IgnoreCase)]
    private static partial Regex MacPrefixPattern();

    private static string V(IReadOnlyDictionary<string, string> values, string key)
    {
        return values.TryGetValue(key, out var v) ? v.Trim() : string.Empty;
    }

    private static IReadOnlyDictionary<string, string> One(string key, string value)
    {
        return new Dictionary<string, string> { [key] = value };
    }

    /// <summary>
    ///     원래 값에 편집한 키만 바꿔 넣는다 — 빈 칸은 빼고, 이 편집기가 모르는 하위 키(새 서버 버전의 옵션)는
    ///     그대로 둔다. 모두 비면 빈 문자열(→ 삭제).
    /// </summary>
    private static string Merge(string raw, params (string Key, string Value)[] parts)
    {
        return PropertyString.Parse(raw)
            .With(parts.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)))
            .Format();
    }

    /// <summary>
    ///     목록에 보일 한 줄 — 하위 설정을 읽기 쉬운 글로 이어 붙인다. 이 편집기가 모르는 것(null)은 적힌 그대로, 빈 글은 뺀다.
    /// </summary>
    private static string Summary(string raw, string? defaultKey, Func<string, string, string?> text)
    {
        return string.Join(" · ", PropertyString.Parse(raw, defaultKey).Items
            .Select(item => text(item.Key, item.Value) ?? $"{item.Key}={item.Value}").Where(t => t.Length > 0));
    }

    /// <summary>고르는 값의 이름 — 목록에 없는 값은 그대로.</summary>
    private static string Name((string Value, string Label)[] choices, string value)
    {
        return Array.Find(choices, c => c.Value == value) is { Label: { } label } ? UiText.T(label) : value;
    }

    private static string WhenOn(string labelKey, string value)
    {
        return value == "1" ? UiText.T(labelKey) : string.Empty;
    }

    /// <summary>한 칸짜리 글자 입력 + 형식 검사(비우면 삭제).</summary>
    public static OptionEditor Checked(string key, string labelKey, Func<string, bool> isValid, string errorKey,
        string? hintKey = null, NumberRange? number = null)
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            [
                new FormField { Key = key, LabelKey = labelKey, Initial = raw, Trim = true,
                    Hint = hintKey is null ? null : UiText.T(hintKey), Number = number }
            ],
            Validate = values => V(values, key) is { Length: > 0 } v && !isValid(v) ? UiText.T(errorKey) : null,
            Build = (values, _) => One(key, V(values, key))
        };
    }

    public static OptionEditor HttpProxy()
    {
        return Checked("http_proxy", "DcOptions_HttpProxy", v => HttpProxyPattern().IsMatch(v), "DcOpt_BadProxy",
            "DcOpt_ProxyHint");
    }

    public static OptionEditor EmailFrom()
    {
        return Checked("email_from", "DcOptions_EmailFrom", v => EmailPattern().IsMatch(v), "DcOpt_BadEmail",
            "DcOpt_EmailHint");
    }

    public static OptionEditor MacPrefix()
    {
        return Checked("mac_prefix", "DcOptions_MacPrefix", v => MacPrefixPattern().IsMatch(v), "DcOpt_BadMacPrefix",
            "DcOpt_MacPrefixHint");
    }

    public static OptionEditor MaxWorkers()
    {
        return Checked("max_workers", "DcOptions_MaxWorkers", v => int.TryParse(v, out var n) && n >= 1,
            "DcOpt_BadMaxWorkers", "DcOpt_MaxWorkersHint", new NumberRange(1));
    }

    private static readonly (string Value, string Label)[] Transports = [("secure", "Lk_Encrypted"), ("insecure", "Lk_NotEncrypted")];

    /// <summary>이전·복제 네트워크 — type(secure/insecure) + network(CIDR). 예: type=secure,network=10.1.0.0/24</summary>
    public static OptionEditor MigrationLike(string key, string labelKey)
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw, "type");
                return
                [
                    new FormField { Key = "type", LabelKey = "DcOpt_MigrationType", Kind = FormFieldKind.Choice,
                        Initial = p.Get("type"),
                        Choices = [("", "DcOptions_Default"), .. Transports] },
                    new FormField { Key = "network", LabelKey = "DcOpt_Network", Initial = p.Get("network"),
                        Trim = true, Hint = UiText.T("DcOpt_NetworkHint") }
                ];
            },
            Validate = values => V(values, "network") is { Length: > 0 } n && !n.Contains('/')
                ? UiText.T("Wz_NeedCidr")
                : null,
            Build = (values, raw) => One(key, Merge(raw,
                ("type", V(values, "type")), ("network", V(values, "network")))),
            Display = raw => Summary(raw, "type", (name, value) => name switch
            {
                "type" => Name(Transports, value),
                "network" => value,
                _ => null
            })
        };
    }

    private static readonly (string Value, string Label)[] ShutdownPolicies =
    [
        ("conditional", "Lk_HaConditional"), ("freeze", "Lk_HaFreeze"), ("failover", "Lk_HaFailover"), ("migrate", "Lk_HaMigrate")
    ];

    /// <summary>HA 종료 정책 — shutdown_policy=freeze|failover|migrate|conditional.</summary>
    public static OptionEditor Ha()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            [
                new FormField { Key = "shutdown_policy", LabelKey = "DcOpt_ShutdownPolicy",
                    Kind = FormFieldKind.Choice,
                    Initial = PropertyString.Parse(raw, "shutdown_policy").Get("shutdown_policy"),
                    Choices = [("", "DcOpt_PolicyDefault"), .. ShutdownPolicies] }
            ],
            Build = (values, raw) => One("ha", Merge(raw, ("shutdown_policy", V(values, "shutdown_policy")))),
            Display = raw => Summary(raw, "shutdown_policy", (name, value) => name == "shutdown_policy" ? Name(ShutdownPolicies, value) : null)
        };
    }

    private static readonly (string Value, string Label)[] Schedulers =
        [("basic", "Lk_CrsBasic"), ("static", "Lk_CrsStatic"), ("dynamic", "Lk_CrsDynamic")];

    /// <summary>클러스터 자원 배치(CRS) — ha=basic|static, ha-rebalance-on-start. dynamic 은 새 서버만 받아, 이미 쓰는 곳에서만 보인다.</summary>
    public static OptionEditor Crs()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw, "ha");
                return
                [
                    new FormField { Key = "ha", LabelKey = "DcOpt_CrsHa", Kind = FormFieldKind.Choice,
                        Initial = p.Get("ha"),
                        Choices = [("", "DcOpt_CrsDefault"), .. Schedulers.Where(s => s.Value != "dynamic" || p.Get("ha") == s.Value)] },
                    new FormField { Key = "ha-rebalance-on-start", LabelKey = "DcOpt_CrsRebalance",
                        Kind = FormFieldKind.Bool, Initial = p.IsOn("ha-rebalance-on-start") ? "1" : "0" }
                ];
            },
            Build = (values, raw) => One("crs", Merge(raw, ("ha", V(values, "ha")),
                ("ha-rebalance-on-start", V(values, "ha-rebalance-on-start") == "1" ? "1" : ""))),
            Display = raw => Summary(raw, "ha", (name, value) => name switch
            {
                "ha" => Name(Schedulers, value),
                "ha-rebalance-on-start" => WhenOn("DcOpt_CrsRebalance", value),
                _ => null
            })
        };
    }

    private static readonly string[] BwlimitKeys = ["default", "restore", "migration", "clone", "move"];

    private static string BwlimitLabel(string key)
    {
        return key switch
        {
            "restore" => "DcOpt_Bw_restore",
            "migration" => "DcOpt_Bw_migration",
            "clone" => "DcOpt_Bw_clone",
            "move" => "DcOpt_Bw_move",
            _ => "DcOpt_Bw_default"
        };
    }

    /// <summary>대역폭 제한 — 화면은 MiB/s, 서버는 KiB/s 정수(웹 UI 와 같다).</summary>
    public static OptionEditor Bwlimit()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw);
                return BwlimitKeys.Select(k => new FormField
                {
                    Key = k, LabelKey = BwlimitLabel(k), Trim = true, Hint = "MiB/s", Number = new NumberRange(0, Decimals: true),
                    Initial = Mib(p.Get(k))
                }).ToList();
            },
            Validate = values => BwlimitKeys.All(k => V(values, k).Length == 0 || ParseMib(V(values, k)) is > 0)
                ? null
                : UiText.T("DcOpt_BadBwlimit"),
            Build = (values, raw) => One("bwlimit", Merge(raw, BwlimitKeys.Select(k => (k, Kib(V(values, k), PropertyString.Parse(raw).Get(k)))).ToArray())),
            Display = raw => Summary(raw, null, (name, value) =>
                BwlimitKeys.Contains(name) && Mib(value) is { Length: > 0 } mib ? $"{UiText.T(BwlimitLabel(name))} {mib} MiB/s" : null)
        };

        static string Mib(string kib) => long.TryParse(kib, out var value)
            ? (value / (double)KibPerMib).ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;

        // 보이는 값은 반올림한 것이라, 고치지 않은 칸은 서버의 값을 그대로 보낸다
        static string Kib(string text, string before) => text == Mib(before) ? before
            : ParseMib(text) is { } mib ? ((long)Math.Round(mib * KibPerMib)).ToString(CultureInfo.InvariantCulture) : string.Empty;
    }

    private static double? ParseMib(string text)
    {
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static readonly (string Key, string LabelKey, string? HintKey)[] NextIdRules =
        [("unique", "Dc2_NextIdUnique", null), ("enforce", "Dc2_NextIdEnforce", "Dc2_NextIdEnforceHint")];

    /// <summary>새 게스트에 권할 번호 — lower 부터 upper 앞까지.</summary>
    /// <param name="rules">서버가 번호 규칙(unique·enforce)을 아는가 — 9.3 부터.</param>
    public static OptionEditor NextId(bool rules = false)
    {
        const long Min = 100, Max = 1_000_000_000;
        const string DefaultLower = "100", DefaultUpper = "1000000";
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw);
                return
                [
                    new FormField { Key = "lower", LabelKey = "DcOpt_NextIdLower", Initial = p.Get("lower"),
                        Trim = true, Hint = UiText.T("Lk_DefaultIs", DefaultLower), Number = new NumberRange(Min, Max) },
                    new FormField { Key = "upper", LabelKey = "DcOpt_NextIdUpper", Initial = p.Get("upper"),
                        Trim = true, Hint = UiText.T("Lk_DefaultIs", DefaultUpper), Number = new NumberRange(Min, Max) },
                    .. rules ? NextIdRules.Select(rule => new FormField
                    {
                        Key = rule.Key, LabelKey = rule.LabelKey, Kind = FormFieldKind.Bool, Initial = p.IsOn(rule.Key) ? "1" : "0",
                        Hint = rule.HintKey is { } hint ? UiText.T(hint) : null
                    }) : []
                ];
            },
            Validate = values =>
            {
                long? Num(string k) => long.TryParse(V(values, k), out var n) ? n : null;
                var lower = Num("lower");
                var upper = Num("upper");
                if ((V(values, "lower").Length > 0 && lower is not (>= Min and <= Max))
                    || (V(values, "upper").Length > 0 && upper is not (>= Min and <= Max)))
                    return UiText.T("DcOpt_BadNextId", Min, Max);
                return (lower ?? long.Parse(DefaultLower)) >= (upper ?? long.Parse(DefaultUpper)) ? UiText.T("DcOpt_NextIdOrder") : null; // 상한은 범위에 들지 않는다
            },
            Build = (values, raw) => One("next-id", Merge(raw,
            [
                ("lower", V(values, "lower")), ("upper", V(values, "upper")),
                .. rules ? NextIdRules.Select(rule => (rule.Key, V(values, rule.Key) == "1" ? "1" : "")) : []
            ])),
            Display = raw => Summary(raw, null, (name, value) => name switch
            {
                "lower" => $"{value} ~ {PropertyString.Parse(raw).Get("upper", DefaultUpper)}",
                "upper" => PropertyString.Parse(raw).Has("lower") ? "" : $"{DefaultLower} ~ {value}",
                _ => Array.Find(NextIdRules, rule => rule.Key == name) is { LabelKey: { } label } ? WhenOn(label, value) : null
            })
        };
    }
}
