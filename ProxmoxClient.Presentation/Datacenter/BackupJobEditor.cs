using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     백업 작업 편집(웹 UI dc/Backup.js + BackupJobPrune·BackupAdvancedOptions) — 일반(노드·저장소·일정·대상·방식),
///     알림, 보존(비우면 저장소 설정을 따름), 메모 템플릿, 고급(대역폭·zstd·작업자·플리싱·놓친 일정·PBS 변경 감지).
///     고른 방식에 필요한 칸만 보인다. 서버는 보존·성능·플리싱을 GET 에서 객체로 주므로 입력 형식(key=value)으로 되돌려 채운다.
/// </summary>
internal static partial class BackupJobEditor
{
    internal static readonly string[] KeepKeys =
        ["keep-last", "keep-hourly", "keep-daily", "keep-weekly", "keep-monthly", "keep-yearly"];

    internal static readonly IReadOnlyList<(string, string)> NotifyModes =
        [("", "DcBackup_NotifyAuto"), ("notification-system", "DcBackup_NotifySystem"), ("legacy-sendmail", "DcBackup_NotifyEmail")];

    internal static readonly IReadOnlyList<(string, string)> MailWhen =
        [("", "StorageField_Default"), ("always", "DcBackup_MailAlways"), ("failure", "DcBackup_MailFailure")];

    /// <summary>{{uid}} 를 아는 버전 — 그 아래 노드는 이 변수가 든 작업의 백업을 통째로 거절한다.</summary>
    private static readonly PveApiVersion NotesUid = new(9, 3);

    /// <param name="guests">더 넣을 게스트 번호 — 게스트를 고르는 방식으로 연다.</param>
    public static async Task<string?> EditAsync(ProxmoxApiClient api, string? id, object? owner,
        IReadOnlyList<string>? guests = null)
    {
        var job = id is null
            ? new Dictionary<string, string>()
            : (await api.Jobs.GetBackupJobRawAsync(id))
            .ToDictionary(kv => kv.Key,
                kv => kv.Key is "prune-backups" or "performance" or "fleecing"
                    ? PropertyString.FromJsonObject(kv.Value)
                    : kv.Value, StringComparer.Ordinal);
        var fields = await FieldsAsync(api, id is null ? null : job, guests ?? []);
        var title = id is null ? UiText.T("DcBackup_AddTitle") : UiText.T("DcBackup_EditTitle", id);

        return await SubmitAsync(owner, title, fields, values =>
        {
            var form = Collect(values, job);
            return id is null
                ? api.Jobs.CreateBackupJobAsync(NonEmpty(form))
                // 고치기에서는 고른 방식에 해당하지 않는 칸을 빈 값으로 넘겨 서버 설정에서 지운다
                : api.Jobs.UpdateBackupJobAsync(id, UpdateForm(form));
        }, id is null ? "DcBackup_Added" : "DcBackup_Updated", titleIsKey: false,
            target: api.Jobs.Feature(nameof(JobsApi.CreateBackupJobAsync)));
    }

