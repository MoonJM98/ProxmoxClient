using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>태그·인증(WebAuthn/U2F)·동의 문구 편집기.</summary>
internal static partial class DatacenterOptionEditors
{
    private static readonly (string Value, string Label)[] Shapes =
        [("full", "DcOpt_ShapeFull"), ("circle", "DcOpt_ShapeCircle"), ("dense", "DcOpt_ShapeDense"), ("none", "DcOpt_ShapeNone")];

    private static readonly (string Value, string Label)[] Orders = [("config", "DcOpt_OrderConfig"), ("alphabetical", "DcOpt_OrderAlpha")];

    /// <summary>태그 모양 — shape, ordering, case-sensitive, color-map(tag:배경[:글자];…).</summary>
    public static OptionEditor TagStyle()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw);
                return
                [
                    new FormField { Key = "shape", LabelKey = "DcOpt_TagShape", Kind = FormFieldKind.Choice,
                        Initial = p.Get("shape"),
                        Choices = [("", "DcOptions_Default"), .. Shapes] },
                    new FormField { Key = "ordering", LabelKey = "DcOpt_TagOrdering", Kind = FormFieldKind.Choice,
                        Initial = p.Get("ordering"),
                        Choices = [("", "DcOptions_Default"), .. Orders] },
                    new FormField { Key = "case-sensitive", LabelKey = "DcOpt_TagCase", Kind = FormFieldKind.Bool,
                        Initial = p.IsOn("case-sensitive") ? "1" : "0" },
                    new FormField { Key = "color-map", LabelKey = "DcOpt_TagColors", Kind = FormFieldKind.TagColors,
                        Initial = p.Get("color-map"), Hint = UiText.T("Lk_TagColorsHint"), Check = TagColors.Problem }
                ];
            },
            Build = (values, raw) => One("tag-style", Merge(raw,
                ("case-sensitive", V(values, "case-sensitive") == "1" ? "1" : ""),
                ("color-map", V(values, "color-map")), ("ordering", V(values, "ordering")),
                ("shape", V(values, "shape")))),
            Display = raw => Summary(raw, null, (name, value) => name switch
            {
                "shape" => $"{UiText.T("DcOpt_TagShape")}: {Name(Shapes, value)}",
                "ordering" => $"{UiText.T("DcOpt_TagOrdering")}: {Name(Orders, value)}",
                "case-sensitive" => WhenOn("DcOpt_TagCase", value),
                "color-map" => $"{UiText.T("DcOpt_TagColors")}: {string.Join(", ", TagColors.Parse(value).Select(c => c.Name))}",
                _ => null
            })
        };
    }

    private static readonly (string Value, string Label)[] TagAccess =
        [("none", "DcOpt_AllowNone"), ("list", "DcOpt_AllowList"), ("existing", "DcOpt_AllowExisting"), ("free", "DcOpt_AllowFree")];

    /// <summary>사용자 태그 권한 — user-allow(none/list/existing/free), user-allow-list(; 구분).</summary>
    public static OptionEditor UserTagAccess()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw);
                return
                [
                    new FormField { Key = "user-allow", LabelKey = "DcOpt_UserAllow", Kind = FormFieldKind.Choice,
                        Initial = p.Get("user-allow"),
                        Choices = [("", "DcOpt_UserAllowDefault"), .. TagAccess] },
                    new FormField { Key = "user-allow-list", LabelKey = "DcOpt_UserAllowList", Trim = true,
                        Initial = p.Get("user-allow-list"), Hint = UiText.T("DcOpt_TagListHint") }
                ];
            },
            Build = (values, raw) => One("user-tag-access", Merge(raw, ("user-allow", V(values, "user-allow")),
                ("user-allow-list", TagList(V(values, "user-allow-list"))))),
            Display = raw => Summary(raw, null, (name, value) => name switch
            {
                "user-allow" => Name(TagAccess, value),
                "user-allow-list" => string.Join(", ", GuestTags.Split(value)),
                _ => null
            })
        };
    }

    /// <summary>등록 태그 — 관리자만 붙일 수 있는 태그 목록(; 구분). GET 은 배열("a, b")로 온다.</summary>
    public static OptionEditor RegisteredTags()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            [
                new FormField { Key = "registered-tags", LabelKey = "DcOpt_RegisteredTags", Trim = true,
                    Initial = TagList(raw), Hint = UiText.T("DcOpt_TagListHint") }
            ],
            Build = (values, _) => One("registered-tags", TagList(V(values, "registered-tags"))),
            Display = raw => string.Join(", ", GuestTags.Split(raw))
        };
    }

    /// <summary>쉼표·세미콜론·공백으로 적은 태그를 서버 형식(;)으로.</summary>
    private static string TagList(string text)
    {
        return string.Join(';', GuestTags.Split(text));
    }

    /// <summary>WebAuthn — rp(이름), origin, id(도메인). 모두 비우면 삭제.</summary>
    /// <param name="host">지금 접속한 주소 — 도메인 이름이면 그것으로 채울 수 있다.</param>
    public static OptionEditor WebAuthn(string host = "")
    {
        var isDomain = Uri.CheckHostName(host) == UriHostNameType.Dns;
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw);
                return
                [
                    new FormField { Key = "rp", LabelKey = "DcOpt_WebAuthnRp", Initial = p.Get("rp") },
                    Origin(p),
                    new FormField
                    {
                        Key = "id", LabelKey = "DcOpt_WebAuthnId", Initial = p.Get("id"),
                        Hint = Lines("DcOpt_WebAuthnIdHint", p.Has("id") ? "Dc2_SecurityIdHint" : null,
                            isDomain ? null : "Dc2_WebAuthnNeedsDomain"),
                        Check = id => Uri.CheckHostName(id) == UriHostNameType.Dns ? null : UiText.T("Dc2_WebAuthnBadId"),
                        Lookup = isDomain ? new FormLookup("Dc2_FillAddress", values => Task.FromResult(new LookupAnswer(null, FillAddress(values)))) : null
                    }
                ];
            },
            Validate = values => (V(values, "rp") + V(values, "origin") + V(values, "id")).Length > 0
                                 && (V(values, "rp").Length == 0 || V(values, "id").Length == 0)
                ? UiText.T("Dc2_WebAuthnNeedsBoth")
                : null,
            Build = (values, raw) => One("webauthn", Merge(raw,
                ("rp", V(values, "rp")), ("origin", V(values, "origin")), ("id", V(values, "id")))),
            Warn = (values, raw) => SecurityIdChange(values, raw, "id", "DcOpt_WebAuthnId"),
            Display = raw => Summary(raw, null, (name, value) => name is "rp" or "origin" or "id" ? value : null)
        };

        IReadOnlyDictionary<string, string> FillAddress(IReadOnlyDictionary<string, string> values) =>
            new Dictionary<string, string> { ["rp"] = host, ["id"] = values["id"].Length > 0 ? values["id"] : host };
    }

    /// <summary>U2F(구형) — appid, origin.</summary>
    public static OptionEditor U2f()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            {
                var p = PropertyString.Parse(raw);
                return
                [
                    new FormField { Key = "appid", LabelKey = "DcOpt_U2fAppId", Initial = p.Get("appid"),
                        Hint = p.Has("appid") ? UiText.T("Dc2_SecurityIdHint") : null },
                    Origin(p)
                ];
            },
            Build = (values, raw) => One("u2f", Merge(raw, ("appid", V(values, "appid")), ("origin", V(values, "origin")))),
            Warn = (values, raw) => SecurityIdChange(values, raw, "appid", "DcOpt_U2fAppId"),
            Display = raw => Summary(raw, null, (name, value) => name is "appid" or "origin" ? value : null)
        };
    }

    private static FormField Origin(PropertyString config)
    {
        return new FormField { Key = "origin", LabelKey = "DcOpt_Origin", Initial = config.Get("origin"), Hint = UiText.T("DcOpt_OriginHint") };
    }

    private static string Lines(params string?[] keys)
    {
        return string.Join('\n', keys.OfType<string>().Select(UiText.T));
    }

    /// <summary>쓰던 ID 를 바꾸거나 지우면 등록해 둔 보안 키·패스키가 모두 맞지 않게 된다. 처음 정할 때는 묻지 않는다.</summary>
    private static string? SecurityIdChange(IReadOnlyDictionary<string, string> values, string raw, string key, string labelKey)
    {
        var (before, after) = (PropertyString.Parse(raw).Get(key), V(values, key));
        return before.Length == 0 || before == after
            ? null
            : UiText.T("Dc2_SecurityIdConfirm", UiText.T(labelKey), before, after.Length > 0 ? after : UiText.T("Dc2_None"));
    }

    private static string DecodeBase64(string raw)
    {
        try
        {
            return raw.Length == 0 ? raw : System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(raw));
        }
        catch (FormatException)
        {
            return raw;
        }
    }

    /// <summary>로그인 동의 문구 — 여러 줄(최대 64KiB, 웹 UI 와 같다).</summary>
    public static OptionEditor ConsentText()
    {
        const int MaxLength = 64 * 1024;
        return new OptionEditor
        {
            Fields = (raw, _) =>
            [
                new FormField { Key = "consent-text", LabelKey = "DcOpt_ConsentText", Kind = FormFieldKind.Multiline,
                    Initial = DecodeBase64(raw) }
            ],
            Validate = values => V(values, "consent-text").Length > MaxLength ? UiText.T("DcOpt_ConsentTooLong") : null,
            // 서버(datacenter.cfg)는 줄 단위 설정이라 여러 줄 글을 base64 로 담는다
            Build = (values, _) => One("consent-text", V(values, "consent-text") is { Length: > 0 } text
                ? Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")))
                : string.Empty),
            Display = raw => DecodeBase64(raw).Split('\n')[0]
        };
    }
}
