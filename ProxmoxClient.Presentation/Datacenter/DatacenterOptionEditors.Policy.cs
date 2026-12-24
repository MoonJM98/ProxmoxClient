using System.Globalization;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>API 토큰 정책·방화벽 로그 속도 제한 편집기.</summary>
internal static partial class DatacenterOptionEditors
{
    private static readonly (string Key, string LabelKey)[] TokenRules =
    [
        ("default-to-max-lifetime", "Dc2_TokenUsesMax"), ("require-expiry", "Dc2_TokenNeedsExpiry"),
        ("disallow-expiry-extension", "Dc2_TokenNoExtension"), ("allow-extension-on-regenerate", "Dc2_TokenExtendsOnRegenerate"),
        ("require-privilege-separation", "Dc2_TokenNeedsPrivsep")
    ];

    /// <summary>API 토큰 정책 — 최대 유효 기간은 서버가 초로 갖고 있고, 화면에서는 일로 고친다.</summary>
    public static OptionEditor TokenPolicy()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw);
                return
                [
                    new FormField
                    {
                        Key = "max-lifetime", LabelKey = "Dc2_TokenMaxDays", Initial = Days(p.Get("max-lifetime")), Trim = true,
                        Number = new NumberRange(0.01, Decimals: true), Hint = UiText.T("Dc2_TokenMaxDaysHint")
                    },
                    .. TokenRules.Select(rule => new FormField
                    {
                        Key = rule.Key, LabelKey = rule.LabelKey, Kind = FormFieldKind.Bool, Initial = p.IsOn(rule.Key) ? "1" : "0",
                        VisibleWhen = values => rule.Key switch
                        {
                            "default-to-max-lifetime" => HasMax(values),
                            "require-expiry" => !HasMax(values), // 최대 기간이 있으면 늘 필요하다
                            "allow-extension-on-regenerate" => V(values, "disallow-expiry-extension") == "1",
                            _ => true
                        }
                    })
                ];
            },
            Build = (values, raw) => One("token-policy", Merge(raw,
            [
                ("max-lifetime", Seconds(V(values, "max-lifetime"), PropertyString.Parse(raw).Get("max-lifetime"))),
                .. TokenRules.Select(rule => (rule.Key, V(values, rule.Key) == "1" || rule.Key == "require-expiry" && HasMax(values) ? "1" : ""))
            ])),
            Display = raw => Summary(raw, null, (name, value) =>
                name == "max-lifetime" ? $"{UiText.T("Dc2_TokenMaxDays")} {Days(value)}"
                : Array.Find(TokenRules, rule => rule.Key == name) is { LabelKey: { } label } ? WhenOn(label, value) : null)
        };

        static bool HasMax(IReadOnlyDictionary<string, string> values) => V(values, "max-lifetime").Length > 0;

        // 하루보다 짧은 기간이 0 으로 보이지 않게 올림
        static string Days(string seconds) => long.TryParse(seconds, out var value)
            ? (Math.Ceiling(value / 864.0) / 100).ToString(CultureInfo.InvariantCulture)
            : string.Empty;

        // 보이는 값은 올림한 것이라, 고치지 않았으면 서버의 값을 그대로 보낸다
        static string Seconds(string days, string before) => days == Days(before) ? before
            : days.Length == 0 ? string.Empty
            : Math.Round(double.Parse(days, CultureInfo.InvariantCulture) * 86400).ToString(CultureInfo.InvariantCulture);
    }

    private static readonly string[] RateUnits = ["second", "minute", "hour", "day"];

    /// <summary>방화벽 로그 속도 제한 — [enable=]1|0, rate=수/기간, burst=한꺼번에 허용할 수.</summary>
    public static OptionEditor LogRateLimit()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var (on, count, unit, burst) = Read(raw);
                Func<IReadOnlyDictionary<string, string>, bool> whenOn = values => V(values, "enable") == "1";
                return
                [
                    new FormField { Key = "enable", LabelKey = "DcFirewall_LogRateLimit", Kind = FormFieldKind.Bool, Initial = on ? "1" : "0" },
                    new FormField { Key = "rate", LabelKey = "Dc2_LogRate", Initial = count, Required = true, Trim = true, Number = new NumberRange(1), VisibleWhen = whenOn },
                    new FormField { Key = "unit", LabelKey = "Dc2_LogRateUnit", Kind = FormFieldKind.Choice, Initial = unit,
                        Choices = [.. RateUnits.Select(u => (u, "Dc2_Per_" + u))], VisibleWhen = whenOn },
                    new FormField { Key = "burst", LabelKey = "Dc2_LogBurst", Initial = burst, Required = true, Trim = true, Number = new NumberRange(1), VisibleWhen = whenOn }
                ];
            },
            Build = (values, raw) => One("log_ratelimit", (V(values, "enable") == "1"
                ? PropertyString.Parse(raw, "enable").With([new("enable", "1"), new("rate", $"{V(values, "rate")}/{V(values, "unit")}"), new("burst", V(values, "burst"))])
                : PropertyString.Parse(raw, "enable").With("enable", "0")).Format()),
            Display = raw => Read(raw) is var (on, count, unit, burst) && on
                ? UiText.T("Dc2_LogRateText", count, UiText.T("Dc2_Per_" + unit), burst)
                : UiText.T("DcOpt_NoLimit")
        };

        // 빠진 것은 서버가 쓰는 기본값
        static (bool On, string Count, string Unit, string Burst) Read(string raw)
        {
            var p = PropertyString.Parse(raw, "enable");
            var rate = p.Get("rate", "1/second").Split('/');
            return (p.IsOn("enable", fallback: true), rate[0], rate[^1], p.Get("burst", "5"));
        }
    }
}
