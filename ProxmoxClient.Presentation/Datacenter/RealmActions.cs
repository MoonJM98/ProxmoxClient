using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     인증 영역(웹 UI AuthEditBase·AuthEditLDAP·AuthEditAD·AuthEditOpenId·SyncWindow) — 추가·수정·동기화·삭제.
///     수정은 서버 설정을 읽어 모든 칸을 채우고(암호·클라이언트 키는 비우면 그대로), 만든 뒤 못 바꾸는 사용자 이름 클레임은
///     보여 주기만 한다. 2단계 인증 강제(tfa, OpenID 에는 없다)와 동기화 기본값(sync-defaults-options)도 여기서 고친다.
/// </summary>
internal static partial class RealmActions
{
    private static readonly (string, string)[] Modes =
        [("ldap", "LDAP"), ("ldaps", "LDAPS"), ("ldap+starttls", "LDAP + STARTTLS")];

    private static readonly (string, string)[] SyncScopes =
    [
        ("", "StorageField_Default"), ("both", "DcRealms_SyncBoth"), ("users", "DcTab_Users"),
        ("groups", "DcTab_Groups")
    ];

    private static readonly (string, string)[] Vanished =
    [
        ("acl", "DcRealms_VanishedAcl"), ("entry", "DcRealms_VanishedEntry"),
        ("properties", "DcRealms_VanishedProps")
    ];

