using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>저장소의 '디스크 이미지' 탭 — VM 디스크와 CT 볼륨.</summary>
internal static class DiskImages
{
    private const string GuestKey = "_guest"; // "100 · web-01" — 서버 값이 아니라 여기서 만든다

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "volid", HeaderKey = "BackupList_File", Width = 0, Format = TableFormats.VolumeName, Mobile = MobileColumn.Summary },
        new() { Key = GuestKey, HeaderKey = "Table_Guest", Width = 140, Mobile = MobileColumn.Title },
        new() { Key = "_kind", HeaderKey = "St_Kind", Width = 90, Mobile = MobileColumn.Detail },
        new() { Key = "format", HeaderKey = "StorageContent_Format", Width = 80, Mobile = MobileColumn.Summary },
        new() { Key = "size", HeaderKey = "Table_Size", Width = 100, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary }
    ];

    /// <param name="openGuest">게스트 화면 열기 — 앱이 넣는다.</param>
    public static TableSpec Create(ProxmoxApiClient api, string node, string storage, PermissionsInfo permissions,
        Action<PveResource>? openGuest)
    {
        IReadOnlyDictionary<string, PveResource> guests = new Dictionary<string, PveResource>(); // 표를 읽을 때마다 함께 읽는다
        List<TableAction> actions = [AllocateDiskAction.Create(api, node, storage) with { Lacks = _ => permissions.Missing("Datastore.AllocateSpace") }];
        if (openGuest is not null)
            actions.Add(new TableAction
            {
                LabelKey = "Phone_OpenGuest", IconKey = "IconMonitor", NeedsSelection = true, IsDefault = true,
                AppliesTo = row => guests.ContainsKey(Value(row, "vmid")), BlockedKey = "St_NoGuest",
                Run = (row, _) =>
                {
                    openGuest(guests[row!["vmid"]]);
                    return Task.FromResult<string?>(null);
                }
            });
        actions.Add(DeleteAction(api, node, storage, openGuest) with { Lacks = _ => permissions.Missing("Datastore.Allocate") });

        return new TableSpec(async () =>
        {
            var images = await api.Storage.ContentAsync(node, storage, "images");
            var volumes = await api.Storage.ContentAsync(node, storage, "rootdir");
            guests = (await api.GetClusterOverviewAsync()).Guests.ToDictionary(g => g.VmId.ToString(CultureInfo.InvariantCulture));
            return
            [
                .. images.Select(disk => Shown(disk, disk["volid"].Contains("-state-", StringComparison.Ordinal)
                    ? "St_ContentVmState"
                    : "St_ContentVmDisk")),
                .. volumes.Select(volume => Shown(volume, "St_ContentCtVolume"))
            ];
        }, Columns, "StorageContent_ImagesHint", actions) { Banner = StorageTabs.Unseen(permissions.LackingDisks()) };

        Row Shown(Row disk, string kindKey)
        {
            var vmid = Value(disk, "vmid");
            return new Dictionary<string, string>(disk)
            {
                [GuestKey] = guests.TryGetValue(vmid, out var guest) ? $"{vmid} · {guest.Name}"
                    : vmid.Length > 0 ? $"{vmid} · {UiText.T("St_NoGuest")}" : UiText.T("St_NoGuest"),
                ["_kind"] = UiText.T(kindKey)
            };
        }
    }

    private static TableAction DeleteAction(ProxmoxApiClient api, string node, string storage, Action<PveResource>? openGuest)
    {
        return new TableAction
        {
            LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
            Run = async (row, owner) =>
            {
                DiskUse use;
                using (AppUi.ShowBusy(UiText.T("St_FindingGuest"))) use = await DiskUse.FindAsync(api, node, storage, row!);
                if (use.User is null) return await DeleteAsync(api, node, storage, row!, use, owner);

                if (openGuest is null) throw new InvalidOperationException(InUse(use, use.User));
                if (await AppUi.ConfirmAsync(owner, InUse(use, use.User), UiText.T("St_DiskInUseTitle"),
                        confirmText: UiText.T("Phone_OpenGuest")))
                    openGuest(use.User);
                return null;
            }
        };
    }

    /// <summary>쓰는 게스트가 보이지 않아도 되돌릴 수 없으므로 게스트 번호(없으면 파일 이름)를 적어야 지운다.</summary>
    private static Task<string?> DeleteAsync(ProxmoxApiClient api, string node, string storage, Row disk, DiskUse use,
        object? owner)
    {
        var volid = Value(disk, "volid");
        var vmid = Value(disk, "vmid");
        var expected = vmid.Length > 0 ? vmid : volid[(volid.LastIndexOfAny([':', '/']) + 1)..];
        return SubmitTaskAsync(api, owner, UiText.T("St_DiskDeleteTitle", volid),
        [
            new FormField
            {
                Key = "use", Kind = FormFieldKind.Section,
                LabelKey = use.IsReplica ? "St_DiskReplica" : use.Problem is null ? "St_DiskUnused" : "St_DiskUseUnknown",
                Hint = $"{NotUsed(use, node, vmid)}\n{UiText.T("St_CannotUndo")}"
            },
            new FormField
            {
                Key = ConfirmKey, LabelKey = UiText.T("St_TypeToConfirm", expected), Required = true, IsConfirmation = true
            }
        ], _ => api.Storage.DeleteVolumeAsync(node, storage, volid), "St_DiskDeleted", TypedMatches(expected));
    }

    private static string InUse(DiskUse use, PveResource user)
    {
        return use.InSnapshot
            ? UiText.T("St_DiskInSnapshot", user.VmId, user.Name, use.Place)
            : UiText.T("St_DiskInUse", user.VmId, user.Name, use.Place,
                UiText.T(user.Kind == ResourceKind.Lxc ? "GuestTab_Resources" : "GuestTab_Hardware"));
    }

    private static string NotUsed(DiskUse use, string node, string vmid)
    {
        return use switch
        {
            { IsReplica: true, Owner: { } guest } => UiText.T("St_ReplicaHint", guest.VmId, guest.Name, guest.Node),
            { Problem: { } problem } => $"{problem}\n{UiText.T("St_DiskMaybeUsed")}",
            { Owner: { } guest } when guest.Node != node => UiText.T("St_OwnerElsewhere", guest.VmId, guest.Name, guest.Node),
            { Owner: { } guest } => UiText.T("St_OwnerUnused", guest.VmId, guest.Name),
            _ when vmid.Length == 0 => UiText.T("St_NoOwner"),
            _ => UiText.T("St_OwnerGone", vmid)
        };
    }
}
