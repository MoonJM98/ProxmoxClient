using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>백업 작업 하나 — 설정을 말로 풀어 보이고, 실제로 백업할 디스크를 보인다.</summary>
internal static class BackupJobDetail
{
    private static readonly IReadOnlyList<TableColumn> SettingColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 180 },
        new() { Key = "value", HeaderKey = "NodeSubscription_Value", Width = 0 }
    ];

    private static readonly IReadOnlyList<TableColumn> DiskColumns =
    [
        new() { Key = "vmid", HeaderKey = "Table_Guest", Width = 70, Mobile = MobileColumn.Summary },
        new() { Key = "name", HeaderKey = "Table_Name", Width = 150, Mobile = MobileColumn.Title },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 60, Format = SearchTab.TypeName },
        new() { Key = "volume-id", HeaderKey = "DcBackup_VolumeKey", Width = 80, Mobile = MobileColumn.Summary },
        new() { Key = "volume-name", HeaderKey = "DcBackup_Volume", Width = 0, Mobile = MobileColumn.Summary },
        new()
        {
            Key = "volume-included", HeaderKey = "GuestTab_Backup", Width = 80, Mobile = MobileColumn.Status,
            Format = raw => raw.Length == 0 ? raw : UiText.T(raw is "1" or "true" ? "DcBackup_VolumeIncluded" : "Dc2_Excluded")
        },
        new() { Key = "volume-reason", HeaderKey = "DcBackup_VolumeReason", Width = 120, Mobile = MobileColumn.Detail }
    ];

    public static SubTabsSpec View(ProxmoxApiClient api, string id)
    {
        return new SubTabsSpec(
        [
            // 다음 실행 시각은 목록에만 있다
            ("Dc2_JobSettings", () => new TableSpec(
                async () => Settings((await api.Jobs.ListBackupJobsAsync()).First(job => job["id"] == id)), SettingColumns,
                "Dc2_JobSettingsHint")),
            ("DcBackup_Included", () => new TableSpec(() => api.GetBackupJobVolumesAsync(id), DiskColumns, "DcBackup_IncludedHint"))
        ]);
    }

    /// <summary>늘 보이는 설정과, 정해 둔 것만 보이는 고급 설정.</summary>
    internal static List<IReadOnlyDictionary<string, string>> Settings(IReadOnlyDictionary<string, string> job)
    {
        string V(string key) => Value(job, key);
        string Property(string key, string name) => PropertyString.Parse(PropertyString.FromJsonObject(V(key))).Get(name);
        string YesNo(bool on) => UiText.T(on ? "GuestOptions_Yes" : "GuestOptions_No");

        var notify = NameOf(BackupJobEditor.NotifyModes, V("notification-mode"));
        if (BackupJobEditor.SendsMail(job)) // 알림 시스템만 쓰면 남아 있는 메일 설정은 쓰이지 않는다
        {
            if (V("mailto").Length > 0) notify += $" · {V("mailto")}";
            if (V("mailnotification").Length > 0) notify += $" · {NameOf(BackupJobEditor.MailWhen, V("mailnotification"))}";
        }

        List<(string LabelKey, string Value)> rows =
        [
            ("Table_Enabled", YesNo(V("enabled") is not "0")),
            ("Table_Guests", Value(DatacenterTables.WithSelection(job), "_selection")),
            ("Table_Node", V("node") is { Length: > 0 } node ? node : UiText.T("DcBackup_AllNodes")),
            ("Table_Storage", V("storage")),
            ("Table_Schedule", V("schedule")),
            ("Table_NextRun", TableFormats.NextRun(V("next-run"))),
            ("Table_Mode", Mode(V("mode"))),
            ("StorageField_Retention", Retention(V("prune-backups"))),
            ("DcBackup_NotifySection", notify)
        ];
        (string LabelKey, string Value)[] optional =
        [
            ("DcBackup_Compress", V("compress") is { Length: > 0 } type ? NameOf(ClusterActions.CompressTypes, type) : ""),
            ("DcBackup_NotesTemplate", BackupJobEditor.UnescapeNotes(V("notes-template")).Replace('\n', ' ')),
            ("Table_Comment", V("comment")),
            ("DcBackup_RepeatMissed", V("repeat-missed") == "1" ? YesNo(true) : ""),
            ("DcBackup_Protected", V("protected") == "1" ? YesNo(true) : ""),
            ("DcBackup_Bwlimit", V("bwlimit") is { Length: > 0 } limit ? $"{limit} KiB/s" : ""),
            ("DcBackup_MaxWorkers", Property("performance", "max-workers")),
            ("DcBackup_ZstdThreads", V("zstd")),
            ("DcBackup_FleecingStorage", Property("fleecing", "storage")),
            ("DcBackup_PbsDetection", V("pbs-change-detection-mode")),
            ("DcBackup_Ionice", V("ionice")),
            ("DcBackup_Lockwait", V("lockwait"))
        ];
        return rows.Concat(optional.Where(row => row.Value.Length > 0))
            .Select(row => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>
            {
                ["name"] = UiText.T(row.LabelKey), ["value"] = row.Value
            }).ToList();
    }

    public static string Mode(string raw) => NameOf(ClusterActions.BackupModes, raw);

    /// <summary>보존 규칙을 한 줄로 — "최근 3 · 주 4". 정하지 않으면 저장소의 규칙을 따른다.</summary>
    public static string Retention(string raw)
    {
        var keep = PropertyString.Parse(PropertyString.FromJsonObject(raw));
        if (keep.IsOn("keep-all")) return UiText.T("StorageField_KeepAll");

        var parts = BackupJobEditor.KeepKeys.Where(key => keep.Get(key) is not ("" or "0"))
            .Select(key => UiText.T("Dc2_" + key.Replace('-', '_'), keep.Get(key))).ToList();
        return parts.Count > 0 ? string.Join(" · ", parts) : UiText.T("Dc2_KeepByStorage");
    }

    private static string NameOf(IReadOnlyList<(string Value, string LabelKey)> choices, string value)
    {
        return choices.FirstOrDefault(choice => choice.Value == value).LabelKey is { } key ? UiText.T(key) : value;
    }
}
