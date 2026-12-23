using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>
///     백업에서 복원 — 게스트의 백업 목록과 저장소 화면이 함께 쓴다. 새 번호로 만드는 것이 기본이고,
///     이미 있는 게스트의 번호를 넣었을 때만 그 이름을 입력받아 덮어쓴다.
/// </summary>
internal static class BackupRestore
{
    private const int MinVmId = 100;

    /// <param name="node">백업을 읽을 수 있는 노드 — 새 게스트도 그 노드에 만든다.</param>
    public static TableAction Action(ProxmoxApiClient api, Func<Row, string> node)
    {
        return new TableAction
        {
            LabelKey = "BackupList_Restore", IconKey = "IconUndo", NeedsSelection = true,
            Run = (row, owner) => RunAsync(api, node(row!), row!, owner)
        };
    }

    private static async Task<string?> RunAsync(ProxmoxApiClient api, string node, Row backup, object? owner)
    {
        if (KindOf(backup) is not { } kind) return Loc.T("Guest2_RestoreUnknown");

        var isVm = kind == ResourceKind.Qemu;
        var guests = (await api.GetClusterResourcesAsync()).ToDictionary(g => g.VmId);
        var original = int.TryParse(Value(backup, "vmid"), out var id) ? id : 0;
        // 볼 권한이 없는 게스트가 쓰는 번호일 수도 있어 서버에 묻는다
        var originalFree = original >= MinVmId && !guests.ContainsKey(original) && await api.IsVmIdFreeAsync(original);
        var target = originalFree ? original : await api.GetNextVmIdAsync();
        var storages = (await api.Storage.NodeStoragesAsync(node, isVm ? "images" : "rootdir"))
            .Select(StorageInfo.From).ToList();
        var storageChoices = PlaceChoices.Of(storages)
            .Prepend((string.Empty, "BackupList_OriginalStorage"))
            .ToList();
        var title = Loc.T("Guest2_RestoreTitle", kind.Label(), original, TableFormats.EpochDate(Value(backup, "ctime")));

        var upid = string.Empty;
        async Task SendAsync(Row values)
        {
            guests.TryGetValue(int.Parse(values["vmid"]), out var overwritten);
            // 덮어쓰기는 이름을 적어 따로 확인한다 — 취소하면 번호를 바꿀 수 있게 창이 그대로 남는다
            if (overwritten is not null && !await ConfirmOverwriteAsync(overwritten))
                throw new WriteCancelledException("POST", node);

            using var flow = overwritten is null ? null : WriteConfirmation.Begin(title, confirmed: true);
            if (overwritten is not null && overwritten.Status != "stopped")
                using (AppServices.Dialogs.ShowBusy(Loc.T("Guest2_Stopping", overwritten.VmId, overwritten.Name)))
                    await GuestLifecycleActions.StopAsync(api, overwritten);

            upid = await api.Guests.CreateAsync(node, kind, Request(values, isVm, backup, overwritten is not null));
        }

        var values = await FormDialog.SubmitAsync(title,
        [
            new FormField
            {
                Key = "vmid", LabelKey = "BackupList_TargetId", Required = true, Initial = target?.ToString() ?? string.Empty,
                Hint = originalFree ? Loc.T("Guest2_RestoreIdFree", original)
                    : guests.TryGetValue(original, out var existing) ? Loc.T("Guest2_RestoreIdNew", original, existing.Name)
                    : null
            },
            new FormField { Key = "storage", LabelKey = "Table_Storage", Kind = FormFieldKind.Choice, Choices = storageChoices },
            // 원래 게스트가 남아 있으면 MAC 주소가 겹치지 않게 새로 만든다. 지워진 게스트는 원래 주소를 살린다
            new FormField
            {
                Key = "unique", LabelKey = "BackupList_Unique", Kind = FormFieldKind.Bool, Initial = originalFree ? "0" : "1",
                Hint = Loc.T("Guest2_RestoreUniqueHint")
            },
            new FormField { Key = "start", LabelKey = "BackupList_StartAfter", Kind = FormFieldKind.Bool },
            ..OptionFields(api, isVm, backup)
        ], SendAsync, form => Validate(form, kind, node, guests));
        if (values is null) return null;

        // 몇 분에서 몇 시간이 걸린다 — 진행률이 나오는 작업 로그를 바로 보인다(웹 UI 와 같음)
        var task = ProxmoxApiClient.ParseUpid(upid);
        task.Status = "running";
        TaskLogViewer.Show(api, task, owner);
        return Loc.T("Guest2_RestoreStarted", values["vmid"]);
    }

