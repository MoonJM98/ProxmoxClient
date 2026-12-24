using System.Net.Sockets;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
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
        new() { Key = "id", HeaderKey = "Table_Id", Width = 70 },
        new() { Key = "guest", HeaderKey = "Table_Guest", Width = 60 },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 80, Mobile = MobileColumn.Status },
        new()
        {
            Key = "target", HeaderKey = "Table_Target", Width = 70, Mobile = MobileColumn.Summary,
            MobileText = job => "→ " + Value(job, "target")
        },
        new() { Key = "schedule", HeaderKey = "Table_Schedule", Width = 70, Mobile = MobileColumn.Summary },
        new()
        {
            Key = "last_sync", HeaderKey = "NodeReplication_LastSync", Width = 140, Format = TableFormats.EpochDate,
            Mobile = MobileColumn.Summary, MobileText = CardText.Named("last_sync", "NodeReplication_LastSync", TableFormats.EpochMinutes)
        },
        new() { Key = "next_sync", HeaderKey = "Table_NextRun", Width = 120, Format = TableFormats.NextRun },
        new() { Key = "duration", HeaderKey = "NodeReplication_Duration", Width = 80 },
        new() { Key = "fail_count", HeaderKey = "NodeReplication_Failures", Width = 60 },
        new() { Key = "error", HeaderKey = "NodeReplication_Error", Width = 0, Mobile = MobileColumn.Summary }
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

    public static OptionsSpec NodeOptions(ProxmoxApiClient api, string node)
    {
        // 서버가 모르는 설정(예: 8.3 전의 ballooning-target)은 옵션 목록이 저장 요청(target)을 보고 뺀다
        return new OptionsSpec(Options(), () => api.Nodes.GetConfigAsync(node),
            async changes => await api.Nodes.UpdateConfigAsync(node, UpdateForm(changes)),
            api.Nodes.Feature(nameof(NodesApi.UpdateConfigAsync)));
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
        }, KeyValueColumns, "Nh_DnsHint", canEdit ? [edit] : null);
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
            "NodeHosts_Hint") { TitleKey = "NodeTab_Hosts", TopAligned = true };
    }

    public static TableSpec Subscription(ProxmoxApiClient api, string node, bool canEdit)
    {
        IReadOnlyList<TableAction>? actions = canEdit
            ?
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
            ]
            : null;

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
        }, KeyValueColumns, "NodeSubscription_Hint", actions);
    }

    /// <summary>
    ///     복제 상태 표. guest 를 주면 그 게스트의 작업만 보이고, 작업 추가·삭제 버튼도 붙는다(게스트 창의 복제 탭).
    /// </summary>
    /// <param name="node">물을 때마다 읽는다 — 화면을 연 채 게스트를 다른 노드로 옮길 수 있다.</param>
    public static TableSpec Replication(ProxmoxApiClient api, Func<string> node, int? guest = null, bool canEdit = false)
    {
        var actions = new List<TableAction>
        {
            new()
            {
                LabelKey = "NodeReplication_RunNow", IconKey = "IconPlay", NeedsSelection = true,
                AppliesTo = row => Value(row, "disable") != "1", BlockedKey = "Nh_ReplicationOff",
                Run = async (row, _) =>
                {
                    await api.Nodes.RunReplicationNowAsync(node(), row!["id"]);
                    return UiText.T("NodeReplication_Scheduled");
                }
            },
            new()
            {
                LabelKey = "NodeReplication_Log", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
                Run = async (row, owner) =>
                {
                    var lines = await api.Nodes.ReplicationLogAsync(node(), row!["id"]);
                    return AppUi.ShowText(owner, UiText.T("NodeReplication_LogTitle", row["id"]),
                        string.Join(Environment.NewLine, lines.Select(l => Value(l, "t"))));
                }
            }
        };

        if (guest is { } id && canEdit)
        {
            actions.Insert(0, new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => AddGuestReplicationAsync(api, node(), id, owner)
            });
            actions.Add(DeleteAction(row => UiText.T("DcReplication_DeleteConfirm", row["id"]),
                row => api.Jobs.DeleteReplicationAsync(row["id"]), "DcReplication_Deleted"));
        }

        return new TableSpec(
            async () => (await api.Nodes.ReplicationAsync(node(), guest)).Select(WithReplicationState).ToList(),
            ReplicationColumns, "NodeReplication_Hint", actions) { IsLive = true };
    }

    /// <summary>
    ///     복제 작업의 상태와 일정. 서버는 꺼 둔 작업에도 다음 실행 시각과 옛 오류를 주므로 그것부터 가린다.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> WithReplicationState(IReadOnlyDictionary<string, string> job)
    {
        var off = Value(job, "disable") == "1";
        return new Dictionary<string, string>(job)
        {
            ["_state"] = Value(job, "pid").Length > 0 ? "syncing"
                : Value(job, "remove_job").Length > 0 ? "deleting"
                : off ? "disabled"
                : Value(job, "error").Length > 0 ? "failed" : "ok",
            ["schedule"] = ScheduleField.OfReplication(job),
            ["next_sync"] = off ? UiText.T("Mb_NextRunOff") : Value(job, "next_sync")
        };
    }

    private static async Task<string?> AddGuestReplicationAsync(ProxmoxApiClient api, string node, int guest,
        object? owner)
    {
        var targets = (await api.GetNodesAsync())
            .Where(n => n.Node != node)
            .Select(n => (n.Node, n.Node))
            .ToList();
        var existing = await api.Jobs.ListReplicationAsync();
        var vmid = guest.ToString(System.Globalization.CultureInfo.InvariantCulture);

        return await SubmitAsync(owner, "DcReplication_AddTitle",
        [
            new FormField
            {
                Key = "target", LabelKey = "Table_Target", Kind = FormFieldKind.Choice, Choices = targets,
                Required = true
            },
            ScheduleField.Create(api, ScheduleField.ReplicationDefault, required: false),
            new FormField { Key = "rate", LabelKey = "DcReplication_Rate", Number = new NumberRange(1, Decimals: true) },
            new FormField { Key = "comment", LabelKey = "Table_Comment" }
        ], values =>
        {
            var form = NonEmpty(values);
            form["id"] = ClusterActions.NextReplicationId(existing, vmid);
            form["type"] = "local";
            return api.Jobs.CreateReplicationAsync(form);
        }, "DcReplication_Added");
    }
}
