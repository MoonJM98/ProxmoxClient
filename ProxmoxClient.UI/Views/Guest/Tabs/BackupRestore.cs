using System.Globalization;
using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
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
internal static partial class BackupRestore
{
    private const int MinVmId = 100;
    private const string AllowOtherGuest = "allow-identity-mismatch";

    /// <param name="node">백업을 읽을 수 있는 노드 — 새 게스트도 그 노드에 만든다.</param>
    public static TableAction Action(ProxmoxApiClient api, Func<Row, string> node, PermissionsInfo permissions)
    {
        return new TableAction
        {
            LabelKey = "BackupList_Restore", IconKey = "IconUndo", NeedsSelection = true, Lacks = _ => permissions.Missing("VM.Allocate", "VM.Backup"),
            Run = (row, owner) => RunAsync(api, node(row!), row!, permissions.CanAllocate, owner)
        };
    }

    /// <param name="canAllocate">게스트를 새로 만들 수 있는지 — 아니면 서버는 이미 있는 게스트에 덮어쓰는 것만 받는다.</param>
    private static async Task<string?> RunAsync(ProxmoxApiClient api, string node, Row backup, bool canAllocate, object? owner)
    {
        if (BackupRows.KindOf(backup) is not { } kind) throw new InvalidOperationException(Loc.T("Guest2_RestoreUnknown"));

        var isVm = kind == ResourceKind.Qemu;
        var reading = ReadConfigAsync(api, node, backup);
        var guests = (await api.GetClusterResourcesAsync()).ToDictionary(g => g.VmId);
        var original = int.TryParse(Value(backup, "vmid"), out var id) ? id : 0;
        var existing = guests.GetValueOrDefault(original);
        if (!canAllocate && (existing is null || existing.Kind != kind || existing.Node != node))
            throw new InvalidOperationException(Loc.T("Bk_RestoreNeedsAllocate", original));

        // 볼 권한이 없는 게스트가 쓰는 번호일 수도 있어 서버에 묻는다
        var originalFree = original >= MinVmId && existing is null && await api.IsVmIdFreeAsync(original);
        var target = originalFree ? original : await api.GetNextVmIdAsync();
        var storages = (await StorageInfo.LoadAsync(api, node, isVm ? "images" : "rootdir")).Where(s => !s.IsExistingOnly).ToList();
        var config = await reading;
        var title = Loc.T("Guest2_RestoreTitle", kind.Label(), original, TableFormats.EpochMinutes(Value(backup, "ctime")));

        var upid = string.Empty;
        async Task SendAsync(Row values)
        {
            var vmid = int.Parse(values["vmid"]);
            var request = Request(values, isVm, backup, guests.TryGetValue(vmid, out var overwritten));
            if (overwritten is null) await NewGuestId.EnsureFreeAsync(api, vmid);
            else
            {
                var current = await api.GetGuestConfigAsync(overwritten.Node, overwritten.Kind, overwritten.VmId);
                GuestLifecycleActions.EnsureUnprotected(overwritten, current);
                // 덮어쓰기는 이름을 적어 따로 확인한다 — 취소하면 번호를 바꿀 수 있게 창이 그대로 남는다
                var agreed = await ConfirmOverwriteAsync(api, overwritten, current, config) ?? throw new WriteCancelledException("POST", node);
                if (Value(agreed, AllowOtherGuest) == "1") request[AllowOtherGuest] = "1";
            }

            using var flow = overwritten is null ? null : WriteConfirmation.Begin(title, confirmed: true);
            Task<string> CreateAsync() => api.Guests.CreateAsync(node, kind, request);
            if (overwritten is null || overwritten.Status == "stopped") upid = await CreateAsync();
            else
                using (AppServices.Dialogs.ShowBusy(Loc.T("Guest2_Stopping", overwritten.VmId, overwritten.Name)))
                    upid = await GuestLifecycleActions.StopThenAsync(api, overwritten, CreateAsync);
        }

        var values = await FormDialog.SubmitAsync(title,
        [
            ..Value(backup, "verification") == "failed" ? new[] { VerifyWarning() } : [],
            canAllocate
                ? new FormField
                {
                    Key = "vmid", LabelKey = "BackupList_TargetId", Required = true, Initial = target?.ToString() ?? string.Empty, Number = NumberRange.VmId,
                    Hint = originalFree ? Loc.T("Guest2_RestoreIdFree", original)
                        : existing is not null ? Loc.T("Guest2_RestoreIdNew", original, existing.Name)
                        : null
                }
                : new FormField
                {
                    Key = "vmid", LabelKey = "BackupList_TargetId", Kind = FormFieldKind.Choice, Initial = $"{original}",
                    Choices = [($"{original}", $"{original} · {existing!.Name}")], Hint = Loc.T("Bk_RestoreOverOnly")
                },
            isVm ? VmStorage(storages, config) : CtStorage(storages, config),
            // 원래 게스트가 남아 있으면 MAC 주소가 겹치지 않게 새로 만든다. 지워진 게스트는 원래 주소를 살린다
            new FormField
            {
                Key = "unique", LabelKey = "BackupList_Unique", Kind = FormFieldKind.Bool, Initial = originalFree ? "0" : "1",
                Hint = Loc.T("Guest2_RestoreUniqueHint"), VisibleWhen = _ => canAllocate
            },
            new FormField { Key = "start", LabelKey = "BackupList_StartAfter", Kind = FormFieldKind.Bool },
            new FormField
            {
                Key = "ha-managed", LabelKey = "Bk_AddToHa", Kind = FormFieldKind.Bool,
                Requires = api.Guests.Feature(nameof(GuestsApi.CreateAsync), "ha-managed")
            },
            ..OptionFields(api, isVm, backup),
            ..ChangeFields(isVm, config)
        ], SendAsync, form => Validate(form, kind, node, guests));
        if (values is null) return null;

        // 몇 분에서 몇 시간이 걸린다 — 진행률이 나오는 작업 로그를 바로 보인다(웹 UI 와 같음)
        var task = ProxmoxApiClient.ParseUpid(upid);
        task.Status = "running";
        TaskLogViewer.Show(api, task, owner);
        return Loc.T("Guest2_RestoreStarted", values["vmid"]);
    }