    private static async Task<List<FormField>> FieldsAsync(ProxmoxApiClient api,
        IReadOnlyDictionary<string, string>? job, IReadOnlyList<string> added)
    {
        string V(string key, string fallback = "") =>
            job is null ? fallback : job.TryGetValue(key, out var v) ? v : string.Empty;
        FormField Number(string key, string labelKey, string hintKey, double min = 0, double max = double.PositiveInfinity) =>
            new() { Key = key, LabelKey = labelKey, Initial = V(key), Advanced = true, Number = new NumberRange(min, max),
                Hint = UiText.T(hintKey) };

        var known = await api.Storage.ListAsync();
        var storages = known.Where(s => Value(s, "disable") is not "1").ToList();
        List<(string, string)> Holding(string content) =>
            [.. storages.Where(s => Value(s, "content").Split(',').Contains(content))
                .Select(s => (s["storage"], $"{s["storage"]} ({Value(s, "type")})"))];
        // 꺼진 저장소도 종류는 안다. 볼 수 없는 저장소면 null — 두 종류의 칸을 모두 보여 적힌 값을 지우지 않는다
        bool? IsPbs(IReadOnlyDictionary<string, string> values) =>
            known.FirstOrDefault(s => s["storage"] == values["storage"]) is { } storage ? Value(storage, "type") == "pbs" : null;

        var guests = (await api.GetClusterResourcesAsync()).Where(r => r.Kind is ResourceKind.Qemu or ResourceKind.Lxc)
            .OrderBy(r => r.VmId).ToList();
        FormField Guests(string key, string labelKey, IEnumerable<string> picked) => new()
        {
            Key = key, LabelKey = labelKey, Initial = string.Join(",", picked), Required = true, NodeKey = "node",
            VisibleWhen = values => values["selection"] == key,
            // 볼 수 있는 게스트가 없으면 번호로 적는다
            Kind = guests.Count > 0 ? FormFieldKind.MultiChoice : FormFieldKind.Text,
            Guests = guests.Count > 0 ? guests : null,
            Choices = guests.Select(g => (g.VmId.ToString(), $"{g.VmId}  {g.Name} - {g.Node}")).ToList(),
            Hint = guests.Count > 0 ? null : UiText.T("DcBackup_GuestsHint")
        };
        bool HasGuestElsewhere(IReadOnlyDictionary<string, string> values) =>
            values["node"].Length > 0 && values["selection"] == "vmid" &&
            values["vmid"].Split(',').Any(id => guests.Exists(g => g.VmId.ToString() == id && g.Node != values["node"]));

        var nodes = (await api.GetNodesAsync()).Select(n => (n.Node, n.Node)).OrderBy(n => n.Item1).ToList();
        var pools = (await api.Pools.ListAsync()).Select(p => (Value(p, "poolid"), Value(p, "poolid"))).ToList();
        var prune = PropertyString.Parse(V("prune-backups"));
        var performance = PropertyString.Parse(V("performance"));
        var fleecing = PropertyString.Parse(V("fleecing"), "enabled");
        var notesHint = UiText.T("DcBackup_NotesHint");
        if (api.ServerVersion is { } version && version >= NotesUid) notesHint += "\n" + UiText.T("Dc2_NotesUid");

        var fields = new List<FormField>();
        if (job is null)
            fields.Add(new FormField { Key = "id", LabelKey = "DcBackup_JobId", Hint = UiText.T("DcBackup_JobIdHint"), Advanced = true });
        fields.AddRange(
        [
            new FormField { Key = "node", LabelKey = "Table_Node", Kind = FormFieldKind.Choice,
                Choices = [("", "DcBackup_AllNodes"), ..nodes], Initial = V("node") },
            new FormField { Key = "storage", LabelKey = "Table_Storage", Kind = FormFieldKind.Choice,
                Choices = Holding("backup"), Initial = V("storage"), Required = true },
            ScheduleField.Create(api, V("schedule", "21:00")),
            new FormField { Key = "selection", LabelKey = "DcBackup_Selection", Kind = FormFieldKind.Choice,
                Initial = added.Count > 0 ? "vmid" : SelectionOf(job),
                Choices = [("all", "DcBackup_SelectAll"), ("exclude", "Dc2_SelectExclude"),
                    ("vmid", "DcBackup_SelectGuests"), ("pool", "DcBackup_SelectPool")] },
            new FormField { Key = "_elsewhere", LabelKey = "Dc2_BackupElsewhere", Kind = FormFieldKind.Notice,
                VisibleWhen = HasGuestElsewhere },
            Guests("vmid", "DcBackup_Guests", V("vmid").Split(',', StringSplitOptions.RemoveEmptyEntries).Union(added)),
            Guests("exclude", "DcBackup_Exclude", [V("exclude")]),
            new FormField { Key = "pool", LabelKey = "DcTab_Pools", Kind = FormFieldKind.Choice, Initial = V("pool"),
                Choices = pools, Required = true, VisibleWhen = values => values["selection"] == "pool" },
            new FormField { Key = "mode", LabelKey = "Table_Mode", Kind = FormFieldKind.Choice,
                Choices = ClusterActions.BackupModes,
                Initial = V("mode", "snapshot") },
            new FormField { Key = "compress", LabelKey = "DcBackup_Compress", Kind = FormFieldKind.Choice,
                Choices = ClusterActions.CompressTypes, Initial = V("compress", "zstd") is { Length: > 0 } compress ? compress : "0",
                VisibleWhen = values => IsPbs(values) != true },
            new FormField { Key = "enabled", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
                Initial = V("enabled", "1") is "0" ? "0" : "1" },
            new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = V("comment") },

            // 알림
            new FormField { Key = "_notify", LabelKey = "DcBackup_NotifySection", Kind = FormFieldKind.Section },
            new FormField { Key = "notification-mode", LabelKey = "DcBackup_NotifyMode", Kind = FormFieldKind.Choice,
                Initial = V("notification-mode"), Choices = NotifyModes },
            new FormField { Key = "mailto", LabelKey = "DcNotify_MailTo", Initial = V("mailto"),
                Hint = UiText.T("DcBackup_MailtoHint"), VisibleWhen = SendsMail },
            new FormField { Key = "mailnotification", LabelKey = "DcBackup_MailWhen", Kind = FormFieldKind.Choice,
                Initial = V("mailnotification"), VisibleWhen = SendsMail, Choices = MailWhen },

            // 보존 — 비우면 저장소의 보존 설정을 따른다
            new FormField { Key = "_retention", LabelKey = "StorageField_Retention", Kind = FormFieldKind.Section },
            new FormField { Key = "keep-all", LabelKey = "StorageField_KeepAll", Kind = FormFieldKind.Bool,
                Initial = prune.IsOn("keep-all") ? "1" : "0", Hint = UiText.T("DcBackup_RetentionHint") },
            ..KeepKeys.Select(k => new FormField { Key = k, LabelKey = KeepLabel(k), Initial = prune.Get(k),
                Number = new NumberRange(0), VisibleWhen = values => values["keep-all"] != "1" }),

            // 메모 템플릿
            new FormField { Key = "notes-template", LabelKey = "DcBackup_NotesTemplate", Kind = FormFieldKind.Multiline,
                CanLoadFile = false, Initial = UnescapeNotes(V("notes-template")), Hint = notesHint },

            // 고급
            Number("bwlimit", "DcBackup_Bwlimit", "DcBackup_BwlimitHint"),
            new FormField { Key = "zstd", LabelKey = "DcBackup_ZstdThreads", Initial = V("zstd"), Advanced = true,
                Number = new NumberRange(0), Hint = UiText.T("DcBackup_ZstdHint"),
                VisibleWhen = values => values["compress"] == "zstd" },
            // 성능·플리싱은 한 파라미터 안의 하위 값이라 칸 이름과 달라 Requires 로 알린다(7.2+·8.2+)
            new FormField { Key = "max-workers", LabelKey = "DcBackup_MaxWorkers", Number = new NumberRange(1, 256),
                Initial = performance.Get("max-workers"), Advanced = true, Hint = UiText.T("DcBackup_MaxWorkersHint"),
                Requires = api.Jobs.Feature(nameof(JobsApi.CreateBackupJobAsync), "performance") },
            new FormField { Key = "fleecing-enabled", LabelKey = "DcBackup_Fleecing", Kind = FormFieldKind.Bool,
                Initial = fleecing.IsOn("enabled") ? "1" : "0", Advanced = true,
                Hint = UiText.T("DcBackup_FleecingHint"),
                Requires = api.Jobs.Feature(nameof(JobsApi.CreateBackupJobAsync), "fleecing") },
            new FormField { Key = "fleecing-storage", LabelKey = "DcBackup_FleecingStorage", Kind = FormFieldKind.Choice,
                Choices = Holding("images"), Initial = fleecing.Get("storage"), Required = true, Advanced = true,
                VisibleWhen = values => values["fleecing-enabled"] == "1",
                Requires = api.Jobs.Feature(nameof(JobsApi.CreateBackupJobAsync), "fleecing") },
            new FormField { Key = "repeat-missed", LabelKey = "DcBackup_RepeatMissed", Kind = FormFieldKind.Bool,
                Initial = V("repeat-missed") is "1" ? "1" : "0", Advanced = true },
            new FormField { Key = "pbs-change-detection-mode", LabelKey = "DcBackup_PbsDetection",
                Kind = FormFieldKind.Choice, Initial = V("pbs-change-detection-mode"), Advanced = true,
                VisibleWhen = values => IsPbs(values) != false,
                Choices = [("", "StorageField_Default"), ("legacy", "legacy"), ("data", "data"),
                    ("metadata", "metadata")] },
            new FormField { Key = "protected", LabelKey = "DcBackup_Protected", Kind = FormFieldKind.Bool,
                Initial = V("protected") is "1" ? "1" : "0", Advanced = true },
            Number("ionice", "DcBackup_Ionice", "DcBackup_IoniceHint", max: 8),
            Number("lockwait", "DcBackup_Lockwait", "DcBackup_LockwaitHint")
        ]);
        return fields;
    }

    /// <summary>알림 시스템만 쓰면 서버는 메일 설정을 보지 않는다.</summary>
    internal static bool SendsMail(IReadOnlyDictionary<string, string> values)
    {
        return values.GetValueOrDefault("notification-mode") != "notification-system";
    }

    /// <summary>대상 방식 — 서버에는 방식이 따로 없고 어느 칸이 있는지로 안다.</summary>
    internal static string SelectionOf(IReadOnlyDictionary<string, string>? job)
    {
        return job is null ? "all"
            : Value(job, "exclude").Length > 0 ? "exclude"
            : Value(job, "pool").Length > 0 ? "pool"
            : Value(job, "vmid").Length > 0 ? "vmid" : "all";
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

    /// <summary>
    ///     화면 칸 → 서버 값: 대상 방식 정리, 보존(prune-backups)·성능(performance)·플리싱(fleecing) 조립.
    ///     보존을 모두 비우면 빈 값(저장소 설정 따름), 끈 체크 칸은 빈 값(기본값).
    /// </summary>
    internal static Dictionary<string, string> Collect(IReadOnlyDictionary<string, string> values,
        IReadOnlyDictionary<string, string>? original = null)
    {
        string O(string key) => original is not null && original.TryGetValue(key, out var v) ? v : string.Empty;
        var form = values.Where(kv => !kv.Key.StartsWith("keep-", StringComparison.Ordinal)
                && kv.Key is not ("selection" or "max-workers" or "fleecing-enabled" or "fleecing-storage"))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        form["all"] = values["selection"] is "all" or "exclude" ? "1" : "0";
        if (form["compress"].Length == 0) form["compress"] = "zstd"; // PBS 는 늘 zstd 라 칸이 없다
        if (!SendsMail(values)) // 숨긴 칸 — 적혀 있던 값을 지우지 않는다
        {
            form.Remove("mailto");
            form.Remove("mailnotification");
        }

        if (form.TryGetValue("notes-template", out var notes)) form["notes-template"] = EscapeNotes(notes);
        form["prune-backups"] = values["keep-all"] == "1"
            ? "keep-all=1"
            : string.Join(',', KeepKeys.Where(k => values[k].Length > 0).Select(k => $"{k}={values[k]}"));
        form["performance"] = PropertyString.Parse(O("performance"))
            .With("max-workers", values.GetValueOrDefault("max-workers", "")).Format();
        form["fleecing"] = values.GetValueOrDefault("fleecing-enabled") == "1"
            ? PropertyString.Parse(O("fleecing"), "enabled").With("enabled", "1")
                .With("storage", values["fleecing-storage"]).Format()
            : string.Empty;
        foreach (var flag in new[] { "repeat-missed", "protected" })
            if (form.TryGetValue(flag, out var on) && on != "1") form[flag] = string.Empty;
        return form;
    }

    /// <summary>서버는 메모를 한 줄로 받는다 — 줄바꿈은 \n, 역슬래시는 \\ 두 글자로.</summary>
    internal static string EscapeNotes(string notes)
    {
        return notes.Replace("\r\n", "\n").Replace("\\", @"\\").Replace("\n", @"\n");
    }

    internal static string UnescapeNotes(string text)
    {
        return Escaped().Replace(text, m => m.Value == @"\n" ? "\n" : "\\");
    }

    [GeneratedRegex(@"\\[\\n]")]
    private static partial Regex Escaped();
}
