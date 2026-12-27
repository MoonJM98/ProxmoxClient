using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Presentation.Storage;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>데이터센터 클러스터 화면의 표 — 요약·저장소·백업 작업·복제(WPF DatacenterTables 의 같은 부분).</summary>
internal static partial class DatacenterTables
{
    private static readonly IReadOnlyList<TableColumn> StatusColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 90 },
        new() { Key = "online", HeaderKey = "Table_Online", Width = 70, Format = TableFormats.Flag },
        new() { Key = "ip", HeaderKey = "Table_Address", Width = 140 },
        new() { Key = "nodeid", HeaderKey = "Table_NodeId", Width = 80 },
        new() { Key = "quorate", HeaderKey = "Table_Quorate", Width = 80, Format = TableFormats.Flag },
        new() { Key = "nodes", HeaderKey = "Table_Nodes", Width = 0 }
    ];

    private static readonly IReadOnlyList<TableColumn> StorageColumns =
    [
        new() { Key = "storage", HeaderKey = "Table_Name", Width = 100 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 90, Format = TableFormats.StorageType, Mobile = MobileColumn.Summary },
        new() { Key = "content", HeaderKey = "Table_Content", Width = 0, Format = TableFormats.StorageContent, Mobile = MobileColumn.Summary },
        new() { Key = "_target", HeaderKey = "DcStorage_PathTarget", Width = 140 },
        new() { Key = "shared", HeaderKey = "Table_Shared", Width = 60, Format = TableFormats.Flag },
        new() { Key = "disable", HeaderKey = "Table_Enabled", Width = 60, Format = TableFormats.InverseFlag, Mobile = MobileColumn.Status },
        new() { Key = "nodes", HeaderKey = "Table_Nodes", Width = 90 }
    ];

    private static readonly IReadOnlyList<TableColumn> BackupJobColumns =
    [
        new() { Key = "id", HeaderKey = "Table_Id", Width = 120 },
        new() { Key = "enabled", HeaderKey = "Table_Enabled", Width = 60, Format = TableFormats.EnabledFlag, Mobile = MobileColumn.Status },
        new() { Key = "schedule", HeaderKey = "Table_Schedule", Width = 100, Mobile = MobileColumn.Summary, MobileText = CardText.Schedule },
        new() { Key = "next-run", HeaderKey = "Table_NextRun", Width = 130, Format = TableFormats.NextRun, Mobile = MobileColumn.Summary,
            MobileText = CardText.NextRun },
        new() { Key = "storage", HeaderKey = "Table_Storage", Width = 80, Mobile = MobileColumn.Summary },
        new() { Key = "node", HeaderKey = "Table_Node", Width = 60 },
        new() { Key = "_selection", HeaderKey = "Table_Guests", Width = 110, Mobile = MobileColumn.Title, MobileText = job => job["_names"] },
        new() { Key = "mode", HeaderKey = "Table_Mode", Width = 60, Format = BackupJobDetail.Mode },
        new() { Key = "prune-backups", HeaderKey = "Dc2_Keep", Width = 110, Format = BackupJobDetail.Retention, Mobile = MobileColumn.Detail },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0, Mobile = MobileColumn.Summary }
    ];

    private static readonly IReadOnlyList<TableColumn> ReplicationColumns =
    [
        new() { Key = "id", HeaderKey = "Table_Id", Width = 110, MobileText = job => job["_names"] },
        new() { Key = "guest", HeaderKey = "Table_Guest", Width = 80 },
        new() { Key = "source", HeaderKey = "Table_Source", Width = 100, Mobile = MobileColumn.Summary, MobileText = CardText.Replication },
        new() { Key = "target", HeaderKey = "Table_Target", Width = 100, Mobile = MobileColumn.Detail },
        new() { Key = "schedule", HeaderKey = "Table_Schedule", Width = 110, Mobile = MobileColumn.Summary, MobileText = CardText.Schedule },
        new() { Key = "disable", HeaderKey = "Table_Enabled", Width = 60, Format = TableFormats.InverseFlag, Mobile = MobileColumn.Status },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0, Mobile = MobileColumn.Summary }
    ];

    public static TableSpec Summary(ProxmoxApiClient api)
    {
        return Create(() => api.Cluster.StatusAsync(), StatusColumns, "DcSummary_Hint");
    }

    public static TableSpec Storage(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new TableSpec(async () => (await api.Storage.ListAsync()).Select(WithTarget).ToList(),
            StorageColumns, "DcStorage_Hint", StorageActions.Actions(api).Needing(permissions.Missing("Datastore.Allocate")));
    }

    public static TableSpec BackupJobs(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new TableSpec(async () =>
        {
            var reading = StorageTabs.GuestsAsync(api);
            var jobs = await api.Jobs.ListBackupJobsAsync();
            var guests = await reading;
            return jobs.Select(job => WithNextRun(WithSelection(job, guests))).ToList();
        }, BackupJobColumns, "DcBackup_Hint", ClusterActions.BackupJobs(api, permissions))
        {
            Banner = () => BackupCoverage.BannerAsync(api, permissions.Missing("Sys.Modify"))
        };
    }

    /// <summary>웹 UI 의 Path/Target 열 — 유형마다 다른 위치 값(경로·서버:내보내기·풀·대상·데이터스토어).</summary>
    internal static IReadOnlyDictionary<string, string> WithTarget(IReadOnlyDictionary<string, string> row)
    {
        string V(string key) => row.TryGetValue(key, out var v) ? v : string.Empty;
        var target = V("path") is { Length: > 0 } path ? path
            : V("export") is { Length: > 0 } export ? $"{V("server")}:{export}"
            : V("share") is { Length: > 0 } share ? $"//{V("server")}/{share}"
            : V("datastore") is { Length: > 0 } store ? $"{V("server")}:{store}"
            : V("thinpool") is { Length: > 0 } thin ? $"{V("vgname")}/{thin}"
            : V("vgname") is { Length: > 0 } vg ? vg
            : V("pool") is { Length: > 0 } pool ? pool
            : V("target") is { Length: > 0 } lun ? lun
            : V("server");
        return new Dictionary<string, string>(row) { ["_target"] = target };
    }

    /// <summary>웹 UI 의 Selection 열 — 전체(제외 목록)·풀·지정 게스트. 휴대폰 카드의 제목(_names)에는 번호에 이름을 붙인다.</summary>
    internal static IReadOnlyDictionary<string, string> WithSelection(IReadOnlyDictionary<string, string> row,
        IReadOnlyDictionary<string, PveResource>? guests = null)
    {
        return new Dictionary<string, string>(row)
        {
            ["_selection"] = Selection(vmids => vmids), ["_names"] = Selection(vmids => CardText.Guests(vmids, guests))
        };

        string V(string key) => row.TryGetValue(key, out var v) ? v : string.Empty;

        string Selection(Func<string, string> show) => V("all") is "1" or "true"
            ? V("exclude") is { Length: > 0 } excluded
                ? UiText.T("DcBackup_AllExcept", show(excluded))
                : UiText.T("DcBackup_SelectAll")
            : V("pool") is { Length: > 0 } pool ? UiText.T("DcBackup_PoolSelection", pool)
            : show(V("vmid"));
    }

    /// <summary>꺼진 작업에도 서버는 다음 실행 시각을 준다 — 돌지 않으니 시각 대신 꺼졌다고 적는다.</summary>
    internal static IReadOnlyDictionary<string, string> WithNextRun(IReadOnlyDictionary<string, string> job)
    {
        return job.TryGetValue("enabled", out var enabled) && enabled is "0" or "false"
            ? new Dictionary<string, string>(job) { ["next-run"] = UiText.T("Mb_NextRunOff") }
            : job;
    }

    public static TableSpec Replication(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        return new TableSpec(async () =>
        {
            var reading = StorageTabs.GuestsAsync(api);
            var jobs = await api.Jobs.ListReplicationAsync();
            var guests = await reading;
            return jobs.Select(job => new Dictionary<string, string>(job)
            {
                ["schedule"] = ScheduleField.OfReplication(job), ["_names"] = CardText.Guests(FormHelpers.Value(job, "guest"), guests)
            }).ToList();
        }, ReplicationColumns, "DcReplication_Hint", ClusterActions.Replication(api, lacks: permissions.Missing(api.Jobs.ReplicationPrivilege)));
    }
}
