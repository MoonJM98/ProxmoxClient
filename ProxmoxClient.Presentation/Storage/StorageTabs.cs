using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>
///     저장소 창의 탭 — 웹 UI 에서 노드 아래 저장소를 골랐을 때의 요약·백업·ISO·CT 템플릿·디스크 이미지 화면.
///     저장소가 담을 수 있는 콘텐츠 종류의 탭만 보인다. 창은 앱마다(StorageNavigator), 요약·파일 복원·올리기는
///     앱이 만든다(<see cref="IAppParts" />).
/// </summary>
public static class StorageTabs
{
    private static readonly IReadOnlyList<TableColumn> FileColumns =
    [
        new() { Key = "volid", HeaderKey = "BackupList_File", Width = 0, Format = TableFormats.VolumeName },
        new() { Key = "format", HeaderKey = "StorageContent_Format", Width = 80 },
        new() { Key = "size", HeaderKey = "Table_Size", Width = 100, Format = TableFormats.Bytes },
        new() { Key = "ctime", HeaderKey = "BackupList_Created", Width = 140, Format = TableFormats.EpochDate }
    ];

    private static readonly IReadOnlyList<TableColumn> BackupColumns =
    [
        new() { Key = "volid", HeaderKey = "BackupList_File", Width = 0 },
        new() { Key = "vmid", HeaderKey = "Table_Guest", Width = 70 },
        new() { Key = "size", HeaderKey = "Table_Size", Width = 100, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary },
        new() { Key = "ctime", HeaderKey = "BackupList_Created", Width = 140, Format = TableFormats.EpochDate, Mobile = MobileColumn.Summary },
        new() { Key = "protected", HeaderKey = "BackupList_Protected", Width = 60, Format = TableFormats.Flag },
        new() { Key = "notes", HeaderKey = "Table_Comment", Width = 160, Mobile = MobileColumn.Summary }
    ];

    /// <summary>
    ///     탭 목록 — 저장소 창과 검증용 미리보기가 같이 쓴다. <paramref name="content" /> 에 없는 콘텐츠의 탭은 빠진다.
    ///     <paramref name="pluginType" /> 은 저장소 유형(pbs 면 백업 속 파일 복원) — 모르면 null(버튼을 두고 눌렀을 때 판단).
    ///     <paramref name="restore" /> 는 앱이 만든 게스트 복원 단추 — 지워진 게스트는 여기서만 되살릴 수 있다.
    ///     <paramref name="openGuest" /> 는 디스크 이미지의 게스트를 여는 앱의 화면.
    /// </summary>
    public static List<NavTabSpec> Tabs(ProxmoxApiClient api, string node, string storage, string content,
        PermissionsInfo permissions, string? pluginType, TableAction? restore = null,
        Action<PveResource>? openGuest = null)
    {
        var kinds = content.Split(',', StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var canTemplate = permissions.Has("Datastore.AllocateTemplate");
        var canDelete = permissions.Has("Datastore.Allocate") || canTemplate;
        var tabs = new List<NavTabSpec>(AppParts.Current.StorageSummary(api, node, storage));

        void Add(string id, string labelKey, string iconKey, bool visible, Func<ViewSpec> create)
        {
            if (visible) tabs.Add(new NavTabSpec(id, labelKey, iconKey, create));
        }

        Add("backup", "GuestTab_Backup", "IconArchive", kinds.Contains("backup"),
            () =>
            {
                List<TableAction> actions = [BackupConfigAction(api, node), ..RestoreActions(api, node, storage, pluginType)];
                if (restore is not null) actions.Insert(0, restore);
                if (canDelete) actions.AddRange([..DeleteActions(api, node, storage), PruneAction.Create(api, node, storage)]);
                return Content(api, node, storage, "backup", BackupColumns, "StorageContent_BackupHint", actions);
            });
        Add("iso", "StorageContent_Iso", "IconDownload", kinds.Contains("iso"),
            () => Content(api, node, storage, "iso", FileColumns, "StorageContent_IsoHint",
                FileActions(api, node, storage, "iso", permissions, canDelete)));
        Add("vztmpl", "StorageContent_Templates", "IconBox", kinds.Contains("vztmpl"),
            () => Content(api, node, storage, "vztmpl", FileColumns, "StorageContent_TemplatesHint",
                FileActions(api, node, storage, "vztmpl", permissions, canDelete)));
        Add("import", "StorageContent_ImportTab", "IconDownload", kinds.Contains("import"),
            () => Content(api, node, storage, "import", FileColumns, "StorageContent_ImportHint",
            [
                ImportGuestAction.Create(api, node, storage),
                // ESXi 저장소의 게스트는 ESXi 에 있다 — 올리거나 지울 수 없다
                ..pluginType is null or "esxi" ? [] : FileActions(api, node, storage, "import", permissions, canDelete) ?? []
            ]));
        Add("images", "StorageContent_Images", "IconDatabase", kinds.Contains("images") || kinds.Contains("rootdir"),
            () => DiskImages.Create(api, node, storage, canDelete, openGuest));

        return tabs;
    }

    private static TableSpec Content(ProxmoxApiClient api, string node, string storage, string content,
        IReadOnlyList<TableColumn> columns, string hintKey, IReadOnlyList<TableAction>? actions)
    {
        return new TableSpec(() => api.Storage.ContentAsync(node, storage, content), columns, hintKey, actions);
    }

    /// <summary>PBS 백업 속 파일 복원 — PBS 가 아닌 것이 확실한 저장소에는 두지 않는다.</summary>
    private static IEnumerable<TableAction> RestoreActions(ProxmoxApiClient api, string node, string storage,
        string? pluginType)
    {
        if (pluginType is null or "pbs") yield return AppParts.Current.FileRestore(api, node, storage);
    }

    private static TableAction BackupConfigAction(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "BackupList_ShowConfig", IconKey = "IconList", NeedsSelection = true,
            Run = async (row, owner) =>
            {
                var text = await api.Guests.BackupConfigAsync(node, row!["volid"]);
                return AppUi.ShowText(owner, UiText.T("BackupList_ConfigTitle", row["volid"]), text);
            }
        };
    }

