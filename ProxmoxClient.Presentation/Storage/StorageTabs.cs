using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>
///     저장소 창의 탭 — 웹 UI 에서 노드 아래 저장소를 골랐을 때의 요약·백업·ISO·CT 템플릿·스니펫·디스크 이미지 화면.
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
        BackupRows.Columns(new TableColumn { Key = "guest", HeaderKey = "Table_Guest", Width = 150, Mobile = MobileColumn.Title });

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
        var tabs = new List<NavTabSpec>(AppParts.Current.StorageSummary(api, node, storage));

        void Add(string id, string labelKey, string iconKey, bool visible, Func<ViewSpec> create)
        {
            if (visible) tabs.Add(new NavTabSpec(id, labelKey, iconKey, create));
        }

        Add("backup", "GuestTab_Backup", "IconArchive", kinds.Contains("backup"),
            () => new TableSpec(() => BackupsAsync(api, node, storage), BackupColumns, "StorageContent_BackupHint",
            [
                ..restore is null ? [] : new[] { restore }, ..RestoreActions(api, node, storage, pluginType),
                ..BackupActions.Create(api, _ => (node, storage)), PruneAction.Create(api, node, storage)
            ]) { Banner = Unseen(permissions.LackingBackups()) });
        Add("iso", "StorageContent_Iso", "IconDisc", kinds.Contains("iso"),
            () => Content(api, node, storage, "iso", FileColumns, "StorageContent_IsoHint",
                FileActions(api, node, storage, "iso", permissions)));
        Add("vztmpl", "StorageContent_Templates", "IconBox", kinds.Contains("vztmpl"),
            () => Content(api, node, storage, "vztmpl", FileColumns, "StorageContent_TemplatesHint",
                FileActions(api, node, storage, "vztmpl", permissions)));
        Add("import", "StorageContent_ImportTab", "IconDownload", kinds.Contains("import"),
            () => Content(api, node, storage, "import", FileColumns, "StorageContent_ImportHint",
            [
                ImportGuestAction.Create(api, node, storage) with { Lacks = _ => permissions.Missing("VM.Allocate") },
                // ESXi 저장소의 게스트는 ESXi 에 있다 — 올리거나 지울 수 없다
                ..pluginType is null or "esxi" ? [] : FileActions(api, node, storage, "import", permissions)
            ]));
        Add("snippets", "StorageContent_snippets", "IconFile", kinds.Contains("snippets"),
            () => Content(api, node, storage, "snippets", [.. FileColumns.Where(column => column.Key != "format")], "Nd_SnippetsHint", // 형식은 늘 snippet
                [DeleteAction(api, node, storage, "Nd_DeleteSnippet", permissions)], Unseen(permissions.Missing("Datastore.Allocate"))));
        Add("images", "StorageContent_Images", "IconDatabase", kinds.Contains("images") || kinds.Contains("rootdir"),
            () => DiskImages.Create(api, node, storage, permissions, openGuest));
        Add("permissions", "DcTab_Permissions", "IconLockOpen", permissions.CanAuditPermissions,
            () => DatacenterTables.AclAt(api, $"/storage/{storage}", "Cm_AclStorageHint", permissions));

        return tabs;
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> BackupsAsync(ProxmoxApiClient api, string node, string storage)
    {
        var reading = GuestsAsync(api);
        var backups = BackupRows.Sorted(await api.Storage.ContentAsync(node, storage, "backup"));
        var guests = await reading;
        return backups.Select(backup => new Dictionary<string, string>(backup) { ["guest"] = Label(backup) }).ToList();

        // 지워졌거나 볼 권한이 없는 게스트는 목록에 없다
        string Label(IReadOnlyDictionary<string, string> backup)
        {
            var vmid = Value(backup, "vmid");
            if (vmid.Length == 0) return UiText.T("Common_Unknown");
            if (guests is null) return vmid;

            var guest = guests.GetValueOrDefault(vmid);
            return $"{vmid} · {(guest is not null && BackupRows.IsOf(guest, backup) ? guest.Name : UiText.T("Bk_GuestNotListed"))}";
        }
    }

    /// <summary>번호 → 게스트. 읽지 못해도 목록은 보여야 하므로 null 로 둔다.</summary>
    internal static async Task<IReadOnlyDictionary<string, PveResource>?> GuestsAsync(ProxmoxApiClient api)
    {
        try
        {
            return (await api.GetClusterResourcesAsync()).ToDictionary(guest => guest.VmId.ToString());
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            PresentationLog.Warn($"[목록] 게스트 이름을 읽지 못함: {ex.Message}");
            return null;
        }
    }

    private static TableSpec Content(ProxmoxApiClient api, string node, string storage, string content,
        IReadOnlyList<TableColumn> columns, string hintKey, IReadOnlyList<TableAction> actions, Func<Task<TableBanner?>>? banner = null)
    {
        return new TableSpec(() => api.Storage.ContentAsync(node, storage, content), columns, hintKey, actions) { Banner = banner };
    }

    /// <summary>볼 권한이 없는 것은 서버가 알리지 않고 뺀다 — 빈 목록을 '없음'으로 알지 않게.</summary>
    internal static Func<Task<TableBanner?>>? Unseen(string? lacking) => lacking is null
        ? null
        : () => Task.FromResult<TableBanner?>(new TableBanner(UiText.T("St_ListNeedsPrivilege", lacking)) { IsInfo = true });

    /// <summary>PBS 백업 속 파일 복원 — PBS 가 아닌 것이 확실한 저장소에는 두지 않는다.</summary>
    private static IEnumerable<TableAction> RestoreActions(ProxmoxApiClient api, string node, string storage,
        string? pluginType)
    {
        if (pluginType is null or "pbs") yield return AppParts.Current.FileRestore(api, node, storage);
    }

    private static TableAction DeleteAction(ProxmoxApiClient api, string node, string storage, string confirmKey, PermissionsInfo permissions)
    {
        return new TableAction
        {
            LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true, Lacks = _ => permissions.Missing("Datastore.Allocate"),
            Confirm = row => UiText.T(confirmKey, row!["volid"]),
            Run = async (row, _) => await RunTaskAsync(api,
                api.Storage.DeleteVolumeAsync(node, storage, row!["volid"]), "StorageContent_Deleted")
        };
    }

    /// <summary>ISO·CT 템플릿·가져올 파일 — 받기·올리기와 삭제.</summary>
    private static IReadOnlyList<TableAction> FileActions(ProxmoxApiClient api, string node, string storage,
        string content, PermissionsInfo permissions)
    {
        return
        [
            ..DownloadActions(api, node, storage, content, permissions),
            DeleteAction(api, node, storage, DeleteConfirm(content), permissions)
        ];
    }

    private static string DeleteConfirm(string content) => content switch
    {
        "iso" => "St_DeleteIso",
        "vztmpl" => "St_DeleteTemplate",
        _ => "St_DeleteImport"
    };

    /// <summary>
    ///     올리기, URL 에서 받기, (템플릿은) 공식 템플릿·OCI 이미지 받기 — 만들기 마법사도 쓴다. 휴대폰은 첫 단추만 밖에 보이므로
    ///     가장 자주 쓰는 것이 앞이다. 서버가 주소에 접속하는 작업은 내부망을 들여다볼 수 있어 네트워크 권한도 있어야 한다.
    /// </summary>
    internal static IReadOnlyList<TableAction> DownloadActions(ProxmoxApiClient api, string node, string storage, string content,
        PermissionsInfo permissions)
    {
        var toStore = permissions.Missing("Datastore.AllocateTemplate");
        var toConnect = permissions.MissingOf("Datastore.AllocateTemplate", "Sys.AccessNetwork");
        var actions = new List<TableAction>
        {
            new()
            {
                LabelKey = "StorageUpload_Button", IconKey = "IconUpload", Lacks = _ => toStore,
                Run = (_, owner) => AppParts.Current.UploadAsync(api, node, storage, content, owner)
            },
            DownloadUrlAction.Create(api, node, storage, content) with { Lacks = _ => permissions is { CanSysAudit: true, CanSysModify: true } ? toStore : toConnect }
        };
        if (content != "vztmpl") return actions;

        return
        [
            CtTemplates.Action(api, node, storage) with { Lacks = _ => toStore }, .. actions,
            OciPullAction.Create(api, node, storage) with { Lacks = _ => toConnect }
        ];
    }
}