    private static FormField VerifyWarning() => new()
    {
        Key = "verify", LabelKey = "Bk_VerifyFailedTitle", Kind = FormFieldKind.Notice, Hint = Loc.T("Bk_VerifyFailedText")
    };

    /// <summary>백업 안의 설정 — 읽지 못해도(권한 없음 등) 복원은 할 수 있으므로 null 로 둔다.</summary>
    private static async Task<BackupConfig?> ReadConfigAsync(ProxmoxApiClient api, string node, Row backup)
    {
        try
        {
            return BackupConfig.Parse(await api.Guests.BackupConfigAsync(node, backup["volid"]));
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            PresentationLog.Warn($"[복원] 백업 안의 설정을 읽지 못함: {ex.Message}");
            return null;
        }
    }

    /// <summary>VM 은 비우면 디스크마다 백업 당시 저장소에 만든다. 그 저장소가 이 노드에 없으면 골라야 한다.</summary>
    private static FormField VmStorage(IReadOnlyList<StorageInfo> storages, BackupConfig? config)
    {
        var original = config?.DiskStorages.Distinct().ToList() ?? [];
        var missing = original.Where(name => storages.All(s => s.Id != name)).ToList();
        var names = string.Join(", ", missing.Where(name => name.Length > 0));
        return new FormField
        {
            Key = "storage", LabelKey = "Table_Storage", Kind = FormFieldKind.Choice, Required = missing.Count > 0,
            Choices =
            [
                ..missing.Count > 0 ? [] : new[] { (string.Empty, original.Count > 0 ? Loc.T("Bk_OriginalStorages", string.Join(", ", original)) : "BackupList_OriginalStorage") },
                ..PlaceChoices.Of(storages)
            ],
            Hint = missing.Count == 0 ? null : names.Length > 0 ? Loc.T("Bk_OriginalStorageGone", names) : Loc.T("Bk_OriginalStorageUnknown")
        };
    }

    /// <summary>CT 는 서버가 원래 저장소를 찾아 주지 않는다 — 비우면 local 에 만들려 하므로 늘 고르게 한다.</summary>
    private static FormField CtStorage(IReadOnlyList<StorageInfo> storages, BackupConfig? config)
    {
        return new FormField
        {
            Key = "storage", LabelKey = "Table_Storage", Kind = FormFieldKind.Choice, Required = true, Choices = PlaceChoices.Of(storages),
            Initial = (storages.FirstOrDefault(s => s.Id == config?.RootStorage) ?? storages.FirstOrDefault())?.Id ?? string.Empty,
            Hint = Loc.T("Bk_RestoreCtStorageHint")
        };
    }

    /// <summary>덮어쓸 게스트의 이름을 그대로 입력해야 진행한다. 취소하면 null.</summary>
    private static async Task<Row?> ConfirmOverwriteAsync(ProxmoxApiClient api, PveResource guest, Row current, BackupConfig? config)
    {
        var text = Loc.T("Guest2_OverwriteText");
        if (guest.Status != "stopped") text += "\n" + Loc.T("Guest2_OverwriteRunning");
        if (guest.Kind == ResourceKind.Lxc) text += MountPoints(current);

        var other = await IsOtherGuestAsync(api, guest, config);
        var typed = TypedMatches(guest.Name);
        return await FormDialog.ShowAsync(Loc.T("Guest2_OverwriteTitle", guest.VmId, guest.Name),
        [
            new FormField { Key = "warning", LabelKey = "Guest2_OverwriteWarning", Kind = FormFieldKind.Notice, Hint = text },
            ..other == true
                ? new[] { new FormField { Key = "other", LabelKey = "Bk_OtherGuest", Kind = FormFieldKind.Notice, Hint = Loc.T("Bk_OtherGuestText") } }
                : [],
            ..other != false ? new[] { new FormField { Key = AllowOtherGuest, LabelKey = "Bk_AllowOtherGuest", Kind = FormFieldKind.Bool } } : [],
            TypeToConfirmField("Guest2_Overwrite", guest.Name)
        ], values => other == true && values[AllowOtherGuest] != "1" ? Loc.T("Bk_AllowOtherGuestNeeded") : typed(values));
    }

