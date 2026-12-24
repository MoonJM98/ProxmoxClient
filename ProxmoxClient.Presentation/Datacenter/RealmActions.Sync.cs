using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>인증 영역 — 2단계 인증 강제(tfa), 결과 조립, 검사, 동기화.</summary>
internal static partial class RealmActions
{
    private static readonly (string, string)[] TfaTypes =
        [("", "DcRealms_TfaNone"), ("oath", "OATH / TOTP"), ("yubico", "Yubico")];

    /// <summary>영역 전체에 2단계 인증을 강제 — tfa=type=oath,step=30,digits=6 / type=yubico,id=,key=,url=.</summary>
    private static IEnumerable<FormField> TfaFields(string tfa)
    {
        var p = PropertyString.Parse(tfa, "type");
        yield return new FormField { Key = "_tfa", LabelKey = "DcRealms_TfaSection", Kind = FormFieldKind.Section };
        yield return new FormField { Key = "tfa-type", LabelKey = "DcRealms_TfaType", Kind = FormFieldKind.Choice,
            Choices = TfaTypes, Initial = p.Get("type"), Hint = UiText.T("DcRealms_TfaHint") };
        yield return new FormField { Key = "tfa-step", LabelKey = "DcRealms_TfaStep", Initial = p.Get("step"),
            Trim = true, Advanced = true, Hint = UiText.T("DcRealms_TfaStepHint"), Number = new NumberRange(10) };
        yield return new FormField { Key = "tfa-digits", LabelKey = "DcRealms_TfaDigits", Initial = p.Get("digits"),
            Trim = true, Advanced = true, Hint = UiText.T("DcRealms_TfaDigitsHint"), Number = new NumberRange(6, 8) };
        yield return new FormField { Key = "tfa-id", LabelKey = "DcRealms_YubicoId", Initial = p.Get("id"),
            Trim = true, Advanced = true };
        yield return new FormField { Key = "tfa-key", LabelKey = "DcRealms_YubicoKey", Initial = p.Get("key"),
            Trim = true, Advanced = true };
        yield return new FormField { Key = "tfa-url", LabelKey = "DcRealms_YubicoUrl", Initial = p.Get("url"),
            Trim = true, Advanced = true };
    }

    /// <summary>
    ///     수정할 때 보낼 값 — 고친 것만. 다 보내면 정하지 않아 서버 기본값이던 것이나 옛 방식으로 저장된 것까지 바뀐다.
    /// </summary>
    internal static Dictionary<string, string> Changes(string type, IReadOnlyDictionary<string, string> config,
        IReadOnlyDictionary<string, string> values)
    {
        var before = Collect(type, Fields(type, config).ToDictionary(f => f.Key, f => f.Initial), config);
        var form = Collect(type, values, config).Where(kv => kv.Value != before.GetValueOrDefault(kv.Key)).ToDictionary();
        if (form.ContainsKey("mode") && config.ContainsKey("secure")) form["secure"] = string.Empty; // 같은 뜻의 옛 값
        // 연결 확인만 하려는 것이면 — 서버는 바꿀 설정이 하나도 없는 요청을 거절한다
        if (form.Keys.SequenceEqual(["check-connection"])) form["server1"] = V(values, "server1");
        return UpdateForm(form);
    }

    /// <summary>화면 칸 → 서버 값: 표시 칸 제외, tfa·sync-defaults-options 를 하나씩으로 모은다.</summary>
    /// <param name="config">수정이면 지금 설정 — 동기화 기본값 가운데 이 창에 없는 것은 그대로 둔다.</param>
    private static Dictionary<string, string> Collect(string type, IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string>? config = null)
    {
        var form = values.Where(kv => !kv.Key.StartsWith('_') && !kv.Key.StartsWith("tfa-")
                                      && !kv.Key.StartsWith("sync-"))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        form["tfa"] = TfaValue(values);
        if (type is "ldap" or "ad")
        {
            form["sync-defaults-options"] = PropertyString.Parse(config?.GetValueOrDefault("sync-defaults-options"))
                .With("scope", V(values, "sync-scope")).With("enable-new", V(values, "sync-enable-new"))
                .With("remove-vanished", V(values, "sync-remove-vanished").Replace(',', ';'))
                .With("full", null).With("purge", null).ToString(); // 옛 값이 남으면 서버가 지울 것을 거기서 다시 정한다
            // 연결 확인은 저장할 때만 쓰는 요청 값이다 — 끄면 보내지 않는다
            if (V(values, "check-connection") != "1") form.Remove("check-connection");
        }

        return form;
    }

    private static string TfaValue(IReadOnlyDictionary<string, string> values)
    {
        return V(values, "tfa-type") switch
        {
            "oath" => Join(("type", "oath"), ("step", V(values, "tfa-step")), ("digits", V(values, "tfa-digits"))),
            "yubico" => Join(("type", "yubico"), ("id", V(values, "tfa-id")), ("key", V(values, "tfa-key")),
                ("url", V(values, "tfa-url"))),
            _ => string.Empty
        };
    }

    private static string Join(params (string Key, string Value)[] parts)
    {
        return string.Join(',', parts.Where(p => p.Value.Length > 0).Select(p => $"{p.Key}={p.Value}"));
    }

    private static string V(IReadOnlyDictionary<string, string> values, string key)
    {
        return values.TryGetValue(key, out var v) ? v.Trim() : string.Empty;
    }

