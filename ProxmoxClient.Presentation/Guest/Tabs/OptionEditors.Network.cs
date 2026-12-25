using System.Net.Sockets;
using ProxmoxClient.Presentation.Create;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest.Tabs;

/// <summary>옵션 편집기 — CT 기능과 Cloud-Init IP 설정.</summary>
internal static partial class OptionEditors
{
    // ------------------------------------------------------------ CT 기능 (features)

    /// <summary>
    ///     CT 기능 — keyctl 은 비특권 CT 만, NFS·CIFS 마운트는 특권 CT 만 쓸 수 있다(웹 UI 와 같이 해당 칸만 보인다).
    ///     창에 없는 기능과 마운트 종류는 원래 값 그대로 남는다.
    /// </summary>
    public static OptionEditor Features(string key)
    {
        return new OptionEditor
        {
            Fields = (raw, config) =>
            {
                var p = PropertyString.Parse(raw);
                var mounts = MountTypes(p);
                var unprivileged = config.GetValueOrDefault("unprivileged") == "1";
                var fields = new List<FormField>();
                if (unprivileged) fields.Add(Check("keyctl", "Features_Keyctl", p.IsOn("keyctl"), UiText.T("Gs_KeyctlHint")));
                fields.Add(Check("nesting", "Features_Nesting", p.IsOn("nesting"), UiText.T("Gs_NestingHint")));
                if (!unprivileged)
                {
                    fields.Add(Check("nfs", "Features_Nfs", mounts.Contains("nfs")));
                    fields.Add(Check("cifs", "Features_Cifs", mounts.Contains("cifs")));
                }

                fields.Add(Check("fuse", "Features_Fuse", p.IsOn("fuse")));
                fields.Add(Check("mknod", "Features_Mknod", p.IsOn("mknod"), UiText.T("Features_Experimental")));
                return fields;
            },
            Build = (values, raw) => One(key, FormatFeatures(raw, values)),
            Display = FeatureNames
        };
    }

    /// <summary>켠 기능의 이름 — 창에 없는 것은 서버 값 그대로.</summary>
    internal static string FeatureNames(string raw)
    {
        var features = PropertyString.Parse(raw);
        var names = features.Items.Where(item => item.Key != "mount" && item.Value != "0")
            .Select(item => item.Key switch
            {
                "nesting" => UiText.T("Features_Nesting"),
                "keyctl" => UiText.T("Features_Keyctl"),
                "fuse" => UiText.T("Features_Fuse"),
                "mknod" => UiText.T("Features_Mknod"),
                _ => $"{item.Key}={item.Value}"
            })
            .Concat(MountTypes(features).Select(type => type switch
            {
                "nfs" => UiText.T("Features_Nfs"),
                "cifs" => UiText.T("Features_Cifs"),
                _ => $"mount={type}"
            }));
        return string.Join(", ", names) is { Length: > 0 } on ? on : UiText.T("Common_None");
    }

    private static FormField Check(string key, string labelKey, bool on, string? hint = null)
    {
        return new FormField
        {
            Key = key, LabelKey = labelKey, Kind = FormFieldKind.Bool, Initial = on ? "1" : "0", Hint = hint
        };
    }