    /// <summary>동기화는 영역을 고칠 수 없어도 사용자를 만들 수 있으면 된다.</summary>
    public static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var lacking = permissions.Missing("Realm.Allocate");
        return
        [
            new TableAction { LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => lacking, Run = (_, owner) => AddAsync(api, owner) },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = _ => lacking,
                Run = (row, owner) => EditAsync(api, row!["realm"], owner)
            },
            new TableAction
            {
                LabelKey = "DcRealms_Sync", IconKey = "IconRefresh", NeedsSelection = true, Lacks = _ => permissions.MissingForUsers,
                AppliesTo = row => Value(row, "type") is "ldap" or "ad", BlockedKey = "DcRealms_SyncUnsupported",
                Run = (row, owner) => SyncAsync(api, row!["realm"], owner)
            },
            DeleteAction(row => UiText.T("DcRealms_DeleteConfirm", row["realm"]),
                row => api.Realms.DeleteAsync(row["realm"]), "DcRealms_Deleted",
                row => Value(row, "type") is not ("pam" or "pve"), "DcRealms_BuiltInReadOnly") with { Lacks = _ => lacking }
        ];
    }

    public static string TypeName(string type)
    {
        return type switch
        {
            "pam" => "Linux PAM",
            "pve" => "Proxmox VE",
            "ldap" => "LDAP",
            "ad" => "Active Directory",
            "openid" => "OpenID Connect",
            _ => type
        };
    }

    private static async Task<string?> AddAsync(ProxmoxApiClient api, object? owner)
    {
        var picked = await AppUi.FormAsync(owner, UiText.T("DcRealms_AddTitle"),
        [
            new FormField
            {
                Key = "type", LabelKey = "Table_Type", Kind = FormFieldKind.Choice, Initial = "ldap",
                Choices = [.. new[] { "ldap", "ad", "openid" }.Select(type => (type, TypeName(type)))]
            }
        ]);
        if (picked is null) return null;

        var type = picked["type"];
        return await SubmitAsync(owner, UiText.T("DcRealms_AddTypeTitle", TypeName(type)),
            Fields(type, null), values =>
            {
                var form = NonEmpty(Collect(type, values));
                form["type"] = type;
                return api.Realms.CreateAsync(form);
            }, "DcRealms_Added", titleIsKey: false, validate: v => Validate(type, v), target: api.Realms.Feature(nameof(RealmsApi.CreateAsync)));
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, string realm, object? owner)
    {
        var config = (await api.Realms.GetAsync(realm))
            .ToDictionary(kv => kv.Key,
                kv => kv.Key is "sync-defaults-options" or "tfa" ? PropertyString.FromJsonObject(kv.Value) : kv.Value,
                StringComparer.Ordinal);
        var type = config.TryGetValue("type", out var t) ? t : "pve";
        return await SubmitAsync(owner, UiText.T("DcRealms_EditTitle", realm), Fields(type, config), async values =>
        {
            var form = Changes(type, config, values);
            return form.Count == 0 ? string.Empty : await api.Realms.UpdateAsync(realm, form, DigestGuard.Of(config));
        }, "DcRealms_Updated", titleIsKey: false, validate: v => Validate(type, v), target: api.Realms.Feature(nameof(RealmsApi.UpdateAsync)));
    }

    // ------------------------------------------------------------ 칸

    /// <summary><paramref name="config" /> 가 null 이면 추가.</summary>
    internal static List<FormField> Fields(string type, IReadOnlyDictionary<string, string>? config)
    {
        var isCreate = config is null;
        string V(string key, string fallback = "") =>
            config is not null && config.TryGetValue(key, out var v) ? v : isCreate ? fallback : string.Empty;
        FormField Text(string key, string labelKey, bool required = false, string fallback = "", string? hint = null,
            bool advanced = false) =>
            new() { Key = key, LabelKey = labelKey, Required = required, Initial = V(key, fallback), Trim = true,
                Hint = hint is null ? null : UiText.T(hint), Advanced = advanced };

        FormField Flag(string key, string labelKey, string serverDefault = "0") =>
            new() { Key = key, LabelKey = labelKey, Kind = FormFieldKind.Bool,
                Initial = config?.GetValueOrDefault(key, serverDefault) ?? serverDefault };
        FormField Secret(string key, string labelKey) =>
            new() { Key = key, LabelKey = labelKey, Kind = FormFieldKind.Password,
                Hint = isCreate ? null : UiText.T("StorageHint_KeepSecret") };

        var fields = new List<FormField>();
        if (isCreate) fields.Add(Text("realm", "Table_Name", true));

        switch (type)
        {
            case "openid":
                fields.AddRange(
                [
                    Text("issuer-url", "DcRealms_IssuerUrl", true), Text("client-id", "DcRealms_ClientId", true),
                    Secret("client-key", "DcRealms_ClientKey"),
                    isCreate
                        ? Text("username-claim", "DcRealms_UsernameClaim")
                        : new FormField { Key = "_username-claim", Kind = FormFieldKind.Section, LabelKey = $"{UiText.T("DcRealms_UsernameClaim")}: {V("username-claim")}" },
                    Flag("autocreate", "DcRealms_AutoCreate"),
                    Text("scopes", "DcRealms_Scopes", fallback: "email profile", advanced: true),
                    new FormField { Key = "prompt", LabelKey = "DcRealms_Prompt", Kind = FormFieldKind.Choice,
                        Advanced = true, Initial = V("prompt"),
                        Choices = [("", "StorageField_Default"), ("none", "none"), ("login", "login"),
                            ("consent", "consent"), ("select_account", "select_account")] },
                    Text("acr-values", "DcRealms_AcrValues", advanced: true),
                    Text("audiences", "Sec_Audiences", hint: "Sec_AudiencesHint", advanced: true),
                    new FormField { Key = "query-userinfo", LabelKey = "Sec_QueryUserInfo", Kind = FormFieldKind.Bool, Advanced = true,
                        Hint = UiText.T("Sec_QueryUserInfoHint"), Initial = config?.GetValueOrDefault("query-userinfo", "1") ?? "1" },
                    Text("groups-claim", "DcRealms_GroupsClaim", advanced: true),
                    Flag("groups-autocreate", "DcRealms_GroupsAutoCreate"),
                    Flag("groups-overwrite", "DcRealms_GroupsOverwrite")
                ]);
                break;
            case "ldap" or "ad":
                fields.AddRange(DirectoryFields(type, isCreate, Mode(config), V, Text, Flag, Secret));
                break;
        }

        fields.Add(Text("comment", "Table_Comment"));
        fields.Add(Flag("default", "DcRealms_Default"));
        if (type != "openid") fields.AddRange(TfaFields(V("tfa")));
        return fields;
    }

    /// <summary>연결 방식 — 옛 방식(secure=1)으로 저장된 영역은 LDAPS 다.</summary>
    private static string Mode(IReadOnlyDictionary<string, string>? config)
    {
        return config?.GetValueOrDefault("mode") ?? (config?.GetValueOrDefault("secure") == "1" ? "ldaps" : "ldap");
    }

    private static IEnumerable<FormField> DirectoryFields(string type, bool isCreate, string mode, Func<string, string, string> v,
        Func<string, string, bool, string, string?, bool, FormField> text, Func<string, string, string, FormField> flag,
        Func<string, string, FormField> secret)
    {
        if (type == "ad")
        {
            yield return text("domain", "DcRealms_Domain", true, "", null, false);
            yield return flag("case-sensitive", "DcRealms_CaseSensitive", "1");
        }
        else
        {
            yield return text("base_dn", "DcRealms_BaseDn", true, "", null, false);
            yield return text("user_attr", "DcRealms_UserAttr", true, "uid", null, false);
        }

        yield return text("server1", "DcRealms_Server1", true, "", null, false);
        yield return text("server2", "DcRealms_Server2", false, "", null, false);
        yield return new FormField { Key = "port", LabelKey = "DcRealms_Port", Initial = v("port", ""), Trim = true,
            Hint = UiText.T("DcRealms_PortHint"), Number = NumberRange.Port };
        yield return new FormField { Key = "mode", LabelKey = "DcRealms_Mode", Kind = FormFieldKind.Choice,
            Choices = Modes, Initial = mode };
        yield return flag("verify", "DcRealms_Verify", "0");
        yield return text("bind_dn", "DcRealms_BindDn", false, "", "DcRealms_BindDnHint", false);
        yield return secret("password", "DcStorage_Password");
        yield return flag("check-connection", "DcRealms_CheckConnection", isCreate ? "1" : "0");

        // 동기화 설정(웹 UI 의 "Sync Options" 탭)
        yield return new FormField { Key = "_sync", LabelKey = "DcRealms_SyncOptions", Kind = FormFieldKind.Section };
        yield return text("user_classes", "DcRealms_UserClasses", false, "", "DcRealms_ClassesHint", true);
        yield return text("group_classes", "DcRealms_GroupClasses", false, "", "DcRealms_ClassesHint", true);
        yield return text("filter", "DcRealms_UserFilter", false, "", null, true);
        yield return text("group_filter", "DcRealms_GroupFilter", false, "", null, true);
        yield return text("group_dn", "DcRealms_GroupDn", false, "", null, true);
        yield return text("group_name_attr", "DcRealms_GroupNameAttr", false, "", null, true);
        var sync = PropertyString.Parse(v("sync-defaults-options", ""));
        yield return new FormField { Key = "sync-scope", LabelKey = "DcRealms_SyncScope", Kind = FormFieldKind.Choice,
            Choices = SyncScopes, Initial = sync.Get("scope") };
        yield return new FormField { Key = "sync-enable-new", LabelKey = "DcRealms_EnableNew",
            Kind = FormFieldKind.Bool, Initial = sync.Get("enable-new", "1") is "0" ? "0" : "1" };
        yield return new FormField { Key = "sync-remove-vanished", LabelKey = "DcRealms_RemoveVanished",
            Kind = FormFieldKind.MultiChoice, Choices = Vanished,
            Initial = VanishedOf(sync) };
    }
}
