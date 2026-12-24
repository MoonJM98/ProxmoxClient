using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     저장소 추가·수정(웹 UI storage/Base.js + 유형별 편집기) — ID·유형 칸, 콘텐츠(유형별 목록에서 여러 개),
///     노드 제한, 사용·공유, 사전 할당, 백업 보존(prune-backups). 수정은 서버 설정 전체를 읽어 채우고,
///     만든 뒤 바꿀 수 없는 칸은 보여 주기만 한다. 비밀(암호·키링)은 비우면 그대로 둔다.
/// </summary>
internal static partial class StorageActions
{
    private static readonly string[] KeepKeys =
        ["keep-last", "keep-hourly", "keep-daily", "keep-weekly", "keep-monthly", "keep-yearly"];

    private static readonly (string, string)[] Preallocations =
    [
        ("", "StorageField_Default"), ("off", "off"), ("metadata", "metadata"), ("falloc", "falloc"),
        ("full", "full")
    ];

    [GeneratedRegex("^[a-z][a-z0-9_.-]*[a-z0-9]$", RegexOptions.IgnoreCase)]
    private static partial Regex StorageIdPattern();

    public static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api)
    {
        return
        [
            new TableAction { LabelKey = "Action_Add", IconKey = "IconPlus", Run = (_, owner) => AddAsync(api, owner) },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => EditAsync(api, row!["storage"], owner)
            },
            DeleteAction(row => UiText.T("DcStorage_DeleteConfirm", row["storage"]),
                row => api.Storage.DeleteAsync(row["storage"]), "DcStorage_Deleted")
        ];
    }

    private static async Task<string?> AddAsync(ProxmoxApiClient api, object? owner)
    {
        var picked = await AppUi.FormAsync(owner, UiText.T("DcStorage_ChooseType"),
        [
            new FormField
            {
                Key = "type", LabelKey = "Table_Type", Kind = FormFieldKind.Choice, Initial = "dir",
                Choices = StorageType.All.Select(t => (t.Type, t.LabelKey)).ToList(),
                ChoiceNote = type => UiText.T("Cm_StorageAbout_" + type)
            }
        ]);
        if (picked is null) return null;

        var type = StorageType.All.First(t => t.Type == picked["type"]);
        var nodes = await NodeChoicesAsync(api);
        var (storage, key) = (string.Empty, string.Empty);
        var done = await SubmitAsync(owner, UiText.T("DcStorage_AddTitle", UiText.T(type.LabelKey)),
            Fields(type, null, nodes, api, await StorageScans.NodeFieldAsync(api, type)), async values =>
            {
                storage = values["storage"];
                return key = await api.Storage.CreateAsync(CreateForm(type, values));
            },
            "DcStorage_Added", titleIsKey: false, validate: values => Validate(type, values, isCreate: true),
            target: api.Storage.Feature(nameof(StorageApi.CreateAsync)));
        if (key.Length > 0) await AppUi.ShowEncryptionKeyAsync(owner, api.Profile.Host, storage, key);
        return done;
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, string storage, object? owner)
    {
        var config = Shown(await api.Storage.GetAsync(storage));
        var typeName = Value(config, "type");
        if (StorageType.All.FirstOrDefault(s => s.Type == typeName) is not { } type)
            return UiText.T("DcStorage_UnsupportedType", typeName);

        var fields = Fields(type, config, await NodeChoicesAsync(api));
        var key = string.Empty;
        var done = await SubmitAsync(owner, UiText.T("DcStorage_EditTitle", storage), fields,
            async values => key = await api.Storage.UpdateAsync(storage, WithDigest(EditForm(type, config, fields, values), config)),
            "DcStorage_Updated", titleIsKey: false, validate: values => Validate(type, values, isCreate: false),
            target: api.Storage.Feature(nameof(StorageApi.UpdateAsync)));
        if (key.Length > 0) await AppUi.ShowEncryptionKeyAsync(owner, api.Profile.Host, storage, key);
        return done;
    }

    /// <summary>
    ///     읽을 때 받은 digest 를 함께 보낸다 — 창을 연 사이 다른 사람이 storage.cfg 를 바꿨으면 서버가 거절한다
    ///     (덮어쓰지 않는다). 거절 문구는 표의 실패 줄에 그대로 보인다. digest 를 보내지 않는 앱이면 그대로.
    /// </summary>
    private static Dictionary<string, string> WithDigest(Dictionary<string, string> form,
        IReadOnlyDictionary<string, string> config)
    {
        if (DigestGuard.Of(config) is { } digest) form["digest"] = digest;
        return form;
    }

    /// <summary>서버 설정 → 창에 보일 값. 보존 규칙은 한 줄 글로, NFS 마운트 옵션은 버전과 나머지로 나눈다.</summary>
    internal static Dictionary<string, string> Shown(IReadOnlyDictionary<string, string> config)
    {
        var shown = new Dictionary<string, string>(config, StringComparer.Ordinal);
        shown["prune-backups"] = PropertyString.FromJsonObject(Value(config, "prune-backups"));
        (shown[NfsOptions.VersionKey], shown[NfsOptions.OthersKey]) = NfsOptions.Split(Value(config, "options"));
        return shown;
    }

    private static async Task<IReadOnlyList<(string, string)>> NodeChoicesAsync(ProxmoxApiClient api)
    {
        return (await api.GetNodesAsync()).Select(n => (n.Node, n.Node))
            .OrderBy(n => n.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ------------------------------------------------------------ 입력 칸

    /// <summary>
    ///     <paramref name="config" /> 가 null 이면 추가, 아니면 수정(서버 설정으로 채움). api 를 주면 추가 창의
    ///     서버·풀 칸을 서버에서 찾아볼 수 있다(<see cref="StorageScans" />). <paramref name="scanNode" /> 는 찾아볼 노드 칸.
    /// </summary>
    internal static List<FormField> Fields(StorageType type, IReadOnlyDictionary<string, string>? config,
        IReadOnlyList<(string, string)> nodes, ProxmoxApiClient? api = null, FormField? scanNode = null)
    {
        var isCreate = config is null;
        string V(string key) => config is not null && config.TryGetValue(key, out var v) ? v : string.Empty;

        var fields = new List<FormField>();
        if (isCreate)
            fields.Add(new FormField { Key = "storage", LabelKey = "Table_Id", Required = true, Trim = true,
                Hint = UiText.T("StorageHint_Id") });
        if (scanNode is not null) fields.Add(scanNode);

        foreach (var (field, createOnly) in type.Fields)
        {
            if (!isCreate && (createOnly || IsOwnCeph(field.Key)))
            {
                // 만든 뒤에는 바꿀 수 없다 — 값만 보여 준다(웹 UI 의 표시 칸)
                if (FixedText(field, V(field.Key)) is { Length: > 0 } text)
                    fields.Add(new FormField { Key = field.Key, Kind = FormFieldKind.Section, Advanced = field.Advanced,
                        LabelKey = $"{UiText.T(field.LabelKey)}: {text}" });
                continue;
            }

            var secret = field.Kind == FormFieldKind.Password || field.Key == "keyring";
            fields.Add(Localized(field, isCreate ? field.Initial : secret ? "" : Now(field),
                required: isCreate ? field.Required : field.Key == "monhost" || (field.Required && !secret),
                hint: isCreate ? field.Hint : EditHint(field, secret),
                suggest: isCreate && api is not null ? StorageScans.For(api, type, type.Fields, field.Key) : null));
        }

        fields.AddRange(ContentFields(type, isCreate ? type.DefaultContent : V("content")));
        fields.Add(new FormField { Key = "nodes", LabelKey = "DcStorage_Nodes", Kind = FormFieldKind.MultiChoice,
            Choices = nodes, Initial = V("nodes"), Hint = UiText.T("StorageHint_Nodes"),
            FillOthers = scanNode is null ? null : values => StorageScans.FollowNodes(scanNode, values) });
        fields.Add(new FormField { Key = "enable", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
            Initial = V("disable") is "1" ? "0" : "1" });
        if (type.HasShared)
            fields.Add(new FormField { Key = "shared", LabelKey = "Table_Shared", Kind = FormFieldKind.Bool,
                Initial = V("shared") is "1" ? "1" : "0", Hint = UiText.T("StorageHint_Shared") });
        if (type.HasPreallocation)
            fields.Add(new FormField { Key = "preallocation", LabelKey = "StorageField_Preallocation",
                Kind = FormFieldKind.Choice, Choices = Preallocations, Initial = V("preallocation"), Advanced = true });
        if (type.HasRetention)
            fields.AddRange(RetentionFields(isCreate ? "keep-all=1" : V("prune-backups"),
                V("max-protected-backups")));
        if (type.Type == "pbs") fields.AddRange(PbsEncryption.Fields(config));
        return fields;

        // 설정에 모니터 주소가 없으면 이 클러스터의 Ceph 다 — 주소와 키는 서버가 안다
        bool IsOwnCeph(string key) => key is "monhost" or "keyring" && V("monhost").Length == 0;

        // 서버는 끈 확인란을 보내지 않는다
        string Now(FormField field) => field.Kind == FormFieldKind.Bool ? V(field.Key) == "1" ? "1" : "0" : V(field.Key);
    }

    private static string FixedText(FormField field, string value)
    {
        if (field.Kind == FormFieldKind.Bool) return UiText.T(value == "1" ? "GuestOptions_Yes" : "GuestOptions_No");
        return field.Key == "monhost" ? UiText.T("St_OwnCeph") : value;
    }

    private static string? EditHint(FormField field, bool isSecret)
    {
        if (isSecret) return "StorageHint_KeepSecret";
        return field.Key switch
        {
            "monhost" => "St_MonhostEditHint",
            "snapshot-as-volume-chain" => "St_VolumeChainEditHint",
            _ => field.Hint
        };
    }

    /// <summary>힌트는 리소스 키로 두었다가 창을 만들 때 번역한다(정적 초기화에서 번역하지 않도록).</summary>
    private static FormField Localized(FormField f, string initial, bool required, string? hint,
        Func<IReadOnlyDictionary<string, string>, Task<IReadOnlyList<(string, string)>>>? suggest = null)
    {
        var text = hint is null ? null : UiText.T(hint);
        if (suggest is not null)
            text = text is null ? UiText.T("StorageScan_Hint") : $"{text} {UiText.T("StorageScan_Hint")}";
        return new FormField
        {
            Key = f.Key, LabelKey = f.LabelKey, Kind = f.Kind, Choices = f.Choices, Required = required,
            Initial = initial, Advanced = f.Advanced, Trim = f.Trim, Hint = text, Suggest = suggest, Number = f.Number
        };
    }

    private static IEnumerable<FormField> ContentFields(StorageType type, string current)
    {
        if (type.FixedContent is not null) yield break;
        if (type.Type == "iscsi")
        {
            // iSCSI 는 LUN 을 디스크로 바로 쓸지(images) 말지(none) 하나만 고른다
            yield return new FormField { Key = "content", LabelKey = "StorageField_UseLuns", Kind = FormFieldKind.Bool,
                Initial = current.Contains("images") ? "1" : "0" };
            yield break;
        }

        yield return new FormField
        {
            Key = "content", LabelKey = "Table_Content", Kind = FormFieldKind.MultiChoice, Initial = current,
            Choices = type.Contents.Select(c => (c, ContentLabel(c))).ToList()
        };
    }

    /// <summary>백업 정리 창의 보존 규칙 칸 — 저장소 설정 창과 같은 칸(보호 백업 최대 수는 빼고).</summary>
    internal static IReadOnlyList<FormField> PruneFields(string pruneBackups)
    {
        return RetentionFields(pruneBackups, string.Empty).Where(f => f.Key != "max-protected-backups").ToList();
    }

    private static IEnumerable<FormField> RetentionFields(string pruneBackups, string maxProtected)
    {
        var p = PropertyString.Parse(pruneBackups);
        var keepAll = p.IsOn("keep-all") || KeepKeys.All(k => !p.Has(k));
        yield return new FormField { Key = "_retention", LabelKey = "StorageField_Retention",
            Kind = FormFieldKind.Section };
        yield return new FormField { Key = "keep-all", LabelKey = "StorageField_KeepAll", Kind = FormFieldKind.Bool,
            Initial = keepAll ? "1" : "0", Hint = UiText.T("StorageHint_KeepAll") };
        foreach (var key in KeepKeys)
            yield return new FormField { Key = key, LabelKey = KeepLabel(key),
                Initial = p.Get(key), Trim = true, Number = new NumberRange(0), VisibleWhen = values => values["keep-all"] != "1" };
        yield return new FormField { Key = "max-protected-backups", LabelKey = "StorageField_MaxProtected",
            Initial = maxProtected, Trim = true, Advanced = true, Hint = UiText.T("StorageHint_MaxProtected"),
            Number = new NumberRange(-1) };
    }

    internal static string ContentLabel(string content)
    {
        return content switch
        {
            "images" => "StorageContent_Images",
            "rootdir" => "StorageContent_rootdir",
            "vztmpl" => "StorageContent_vztmpl",
            "iso" => "StorageContent_Iso",
            "backup" => "StorageContent_backup",
            "snippets" => "StorageContent_snippets",
            "import" => "StorageContent_import",
            // 게스트 볼륨의 종류까지 정한 저장소(최신 서버)
            "vm-vol" => "St_ContentVmDisk",
            "vm-state" => "St_ContentVmState",
            "ct-vol" => "St_ContentCtVolume",
            "none" => "St_ContentNone",
            _ => content
        };
    }

    private static string KeepLabel(string key)
    {
        return key switch
        {
            "keep-last" => "StorageField_keep_last",
            "keep-hourly" => "StorageField_keep_hourly",
            "keep-daily" => "StorageField_keep_daily",
            "keep-weekly" => "StorageField_keep_weekly",
            "keep-monthly" => "StorageField_keep_monthly",
            _ => "StorageField_keep_yearly"
        };
    }
}
