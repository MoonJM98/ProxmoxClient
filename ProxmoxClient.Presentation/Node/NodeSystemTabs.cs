using System.Net.Sockets;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Presentation.Storage;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드의 시스템 화면들 — 옵션, DNS, hosts 파일, 구독, 복제 상태.</summary>
internal static class NodeSystemTabs
{
    private static GuestOption[] Options() =>
    [
        new()
        {
            Key = "startall-onboot-delay", LabelKey = "NodeOptions_StartDelay", Number = new NumberRange(0, 300),
            EmptyLabelKey = UiText.T("Lk_DefaultIs", UiText.T("Phone_Seconds", 0))
        },
        new() { Key = "wakeonlan", LabelKey = "NodeOptions_WakeOnLan", Editor = NodeOptionEditors.WakeOnLan() },
        new()
        {
            Key = "ballooning-target", LabelKey = "NodeOptions_BallooningTarget", Number = new NumberRange(0, 100),
            EmptyLabelKey = UiText.T("Lk_DefaultIs", "80%")
        },
        new() { Key = "location", LabelKey = "Lk_NodeLocation", Editor = NodeOptionEditors.Location(), EmptyLabelKey = "Lk_LocationOfDc" }
    ];

    private static readonly IReadOnlyList<TableColumn> KeyValueColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 180 },
        new() { Key = "value", HeaderKey = "NodeSubscription_Value", Width = 0 }
    ];

    private static readonly IReadOnlyList<TableColumn> ReplicationColumns =
    [
        new() { Key = "id", HeaderKey = "Table_Id", Width = 70, MobileText = job => $"{job["_names"]} → {Value(job, "target")}" },
        new() { Key = "guest", HeaderKey = "Table_Guest", Width = 60 },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 80, Mobile = MobileColumn.Status },
        new() { Key = "target", HeaderKey = "Table_Target", Width = 70, Mobile = MobileColumn.Detail },
        new() { Key = "schedule", HeaderKey = "Table_Schedule", Width = 70, Mobile = MobileColumn.Summary, MobileText = CardText.Schedule },
        new()
        {
            Key = "last_sync", HeaderKey = "NodeReplication_LastSync", Width = 140, Format = TableFormats.EpochDate,
            Mobile = MobileColumn.Summary, MobileText = CardText.Named("last_sync", "NodeReplication_LastSync", TableFormats.EpochMinutes)
        },
        new() { Key = "next_sync", HeaderKey = "Table_NextRun", Width = 120, Format = TableFormats.NextRun },
        new() { Key = "duration", HeaderKey = "NodeReplication_Duration", Width = 80 },
        new() { Key = "fail_count", HeaderKey = "NodeReplication_Failures", Width = 60, HideWhenEmpty = true },
        new() { Key = "error", HeaderKey = "NodeReplication_Error", Width = 160, HideWhenEmpty = true, Mobile = MobileColumn.Summary },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0, Mobile = MobileColumn.Summary }
    ];

    private static readonly (string Key, string LabelKey)[] DnsFields =
    [
        ("search", "GuestSettingsWindow_25"), ("dns1", "NodeDns_Server1"), ("dns2", "NodeDns_Server2"), ("dns3", "NodeDns_Server3")
    ];

    /// <summary>표시 순서와 이름 — 구독 정보의 나머지 필드(서명 등)는 보여 주지 않는다.</summary>
    private static readonly (string Key, string LabelKey)[] SubscriptionFields =
    [
        ("productname", "NodeSubscription_Product"), ("status", "Table_State"), ("key", "NodeSubscription_Key"),
        ("serverid", "NodeSubscription_ServerId"), ("sockets", "NodeSubscription_Sockets"),
        ("level", "NodeSubscription_Level"), ("regdate", "NodeSubscription_RegDate"),
        ("nextduedate", "NodeSubscription_DueDate"), ("checktime", "NodeSubscription_CheckTime"),
        ("message", "NodeSubscription_Message")
    ];

    /// <summary>구독 상태(notfound·active 등)·등급(c·b·s·p)·확인한 시각은 사람이 읽는 말로 — 모르는 값은 그대로.</summary>
    private static string SubscriptionValue(string key, string value)
    {
        return (key, value.ToLowerInvariant()) switch
        {
            ("status", "new" or "notfound" or "active" or "invalid" or "expired" or "suspended") =>
                UiText.T("NodeSubscription_Status_" + value.ToLowerInvariant()),
            ("level", "c") => "Community",
            ("level", "b") => "Basic",
            ("level", "s") => "Standard",
            ("level", "p") => "Premium",
            ("checktime", _) => TableFormats.EpochDate(value),
            _ => value
        };
    }

    public static OptionsSpec NodeOptions(ProxmoxApiClient api, string node, bool canEdit = true)
    {
        // 서버가 모르는 설정(예: 8.3 전의 ballooning-target)은 옵션 목록이 저장 요청(target)을 보고 뺀다
        return new OptionsSpec(Options(), () => api.Nodes.GetConfigAsync(node),
            async changes => await api.Nodes.UpdateConfigAsync(node, UpdateForm(changes)),
            api.Nodes.Feature(nameof(NodesApi.UpdateConfigAsync))) { Lacking = canEdit ? null : "Sys.Modify" };
    }

    public static TableSpec Dns(ProxmoxApiClient api, string node, bool canEdit)
    {
        var edit = new TableAction
        {
            LabelKey = "Action_Edit", IconKey = "IconPencil", IsDefault = true,
            Run = (_, owner) => EditDnsAsync(api, node, owner)
        };
        return new TableSpec(async () =>
        {
            var dns = await api.Nodes.GetDnsAsync(node);
            return DnsFields.Select(f => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>
            {
                ["name"] = UiText.T(f.LabelKey),
                ["value"] = Value(dns, f.Key) is { Length: > 0 } value ? value : UiText.T("GuestOptions_NotSet")
            }).ToList();
        }, KeyValueColumns, "Nh_DnsHint", [edit.NeedingModify(canEdit)]);
    }

    /// <summary>네 값을 한 창에서 고친다 — 서버가 통째로 바꾸므로 한 칸씩 보내면 나머지가 지워진다.</summary>
    private static async Task<string?> EditDnsAsync(ProxmoxApiClient api, string node, object? owner)
    {
        var dns = await api.Nodes.GetDnsAsync(node);
        var fields = DnsFields.Select(f => new FormField
        {
            Key = f.Key, LabelKey = f.LabelKey, Initial = Value(dns, f.Key), Required = f.Key == "search",
            Hint = f.Key == "search" && !api.Nodes.ReadsAllSearchDomains ? UiText.T("Nh_DnsFirstDomainOnly") : null,
            Check = f.Key == "search" ? null : address => IsAddress(address) ? null : UiText.T("Nh_BadAddress", address)
        }).ToList();
        return await SubmitAsync(owner, "Nh_DnsEdit", fields, values => api.Nodes.SetDnsAsync(node, dns, values), "Nh_DnsSaved");

        static bool IsAddress(string text) => GuestInputChecks.IsAddress(text, AddressFamily.InterNetwork)
                                              || GuestInputChecks.IsAddress(text, AddressFamily.InterNetworkV6);
    }

    public static TextSpec Hosts(ProxmoxApiClient api, string node, bool canEdit)
    {
        return new TextSpec(async () =>
            {
                var hosts = await api.Nodes.GetHostsAsync(node);
                return (Value(hosts, "data"), Value(hosts, "digest"));
            },
            canEdit
                ? async (text, digest) => await api.Nodes.SetHostsAsync(node, text, digest)
                : null,
            "NodeHosts_Hint") { TitleKey = "NodeTab_Hosts", Lacking = canEdit ? null : "Sys.Modify" };
    }

    public static TableSpec Subscription(ProxmoxApiClient api, string node, bool canEdit)
    {
        IReadOnlyList<TableAction> actions =
        [
            new TableAction
            {
                LabelKey = "NodeSubscription_Upload", IconKey = "IconPencil",
                Run = (_, owner) => SubmitAsync(owner, "NodeSubscription_Upload",
                    [new FormField { Key = "key", LabelKey = "NodeSubscription_Key", Required = true }],
                    values => api.Nodes.SetSubscriptionKeyAsync(node, values["key"]), "NodeSubscription_Uploaded")
            },
            new TableAction
            {
                LabelKey = "NodeSubscription_Check", IconKey = "IconCheck",
                Run = async (_, _) =>
                {
                    await api.Nodes.CheckSubscriptionAsync(node);
                    return UiText.T("NodeSubscription_Checked");
                }
            },
            new TableAction
            {
                LabelKey = "NodeSubscription_Remove", IconKey = "IconTrash",
                Confirm = _ => UiText.T("NodeSubscription_RemoveConfirm", node),
                Run = async (_, _) =>
                {
                    await api.Nodes.DeleteSubscriptionAsync(node);
                    return UiText.T("NodeSubscription_Removed");
                }
            }
        ];

        return new TableSpec(async () =>
        {
            var info = await api.Nodes.GetSubscriptionAsync(node);
            return SubscriptionFields
                .Where(f => Value(info, f.Key).Length > 0)
                .Select(f => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>
                {
                    ["name"] = UiText.T(f.LabelKey), ["value"] = SubscriptionValue(f.Key, Value(info, f.Key))
                })
                .ToList();
        }, KeyValueColumns, "NodeSubscription_Hint", actions.NeedingModify(canEdit));
    }

    /// <summary>복제 상태 표 — guest 를 주면 그 게스트의 작업만.</summary>
    /// <param name="node">물을 때마다 읽는다 — 화면을 연 채 게스트를 다른 노드로 옮길 수 있다.</param>
    public static TableSpec Replication(ProxmoxApiClient api, PermissionsInfo permissions, Func<string> node, int? guest = null)
    {
        var lacks = permissions.Missing(api.Jobs.ReplicationPrivilege);
        List<TableAction> actions =
        [
            ..ClusterActions.Replication(api, node, guest, lacks),
            new()
            {
                LabelKey = "NodeReplication_RunNow", IconKey = "IconPlay", NeedsSelection = true, Lacks = _ => lacks,
                AppliesTo = row => Value(row, "disable") != "1", BlockedKey = "Nh_ReplicationOff",
                Run = async (row, _) =>
                {
                    await api.Nodes.RunReplicationNowAsync(node(), row!["id"]);
                    return UiText.T("NodeReplication_Scheduled");
                }
            },
            new()
            {
                LabelKey = "NodeReplication_Log", IconKey = "IconList", NeedsSelection = true,
                Run = async (row, owner) =>
                {
                    var lines = await api.Nodes.ReplicationLogAsync(node(), row!["id"]);
                    return AppUi.ShowText(owner, UiText.T("NodeReplication_LogTitle", row["id"]),
                        string.Join(Environment.NewLine, lines.Select(l => Value(l, "t"))));
                }
            }
        ];

        return new TableSpec(async () =>
            {
                var reading = StorageTabs.GuestsAsync(api);
                var jobs = await api.Nodes.ReplicationAsync(node(), guest);
                var guests = await reading;
                return jobs.Select(job => WithReplicationState(job, guests)).ToList();
            }, guest is null ? ReplicationColumns : ReplicationColumns.Where(column => column.Key != "guest").ToList(),
            "NodeReplication_Hint", actions) { IsLive = true };
    }

    /// <summary>
    ///     복제 작업의 상태와 일정. 서버는 꺼 둔 작업에도 다음 실행 시각과 옛 오류를 주므로 그것부터 가린다.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> WithReplicationState(IReadOnlyDictionary<string, string> job,
        IReadOnlyDictionary<string, PveResource>? guests = null)
    {
        var off = Value(job, "disable") == "1";
        return new Dictionary<string, string>(job)
        {
            ["_state"] = Value(job, "pid").Length > 0 ? "syncing"
                : Value(job, "remove_job").Length > 0 ? "deleting"
                : off ? "disabled"
                : Value(job, "error").Length > 0 ? "failed" : "ok",
            ["schedule"] = ScheduleField.OfReplication(job), ["_names"] = CardText.Guests(Value(job, "guest"), guests),
            ["fail_count"] = Value(job, "fail_count") is "0" ? "" : Value(job, "fail_count"),
            ["next_sync"] = off ? UiText.T("Mb_NextRunOff") : Value(job, "next_sync")
        };
    }
}