    /// <summary>백업한 게스트의 종류 — 웹 UI 와 같은 규칙(PBS 는 형식, 그 밖은 vzdump 파일 이름). 모르면 null.</summary>
    private static ResourceKind? KindOf(Row backup)
    {
        var volume = Value(backup, "volid");
        return Value(backup, "format") switch
        {
            "pbs-vm" => ResourceKind.Qemu,
            "pbs-ct" => ResourceKind.Lxc,
            _ when volume.Contains(":backup/vzdump-qemu-") => ResourceKind.Qemu,
            _ when volume.Contains(":backup/vzdump-lxc-") || volume.Contains(":backup/vzdump-openvz-") => ResourceKind.Lxc,
            _ => null
        };
    }

    /// <summary>덮어쓸 게스트의 이름을 그대로 입력해야 진행한다.</summary>
    private static async Task<bool> ConfirmOverwriteAsync(PveResource guest)
    {
        var text = Loc.T("Guest2_OverwriteText");
        if (guest.Status != "stopped") text += "\n" + Loc.T("Guest2_OverwriteRunning");
        return await FormDialog.ShowAsync(Loc.T("Guest2_OverwriteTitle", guest.VmId, guest.Name),
        [
            new FormField { Key = "warning", LabelKey = "Guest2_OverwriteWarning", Kind = FormFieldKind.Section, Hint = text },
            TypeToConfirmField()
        ], TypedMatches(guest.Name)) is not null;
    }

    private static string? Validate(Row values, ResourceKind kind, string node, IReadOnlyDictionary<int, PveResource> guests)
    {
        if (!int.TryParse(values["vmid"], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id < MinVmId)
            return Loc.T("Guest2_BadVmId");
        if (guests.TryGetValue(id, out var guest))
        {
            if (guest.Kind != kind) return Loc.T("Guest2_OverwriteOtherKind", id, guest.Name, guest.Kind.Label());
            if (guest.Node != node) return Loc.T("Guest2_OverwriteOtherNode", id, guest.Name, guest.Node);
        }

        return values["bwlimit"].Length == 0 || values["bwlimit"].All(char.IsAsciiDigit)
            ? null
            : Loc.T("BackupList_BwLimitHint");
    }

    private static Dictionary<string, string> Request(Row values, bool isVm, Row backup, bool overwrite)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["vmid"] = values["vmid"],
            [isVm ? "archive" : "ostemplate"] = backup["volid"],
            ["start"] = values["start"]
        };
        if (!isVm) form["restore"] = "1";
        if (overwrite) form["force"] = "1";
        else form["unique"] = values["unique"];
        if (values["storage"].Length > 0) form["storage"] = values["storage"];
        if (values["bwlimit"].Length > 0) form["bwlimit"] = values["bwlimit"];
        if (Value(values, "unprivileged").Length > 0) form["unprivileged"] = values["unprivileged"];
        if (Value(values, "live-restore") == "1")
        {
            form["live-restore"] = "1";
            form.Remove("start"); // 실시간 복원은 서버가 바로 켠다
        }

        return form;
    }

    /// <summary>
    ///     복원 추가 설정 — 대역폭 제한(bwlimit, KiB/s), VM 은 PBS 백업일 때 실시간 복원(live-restore: 복원하면서 바로 켠다),
    ///     CT 는 권한 없는(unprivileged) 컨테이너 여부를 백업과 다르게 정할 수 있다.
    /// </summary>
    private static IEnumerable<FormField> OptionFields(ProxmoxApiClient api, bool isVm, Row backup)
    {
        if (isVm && Value(backup, "format") == "pbs-vm")
            yield return new FormField
            {
                Key = "live-restore", LabelKey = "BackupList_LiveRestore", Kind = FormFieldKind.Bool,
                Initial = "0", Hint = Loc.T("BackupList_LiveRestoreHint"),
                Requires = api.Guests.Feature(nameof(GuestsApi.CreateAsync), "live-restore")
            };
        yield return new FormField
        {
            Key = "bwlimit", LabelKey = "BackupList_BwLimit", Hint = Loc.T("BackupList_BwLimitHint"), Advanced = true
        };
        if (!isVm)
            yield return new FormField
            {
                Key = "unprivileged", LabelKey = "BackupList_Unprivileged", Kind = FormFieldKind.Choice,
                Choices = [("", "BackupList_FromBackup"), ("1", "BackupList_Unprivileged1"), ("0", "BackupList_Unprivileged0")],
                Advanced = true
            };
    }
}