    internal static string? Validate(string type, IReadOnlyDictionary<string, string> values)
    {
        if (V(values, "port") is { Length: > 0 } port && !(int.TryParse(port, out var p) && p is >= 1 and <= 65535))
            return UiText.T("DcStorage_BadPort");
        if (V(values, "tfa-type") == "oath"
            && (V(values, "tfa-digits") is { Length: > 0 } d
                && !(int.TryParse(d, out var digits) && digits is >= 6 and <= 8)
                || V(values, "tfa-step") is { Length: > 0 } s && !(int.TryParse(s, out var step) && step >= 10)))
            return UiText.T("DcRealms_BadOath");
        if (V(values, "tfa-type") == "yubico" && (V(values, "tfa-id").Length == 0 || V(values, "tfa-key").Length == 0))
            return UiText.T("DcRealms_YubicoNeeded");
        return type == "openid" && !V(values, "issuer-url").StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? UiText.T("DcRealms_BadIssuer")
            : null;
    }

    /// <summary>
    ///     LDAP·AD 동기화 — 처음 값은 영역의 동기화 기본값. [미리 보기]는 바뀔 것을 작업 로그로 보이고, 로그를 닫으면 넣은 값 그대로
    ///     이 창으로 돌아온다. OpenID 는 로그인할 때 만들어지므로 동기화가 없다.
    /// </summary>
    /// <param name="job">동기화 작업을 지금 돌리는 것이면 그 설정 — 작업에서 정한 것이 영역의 기본값보다 먼저다.</param>
    internal static async Task<string?> SyncAsync(ProxmoxApiClient api, string realm, object? owner, IReadOnlyDictionary<string, string>? job = null)
    {
        var defaults = PropertyString.Parse(PropertyString.FromJsonObject(
            Value(await api.Realms.GetAsync(realm), "sync-defaults-options")));
        foreach (var key in new[] { "scope", "enable-new", "remove-vanished" })
            if (job is not null && Value(job, key) is { Length: > 0 } value) defaults = defaults.With(key, value);
        IReadOnlyDictionary<string, string>? values = new Dictionary<string, string>
        {
            ["scope"] = defaults.Get("scope", "both"), ["enable-new"] = defaults.Get("enable-new", "1"),
            ["remove-vanished"] = VanishedOf(defaults)
        };
        var title = UiText.T("DcRealms_SyncTitle", realm);
        while (true)
        {
            var upid = string.Empty;
            values = await AppUi.SubmitFormAsync(owner, title, SyncFields(values), async v =>
            {
                // 미리 보기는 서버를 바꾸지 않으므로 묻지 않는다
                if (v["dry-run"] != "1" && !await AppUi.ConfirmAsync(owner, SyncQuestion(realm, v), title, V(v, "remove-vanished").Length > 0))
                    throw new WriteCancelledException("POST", "sync");
                using (AppUi.BeginWrite(title, confirmed: true)) upid = await api.Realms.SyncAsync(realm, SyncForm(v));
            }, target: api.Realms.Feature(nameof(RealmsApi.SyncAsync)));
            if (values is null) return null;

            var isBack = await AppUi.ShowTaskLogAsync(owner, api, upid);
            if (values["dry-run"] != "1") return await RunTaskAsync(api, Task.FromResult(upid), "DcRealms_Synced");
            if (!isBack) return null;
        }
    }

    /// <summary>지울 것(쉼표로) — 서버는 ; 로 잇고, 없으면 none 이라 적기도 한다.</summary>
    private static string VanishedOf(PropertyString sync)
    {
        return sync.Get("remove-vanished") is var removed and not "none" ? removed.Replace(';', ',') : string.Empty;
    }

    private static FormField[] SyncFields(IReadOnlyDictionary<string, string> values)
    {
        return
        [
            new FormField { Key = "scope", LabelKey = "DcRealms_SyncScope", Kind = FormFieldKind.Choice,
                Choices = SyncScopes[1..], Initial = values["scope"] },
            new FormField { Key = "enable-new", LabelKey = "DcRealms_EnableNew", Kind = FormFieldKind.Bool, Initial = values["enable-new"] },
            new FormField { Key = "remove-vanished", LabelKey = "DcRealms_RemoveVanished", Kind = FormFieldKind.MultiChoice,
                Choices = Vanished, Initial = V(values, "remove-vanished"), Hint = UiText.T("DcRealms_VanishedHint") },
            new FormField { Key = "dry-run", LabelKey = "Sec_Preview", Kind = FormFieldKind.Submit, Initial = "1" },
            new FormField { Key = "sync", LabelKey = "DcRealms_Sync", Kind = FormFieldKind.Submit }
        ];
    }

    /// <summary>보낼 값 — 지울 것이 없으면 none 을 분명히 보낸다. 빼고 보내면 서버가 영역의 기본값대로 지운다.</summary>
    internal static Dictionary<string, string> SyncForm(IReadOnlyDictionary<string, string> values)
    {
        return new Dictionary<string, string>
        {
            ["scope"] = values["scope"], ["enable-new"] = values["enable-new"],
            ["remove-vanished"] = V(values, "remove-vanished") is { Length: > 0 } vanished ? vanished.Replace(',', ';') : "none",
            ["dry-run"] = values["dry-run"]
        };
    }

    private static string SyncQuestion(string realm, IReadOnlyDictionary<string, string> values)
    {
        var scope = SyncScopes.First(s => s.Item1 == values["scope"]).Item2;
        var vanished = V(values, "remove-vanished").Split(',');
        var removed = Vanished.Where(v => vanished.Contains(v.Item1)).Select(v => UiText.T(v.Item2)).ToList();
        return $"{UiText.T("Sec_SyncConfirm", realm)}\n\n{UiText.T("DcRealms_SyncScope")}: {UiText.T(scope)}\n" +
               $"{UiText.T("DcRealms_RemoveVanished")}: {(removed.Count > 0 ? string.Join(", ", removed) : UiText.T("Common_None"))}";
    }
}
