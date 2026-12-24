using System.Globalization;
using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Node;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Guest.Tabs;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>
///     데이터센터 옵션(cluster/options) — 웹 UI 의 Datacenter › Options 에 해당한다.
///     복합 값(이전 네트워크·HA·다음 ID 등)은 <see cref="DatacenterOptionEditors" /> 의 칸 편집기로 고친다.
/// </summary>
internal static class DatacenterOptions
{
    /// <summary>서버가 받는 키보드 배치(PVE::Tools::kvmkeymaplist) — 목록에 없는 값은 저장이 거절된다.</summary>
    private static readonly string[] Keymaps =
    [
        "da", "de", "de-ch", "en-gb", "en-us", "es", "fi", "fr", "fr-be", "fr-ca", "fr-ch", "hu", "is", "it", "ja", "lt", "mk",
        "nl", "no", "pl", "pt", "pt-br", "sl", "sv", "tr"
    ];

    private static (string, string)[] KeymapChoices()
    {
        return
        [
            ("", "DcOptions_Default"),
            .. Keymaps.Select(code => (code, $"{CultureInfo.GetCultureInfo(code).DisplayName} · {code}")).OrderBy(c => c.Item2, StringComparer.CurrentCulture)
        ];
    }

    /// <summary>웹 UI Options 목록 순서.</summary>
    private static GuestOption[] All(ProxmoxApiClient api) =>
    [
        new()
        {
            Key = "keyboard", LabelKey = "DcOptions_Keyboard", Kind = OptionKind.Choice,
            EmptyLabelKey = "DcOptions_Default", Choices = KeymapChoices()
        },
        Row("http_proxy", "DcOptions_HttpProxy", DatacenterOptionEditors.HttpProxy(), "GuestOptions_NotSet"),
        new()
        {
            Key = "console", LabelKey = "DcOptions_Console", Kind = OptionKind.Choice,
            EmptyLabelKey = "DcOpt_ConsoleDefault",
            Choices = [("", "DcOpt_ConsoleDefault"), ("html5", "noVNC"), ("vv", "SPICE"), ("xtermjs", "xterm.js")]
        },
        Row("email_from", "DcOptions_EmailFrom", DatacenterOptionEditors.EmailFrom(), DefaultIs(Loc.T("Lk_RootMail"))),
        Row("mac_prefix", "DcOptions_MacPrefix", DatacenterOptionEditors.MacPrefix(), DefaultIs("BC:24:11")),
        Row("migration", "DcOptions_Migration",
            DatacenterOptionEditors.MigrationLike("migration", "DcOptions_Migration"), DefaultIs(Loc.T("Lk_Encrypted"))),
        Row("replication", "DcOpt_Replication",
            DatacenterOptionEditors.MigrationLike("replication", "DcOpt_Replication")),
        Row("ha", "DcOptions_Ha", DatacenterOptionEditors.Ha(), "DcOpt_PolicyDefault"),
        Row("crs", "DcOpt_Crs", DatacenterOptionEditors.Crs(), "DcOpt_CrsDefault"),
        Row("u2f", "DcOpt_U2f", DatacenterOptionEditors.U2f(), "GuestOptions_NotSet"),
        Row("webauthn", "DcOpt_WebAuthn", DatacenterOptionEditors.WebAuthn(api.Profile.Host), "GuestOptions_NotSet"),
        Row("bwlimit", "DcOptions_Bwlimit", DatacenterOptionEditors.Bwlimit(), "DcOpt_NoLimit"),
        Row("max_workers", "DcOptions_MaxWorkers", DatacenterOptionEditors.MaxWorkers(), DefaultIs("4")),
        Row("next-id", "DcOptions_NextId", DatacenterOptionEditors.NextId(api.Supports(PveApiVersion.Parse("9.3"))), DefaultIs("100 ~ 1000000")),
        Row("tag-style", "DcOptions_TagStyle", DatacenterOptionEditors.TagStyle()),
        Row("user-tag-access", "DcOpt_UserTagAccess", DatacenterOptionEditors.UserTagAccess(), "DcOpt_UserAllowDefault"),
        Row("registered-tags", "DcOpt_RegisteredTags", DatacenterOptionEditors.RegisteredTags(), "DcOpt_NoTags"),
        Row("consent-text", "DcOpt_ConsentText", DatacenterOptionEditors.ConsentText(), "GuestOptions_NotSet"),
        Row("token-policy", "Dc2_TokenPolicy", DatacenterOptionEditors.TokenPolicy(), "GuestOptions_NotSet"),
        Row("location", "Lk_NodeLocation", NodeOptionEditors.Location(), "GuestOptions_NotSet")
    ];

    private static string DefaultIs(string value) => Loc.T("Lk_DefaultIs", value);

    /// <summary>GET cluster/options 가 객체로 돌려주는 키(parse_datacenter_config).</summary>
    private static readonly HashSet<string> ObjectKeys =
    [
        "migration", "replication", "ha", "crs", "next-id", "u2f", "webauthn", "tag-style", "user-tag-access",
        "notify", "token-policy"
    ];

    /// <summary>옵션 목록 화면 — 서버가 모르는 옵션(예: 9.0 전의 replication)은 저장 요청(target)을 보고 목록에서 뺀다.</summary>
    /// <param name="lacking">고치는 데 모자란 권한.</param>
    public static Control Create(ProxmoxApiClient api, string? lacking)
    {
        return new OptionsTab(All(api), async () => FromServer(await api.Cluster.GetOptionsAsync()),
            changes => SaveAsync(api, changes), api.Cluster.Feature(nameof(ClusterApi.UpdateOptionsAsync))) { Lacks = _ => lacking };
    }

    private static async Task SaveAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string> changes)
    {
        await api.Cluster.UpdateOptionsAsync(UpdateForm(changes));
        if (changes.Keys.Any(key => key is "tag-style" or "user-tag-access" or "registered-tags")) await GuestTags.LoadAsync(api);
    }

    private static GuestOption Row(string key, string labelKey, OptionEditor editor, string emptyKey = "DcOptions_Default")
    {
        return new GuestOption { Key = key, LabelKey = labelKey, Editor = editor, EmptyLabelKey = emptyKey };
    }

    /// <summary>GET 이 객체로 돌려준 값(migration·ha·next-id 등)을 PUT 형식(key=value,...)으로 되돌린다.</summary>
    private static IReadOnlyDictionary<string, string> FromServer(IReadOnlyDictionary<string, string> config)
    {
        return config.ToDictionary(kv => kv.Key,
            kv => ObjectKeys.Contains(kv.Key) ? PropertyString.FromJsonObject(kv.Value) : kv.Value,
            StringComparer.Ordinal);
    }
}