    /// <summary>
    ///     다른 게스트의 백업인가 — 서버(9.3)는 고유 ID 가 다르면 허용한다고 알려야 덮어쓴다. 어느 한쪽에 고유 ID 가 없으면
    ///     서버도 보지 않는다. 읽지 못했으면 null.
    /// </summary>
    private static async Task<bool?> IsOtherGuestAsync(ProxmoxApiClient api, PveResource guest, BackupConfig? config)
    {
        if (!api.Guests.Feature(nameof(GuestsApi.CreateAsync), AllowOtherGuest).IsAvailable) return false;
        if (config is null) return null;
        if (config.Uid.Length == 0) return false;

        try
        {
            return await api.Guests.UidAsync(guest) is { Length: > 0 } uid && uid != config.Uid;
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            PresentationLog.Warn($"[복원] 게스트 {guest.VmId} 의 고유 ID 를 읽지 못함: {ex.Message}");
            return null;
        }
    }

    /// <summary>CT 에 따로 붙인 볼륨도 함께 지워진다. 호스트의 폴더·장치('/'로 시작)를 붙인 것은 남는다.</summary>
    private static string MountPoints(Row config)
    {
        var mounts = config.Where(item => MountPoint().IsMatch(item.Key))
            .Select(item => (item.Key, Value: PropertyString.Parse(item.Value, "volume")))
            .Where(item => !item.Value.Get("volume").StartsWith('/'))
            .OrderBy(item => item.Key.Length).ThenBy(item => item.Key, StringComparer.Ordinal)
            .Select(item => $"\n{item.Key} · {item.Value.Get("volume")} · {item.Value.Get("mp")}").ToList();
        return mounts.Count == 0 ? string.Empty : "\n" + Loc.T("Bk_OverwriteMounts") + string.Concat(mounts);
    }

    [GeneratedRegex(@"^mp\d+$")]
    private static partial Regex MountPoint();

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
        foreach (var option in new[] { "storage", "bwlimit", "unprivileged", "name", "hostname", "cores", "sockets", "memory" })
            if (Value(values, option) is { Length: > 0 } value) form[option] = value;
        if (Value(values, "ha-managed") == "1") form["ha-managed"] = "1";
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
            Key = "bwlimit", LabelKey = "BackupList_BwLimit", Hint = Loc.T("BackupList_BwLimitHint"), Advanced = true, Number = new NumberRange(0)
        };
        if (!isVm)
            yield return new FormField
            {
                Key = "unprivileged", LabelKey = "BackupList_Unprivileged", Kind = FormFieldKind.Choice,
                Choices = [("", "BackupList_FromBackup"), ("1", "BackupList_Unprivileged1"), ("0", "BackupList_Unprivileged0")],
                Advanced = true
            };
    }

    /// <summary>복원하면서 바꿀 설정 — 백업에 든 값을 흐리게 보이고, 적은 것만 보낸다.</summary>
    private static IEnumerable<FormField> ChangeFields(bool isVm, BackupConfig? config)
    {
        var name = isVm ? "name" : "hostname";
        yield return new FormField
        {
            Key = "changes", LabelKey = "Bk_RestoreChanges", Kind = FormFieldKind.Section, Advanced = true, Hint = Loc.T("Bk_RestoreChangesHint")
        };
        yield return new FormField
        {
            Key = name, LabelKey = isVm ? "MainWindow_40" : "Wz_Hostname", Placeholder = config?[name] ?? string.Empty,
            Check = WizardChecks.Name, Advanced = true
        };
        yield return new FormField
        {
            Key = "cores", LabelKey = "HwEd_Cores", Placeholder = config?["cores"] ?? string.Empty, Number = new NumberRange(1), Advanced = true
        };
        if (isVm)
            yield return new FormField
            {
                Key = "sockets", LabelKey = "HwEd_Sockets", Placeholder = config?["sockets"] ?? string.Empty, Number = new NumberRange(1), Advanced = true
            };
        yield return new FormField
        {
            Key = "memory", LabelKey = "HwEd_MemoryMiB", Placeholder = config?.Memory ?? string.Empty, Number = new NumberRange(16), Advanced = true
        };
    }
}