    private static IReadOnlyList<TableAction> DeleteActions(ProxmoxApiClient api, string node, string storage,
        string confirmKey = "BackupList_DeleteConfirm")
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
                Confirm = row => UiText.T(confirmKey, row!["volid"]),
                Run = async (row, _) => await RunTaskAsync(api,
                    api.Storage.DeleteVolumeAsync(node, storage, row!["volid"]), "StorageContent_Deleted")
            }
        ];
    }

    /// <summary>ISO·CT 템플릿·가져올 파일 — 받기·올리기와 삭제.</summary>
    private static IReadOnlyList<TableAction>? FileActions(ProxmoxApiClient api, string node, string storage,
        string content, PermissionsInfo permissions, bool canDelete)
    {
        List<TableAction> actions =
        [
            ..DownloadActions(api, node, storage, content, permissions),
            ..canDelete ? DeleteActions(api, node, storage, DeleteConfirm(content)) : []
        ];
        return actions.Count > 0 ? actions : null;
    }

    private static string DeleteConfirm(string content) => content switch
    {
        "iso" => "St_DeleteIso",
        "vztmpl" => "St_DeleteTemplate",
        _ => "St_DeleteImport"
    };

    /// <summary>
    ///     올리기, URL 에서 받기, (템플릿은) 공식 템플릿·OCI 이미지 받기 — 만들기 마법사도 쓴다. 서버가 주소에 접속하는 작업은
    ///     내부망을 들여다볼 수 있어 네트워크 권한도 있어야 한다.
    /// </summary>
    internal static IReadOnlyList<TableAction> DownloadActions(ProxmoxApiClient api, string node, string storage, string content,
        PermissionsInfo permissions)
    {
        if (!permissions.Has("Datastore.AllocateTemplate")) return [];

        var canAccessNetwork = permissions.Has("Sys.AccessNetwork");
        var actions = new List<TableAction>
        {
            new()
            {
                LabelKey = "StorageUpload_Button", IconKey = "IconUpload",
                Run = (_, owner) => AppParts.Current.UploadAsync(api, node, storage, content, owner)
            }
        };
        if (canAccessNetwork || (permissions.Has("Sys.Audit") && permissions.Has("Sys.Modify")))
            actions.Add(DownloadUrlAction.Create(api, node, storage, content));
        if (content == "vztmpl")
        {
            actions.Add(new TableAction
            {
                LabelKey = "StorageTemplates_Button", IconKey = "IconBox",
                Run = (_, owner) => DownloadTemplateAsync(api, node, storage, owner)
            });
            if (canAccessNetwork) actions.Add(OciPullAction.Create(api, node, storage));
        }

        return actions;
    }

    /// <summary>Proxmox 가 제공하는 CT 템플릿 목록(aplinfo)에서 골라 저장소로 받는다.</summary>
    private static async Task<string?> DownloadTemplateAsync(ProxmoxApiClient api, string node, string storage,
        object? owner)
    {
        var templates = (await api.Storage.TemplatesAsync(node))
            .OrderBy(t => Value(t, "section"), StringComparer.Ordinal)
            .ThenBy(t => Value(t, "template"), StringComparer.Ordinal)
            .Select(t => (Value(t, "template"), $"{Value(t, "template")}  {Value(t, "headline")}".Trim()))
            .ToList();

        return await SubmitTaskAsync(api, owner, UiText.T("StorageTemplates_Button"),
        [
            new FormField
            {
                Key = "template", LabelKey = "StorageTemplates_Template", Kind = FormFieldKind.Choice,
                Choices = templates, Required = true
            }
        ], values => api.Storage.DownloadTemplateAsync(node, storage, values["template"]), "StorageTemplates_Done");
    }
}
