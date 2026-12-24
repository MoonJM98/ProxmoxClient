using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>백업 하나에 하는 일 — 설정 보기, 메모, 보호, 삭제. 게스트의 백업 목록과 저장소의 백업 목록이 같이 쓴다.</summary>
public static class BackupActions
{
    /// <param name="place">이 줄의 백업이 있는 노드와 저장소.</param>
    /// <param name="canChange">메모·보호·삭제를 둘지.</param>
    public static IReadOnlyList<TableAction> Create(ProxmoxApiClient api, Func<Row, (string Node, string Storage)> place, bool canChange)
    {
        List<TableAction> actions =
        [
            new()
            {
                LabelKey = "BackupList_ShowConfig", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
                Run = async (row, owner) =>
                {
                    var volume = row!["volid"];
                    var text = await api.Guests.BackupConfigAsync(place(row).Node, volume);
                    return AppUi.ShowText(owner, UiText.T("BackupList_ConfigTitle", volume), text);
                }
            }
        ];
        if (!canChange) return actions;

        actions.Add(new TableAction
        {
            LabelKey = "NodeTab_Notes", IconKey = "IconPencil", NeedsSelection = true,
            Run = (row, owner) => EditNotesAsync(api, place(row!), row!["volid"], owner)
        });
        if (api.Storage.Feature(nameof(StorageApi.UpdateVolumeAsync)).Accepts("protected"))
            actions.AddRange([Protect(api, place, true), Protect(api, place, false)]);
        actions.Add(new TableAction
        {
            LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
            AppliesTo = row => !IsProtected(row), BlockedKey = "Bk_DeleteBlocked",
            Confirm = row => UiText.T("BackupList_DeleteConfirm", row!["volid"]),
            Run = (row, _) =>
            {
                var (node, storage) = place(row!);
                return RunTaskAsync(api, api.Storage.DeleteVolumeAsync(node, storage, row!["volid"]), "BackupList_Deleted")!;
            }
        });
        return actions;
    }

    private static bool IsProtected(Row backup) => Value(backup, "protected") is "1" or "true";

    private static TableAction Protect(ProxmoxApiClient api, Func<Row, (string Node, string Storage)> place, bool on)
    {
        return new TableAction
        {
            LabelKey = on ? "Bk_ProtectOn" : "Bk_ProtectOff", IconKey = on ? "IconShield" : "IconCircleX", NeedsSelection = true,
            AppliesTo = row => IsProtected(row) != on,
            Confirm = row => UiText.T(on ? "Bk_ProtectOnConfirm" : "Bk_ProtectOffConfirm", row!["volid"]),
            Run = async (row, _) =>
            {
                var (node, storage) = place(row!);
                await api.Storage.UpdateVolumeAsync(node, storage, row!["volid"],
                    new Dictionary<string, string> { ["protected"] = on ? "1" : "0" });
                return UiText.T(on ? "Bk_ProtectOnDone" : "Bk_ProtectOffDone");
            }
        };
    }

    private static async Task<string?> EditNotesAsync(ProxmoxApiClient api, (string Node, string Storage) place, string volume, object? owner)
    {
        // 목록에는 첫 줄만 온다 — 전체를 읽어 두지 않으면 나머지 줄을 지우게 된다
        var notes = Value(await api.Storage.VolumeAsync(place.Node, place.Storage, volume), "notes");
        var changed = false;
        await AppUi.SubmitFormAsync(owner, UiText.T("BackupList_NotesTitle", TableFormats.VolumeName(volume)),
        [
            new FormField
            {
                Key = "notes", LabelKey = "NodeTab_Notes", Kind = FormFieldKind.Multiline, Initial = notes, Trim = false, CanLoadFile = false
            }
        ], async values =>
        {
            if (values["notes"] == notes) return;

            await api.Storage.UpdateVolumeAsync(place.Node, place.Storage, volume,
                new Dictionary<string, string> { ["notes"] = values["notes"].Replace("\r\n", "\n") });
            changed = true;
        });
        return changed ? UiText.T("BackupList_Saved") : null;
    }
}
