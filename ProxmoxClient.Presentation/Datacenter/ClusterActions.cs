using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>데이터센터 백업 작업·복제 화면의 추가/편집/삭제 버튼.</summary>
internal static class ClusterActions
{
    internal static readonly IReadOnlyList<(string, string)> BackupModes =
        [("snapshot", "BackupMode_Snapshot"), ("suspend", "BackupMode_Suspend"), ("stop", "BackupMode_Stop")];

    internal static readonly IReadOnlyList<(string, string)> CompressTypes =
        [("zstd", "ZSTD"), ("lzo", "LZO"), ("gzip", "GZIP"), ("0", "Compress_None")];

    // ------------------------------------------------------------ 백업 작업

    public static IReadOnlyList<TableAction> BackupJobs(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var (lacksEdit, lacksRun) = (permissions.Missing("Sys.Modify"), permissions.Missing("VM.Backup"));
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => lacksEdit,
                Run = (_, owner) => BackupJobEditor.EditAsync(api, null, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = _ => lacksEdit,
                Run = (row, owner) => BackupJobEditor.EditAsync(api, row!["id"], owner)
            },
            DeleteAction(row => UiText.T("DcBackup_DeleteConfirm", row["id"]),
                row => api.Jobs.DeleteBackupJobAsync(row["id"]), "DcBackup_Deleted") with { Lacks = _ => lacksEdit },
            new TableAction
            {
                LabelKey = "DcBackup_RunNow", IconKey = "IconPlay", NeedsSelection = true, Lacks = _ => lacksRun,
                Run = (row, owner) => RunNowAsync(api, row!["id"], owner)
            },
            new TableAction
            {
                LabelKey = "Dc2_JobDetail", IconKey = "IconList", NeedsSelection = true,
                Run = (row, owner) => Task.FromResult(AppUi.ShowView(owner,
                    UiText.T("Dc2_JobDetailTitle", row!["id"]), BackupJobDetail.View(api, row["id"])))
            },
            new TableAction
            {
                LabelKey = "DcBackup_Simulate", IconKey = "IconRefresh",
                Run = (row, owner) => SimulateScheduleAsync(api, row is null ? "21:00" : Value(row, "schedule"), owner)
            }
        ];
    }

    /// <summary>켜진 노드마다 백업을 시작한다 — 꺼진 노드의 게스트는 빠지므로 먼저 알리고, 결과도 노드마다 말한다.</summary>
    private static async Task<string?> RunNowAsync(ProxmoxApiClient api, string id, object? owner)
    {
        // 표 행은 배열을 ", " 로 이어 경로 안의 쉼표와 구분할 수 없다 — 설정을 다시 읽는다
        var job = await api.Jobs.GetBackupJobAsync(id);
        var nodes = (await api.GetNodesAsync()).ToLookup(n => n.IsOnline, n => n.Node);
        var skipped = Value(job, "node").Length > 0 ? "" : string.Join(", ", nodes[false].Order());

        var question = UiText.T("DcBackup_RunNowConfirm", id);
        if (skipped.Length > 0) question += "\n\n" + UiText.T("Dc2_BackupNodesOff", skipped);
        var title = UiText.T("DcBackup_RunNow");
        if (!await AppUi.ConfirmAsync(owner, question, title)) return null;

        using var flow = AppUi.BeginWrite(title, confirmed: true);
        var runs = await api.RunBackupJobNowAsync(job, nodes[true].Order().ToList());
        var started = runs.Count(r => r.Upid.Length > 0);
        var parts = runs.Where(r => r.Error is not null).Select(r => UiText.T("Dc2_BackupFailed", r.Node, r.Error!)).ToList();
        var failed = parts.Count > 0;
        if (started > 0) parts.Add(UiText.T("Dc2_BackupStarted", started));
        else if (!failed) parts.Add(UiText.T("Dc2_BackupNothing"));
        if (skipped.Length > 0) parts.Add(UiText.T("Dc2_BackupSkipped", skipped));
        var result = string.Join(" · ", parts);
        return failed ? throw new InvalidOperationException(result) : result;
    }

    private static readonly IReadOnlyList<TableColumn> ScheduleColumns =
    [
        new() { Key = "timestamp", HeaderKey = "Table_NextRun", Width = 0, Format = TableFormats.EpochMinutes }
    ];

    /// <summary>
    ///     일정 확인(웹 UI 의 Schedule Simulator) — 일정 식을 서버에 물어 다음 실행 시각 10개를 보여 준다.
    /// </summary>
    private static async Task<string?> SimulateScheduleAsync(ProxmoxApiClient api, string schedule, object? owner)
    {
        var values = await AppUi.SubmitFormAsync(owner, UiText.T("DcBackup_Simulate"),
        [
            ScheduleField.Create(api, schedule)
        ], form => api.Jobs.AnalyzeScheduleAsync(form["schedule"])); // 잘못된 식이면 창에서 바로 고친다
        if (values is null) return null;

        return AppUi.ShowView(owner, UiText.T("DcBackup_SimulateTitle", values["schedule"]),
            new TableSpec(() => api.Jobs.AnalyzeScheduleAsync(values["schedule"]), ScheduleColumns,
                "DcBackup_SimulateHint"));
    }

    // ------------------------------------------------------------ 복제

    /// <param name="node">이 노드의 게스트만 — 물을 때마다 읽는다. 없으면 모든 노드.</param>
    /// <param name="guest">이 게스트의 작업만.</param>
    /// <param name="lacks">필요한데 없는 권한.</param>
    public static IReadOnlyList<TableAction> Replication(ProxmoxApiClient api, Func<string>? node = null, int? guest = null, string? lacks = null)
    {
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => lacks,
                Run = (_, owner) => AddReplicationAsync(api, node?.Invoke(), guest, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = _ => lacks,
                Run = (row, owner) => EditReplicationAsync(api, row!["id"], owner)
            },
            DeleteAction(row => UiText.T("DcReplication_DeleteConfirm", row["id"]),
                row => api.Jobs.DeleteReplicationAsync(row["id"]), "DcReplication_Deleted") with { Lacks = _ => lacks }
        ];
    }

    private static async Task<string?> AddReplicationAsync(ProxmoxApiClient api, string? node, int? guest, object? owner)
    {
        var nodes = await api.GetNodesAsync();
        if (nodes.Count < 2) throw new InvalidOperationException(UiText.T("Rs_ReplicationNeedsTwoNodes"));

        var targets = PlaceChoices.OnlineNodes(nodes, except: node);
        if (targets.Count == 0) throw new InvalidOperationException(UiText.T("Rs_ReplicationNoOnlineNode"));

        var existing = await api.Jobs.ListReplicationAsync();
        // 게스트는 목록에서 — 그 게스트가 있는 노드는 대상이 될 수 없다(웹 UI 도 막는다)
        var guests = guest is not null ? [] : (await api.Cluster.ResourcesAsync("vm"))
            .Where(r => Value(r, "vmid").Length > 0 && Value(r, "template") is not "1" && (node is null || Value(r, "node") == node))
            .OrderBy(r => int.TryParse(Value(r, "vmid"), out var id) ? id : int.MaxValue)
            .ToList();
        var guestNode = guests.ToDictionary(r => Value(r, "vmid"), r => Value(r, "node"));
        IEnumerable<FormField> which = guest is not null ? [] :
        [
            new FormField
            {
                Key = "guest", LabelKey = "Table_Guest", Kind = FormFieldKind.Choice, Required = true,
                Choices = guests.Select(r => (Value(r, "vmid"),
                    $"{Value(r, "vmid")} ({Value(r, "name")}) - {Value(r, "node")}")).ToList()
            }
        ];

        return await SubmitAsync(owner, "DcReplication_AddTitle",
        [
            ..which,
            new FormField { Key = "target", LabelKey = "Table_Target", Kind = FormFieldKind.Choice, Choices = targets,
                Required = true },
            ..ReplicationFields(api, new Dictionary<string, string>())
        ], values =>
        {
            var form = NonEmpty(values);
            form.Remove("guest");
            form.Remove("enabled");
            form["id"] = NextReplicationId(existing, guest?.ToString(CultureInfo.InvariantCulture) ?? values["guest"]);
            form["type"] = "local";
            if (values["enabled"] != "1") form["disable"] = "1";
            return api.Jobs.CreateReplicationAsync(form);
        }, "DcReplication_Added", validate: values =>
        {
            if (guest is null && values["guest"].Length == 0) return UiText.T("DcReplication_PickGuest");
            if (values["target"].Length == 0) return UiText.T("DcReplication_PickTarget");
            if (guest is null && guestNode.TryGetValue(values["guest"], out var source) && source == values["target"])
                return UiText.T("DcReplication_SameNode", source);
            return RateProblem(values["rate"]);
        });
    }

    private static IReadOnlyList<FormField> ReplicationFields(ProxmoxApiClient api, IReadOnlyDictionary<string, string> job)
    {
        return
        [
            ScheduleField.Create(api, ScheduleField.OfReplication(job), required: false),
            new FormField { Key = "rate", LabelKey = "DcReplication_Rate", Trim = true, Initial = Value(job, "rate"),
                Hint = UiText.T("DcReplication_RateHint"), Number = new NumberRange(1, Decimals: true) },
            new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Value(job, "comment") },
            new FormField
            {
                Key = "enabled", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
                Initial = Value(job, "disable") is "1" ? "0" : "1"
            }
        ];
    }

    /// <summary>속도 제한(MB/s) — 비우면 제한 없음, 있으면 1 이상의 숫자.</summary>
    private static string? RateProblem(string rate)
    {
        return rate.Trim().Length == 0
               || double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r >= 1
            ? null
            : UiText.T("DcReplication_BadRate");
    }

    /// <summary>복제 작업 ID 는 "게스트-번호" — 그 게스트가 아직 쓰지 않은 가장 작은 번호를 고른다.</summary>
    internal static string NextReplicationId(IEnumerable<IReadOnlyDictionary<string, string>> existing, string guest)
    {
        var used = existing
            .Select(job => Value(job, "id"))
            .Where(id => id.StartsWith(guest + "-", StringComparison.Ordinal))
            .Select(id => int.TryParse(id[(guest.Length + 1)..], out var n) ? n : -1)
            .ToHashSet();
        var next = 0;
        while (used.Contains(next)) next++;
        return $"{guest}-{next}";
    }

    private static async Task<string?> EditReplicationAsync(ProxmoxApiClient api, string id, object? owner)
    {
        var job = await api.Jobs.GetReplicationAsync(id); // 목록에는 digest 가 없다
        return await SubmitAsync(owner, UiText.T("DcReplication_EditTitle", id), ReplicationFields(api, job), values =>
        {
            var edited = values.Where(kv => kv.Key != "enabled")
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            edited["disable"] = values["enabled"] == "1" ? "0" : "1";
            return api.Jobs.UpdateReplicationAsync(id, UpdateForm(edited), DigestGuard.Of(job));
        }, "DcReplication_Updated", titleIsKey: false, validate: values => RateProblem(values["rate"]));
    }
}