    private static List<string> MountTypes(PropertyString features)
    {
        return features.Get("mount").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    /// <summary>바꾼 칸만 바꾼 features.</summary>
    internal static string FormatFeatures(string raw, IReadOnlyDictionary<string, string> values)
    {
        var features = PropertyString.Parse(raw);
        foreach (var key in new[] { "fuse", "keyctl", "mknod", "nesting" })
            if (values.TryGetValue(key, out var on) && (on == "1") != features.IsOn(key)) features = features.With(key, on == "1" ? "1" : null);

        var mounts = MountTypes(features);
        var types = new[] { "nfs", "cifs" }.Where(values.ContainsKey).ToList(); // 특권 CT 만 칸이 있다
        if (types.Exists(type => (values[type] == "1") != mounts.Contains(type)))
            features = features.With("mount", string.Join(';', mounts.Except(types).Concat(types.Where(type => values[type] == "1"))));
        return features.Format();
    }

    // ------------------------------------------------------------ Cloud-Init IP 설정 (ipconfigN)

    /// <summary>
    ///     네트워크 장치 하나의 IP 설정 — IPv4 는 고정/DHCP, IPv6 는 고정/DHCP/SLAAC.
    ///     저장 순서 ip, gw, ip6, gw6 (빈 값 제외). 모두 비면 삭제.
    /// </summary>
    public static OptionEditor IpConfig(string key)
    {
        return new OptionEditor
        {
            Fields = (raw, _) => IpFields(PropertyString.Parse(raw), "Gs_CloudInitIpHint"),
            Validate = values => V(values, "gw").Length > 0 && V(values, "ip").Length == 0
                                 || V(values, "gw6").Length > 0 && V(values, "ip6").Length == 0
                ? UiText.T("Gs_GatewayNeedsIp")
                : null,
            Build = (values, _) => One(key, FormatIpConfig(values))
        };
    }

    /// <summary>IPv4·IPv6 칸 — 고정일 때만 주소와 게이트웨이를 적는다. CT 네트워크 창도 쓴다.</summary>
    /// <param name="hintKey">주소 칸의 안내 — {0} 에 예가 들어간다.</param>
    internal static IReadOnlyList<FormField> IpFields(PropertyString p, string hintKey)
    {
        return
        [
            Mode("v4", "IpConfig_V4Mode", "ip", [("static", "IpConfig_Static"), ("dhcp", "DHCP")]),
            Address("v4", "ip", "IpConfig_V4Cidr", AddressFamily.InterNetwork),
            Gateway("v4", "gw", "IpConfig_V4Gateway", AddressFamily.InterNetwork),
            Mode("v6", "IpConfig_V6Mode", "ip6", [("static", "IpConfig_Static"), ("dhcp", "DHCP"), ("auto", "SLAAC")]),
            Address("v6", "ip6", "IpConfig_V6Cidr", AddressFamily.InterNetworkV6),
            Gateway("v6", "gw6", "IpConfig_V6Gateway", AddressFamily.InterNetworkV6)
        ];

        FormField Mode(string key, string labelKey, string ip, IReadOnlyList<(string Value, string Label)> modes) => new()
        {
            Key = key, LabelKey = labelKey, Kind = FormFieldKind.Choice, Choices = modes,
            Initial = modes.Any(mode => mode.Value == p.Get(ip)) ? p.Get(ip) : "static"
        };

        FormField Address(string mode, string key, string labelKey, AddressFamily family) => new()
        {
            Key = key, LabelKey = labelKey, Initial = p.Get(key) is "dhcp" or "auto" ? "" : p.Get(key),
            Hint = UiText.T(hintKey, WizardChecks.CidrExample(family)), VisibleWhen = values => V(values, mode) == "static",
            Check = ip => ip == "manual" ? null : WizardChecks.Cidr(ip, family) // manual(게스트 안에서 직접 정함)은 서버가 받는다
        };

        FormField Gateway(string mode, string key, string labelKey, AddressFamily family) => new()
        {
            Key = key, LabelKey = labelKey, Initial = p.Get(key), VisibleWhen = values => V(values, mode) == "static",
            Check = gateway => WizardChecks.Gateway(gateway, family)
        };
    }

    internal static string FormatIpConfig(IReadOnlyDictionary<string, string> values)
    {
        var v4Static = V(values, "v4") != "dhcp";
        var v6Mode = V(values, "v6");
        var v6Static = v6Mode is not ("dhcp" or "auto");
        var parts = new List<(string, string)>
        {
            ("ip", v4Static ? V(values, "ip") : "dhcp"),
            ("gw", v4Static ? V(values, "gw") : ""),
            ("ip6", v6Static ? V(values, "ip6") : v6Mode),
            ("gw6", v6Static ? V(values, "gw6") : "")
        };
        return string.Join(',', parts.Where(p => p.Item2.Length > 0).Select(p => $"{p.Item1}={p.Item2}"));
    }
}
