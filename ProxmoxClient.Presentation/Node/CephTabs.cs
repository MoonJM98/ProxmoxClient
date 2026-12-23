using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     노드 Ceph 화면 — 상태·설정·모니터·매니저·OSD·CephFS·풀·로그. Ceph 가 설치되지 않은 노드는 각 탭에 '설치되지
///     않음' 안내가 보이며, 모니터 탭의 'Ceph 설치'로 설치 마법사를 연다.
/// </summary>
internal static class CephTabs
{
    private static readonly IReadOnlyList<TableColumn> OsdColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 90 },
        new() { Key = "host", HeaderKey = "Table_Node", Width = 110, Mobile = MobileColumn.Summary },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 70, Mobile = MobileColumn.Status },
        new() { Key = "in", HeaderKey = "CephTab_In", Width = 50, Format = TableFormats.Flag },
        new() { Key = "device_class", HeaderKey = "CephTab_Class", Width = 70, Mobile = MobileColumn.Summary },
        new() { Key = "total_space", HeaderKey = "Table_Size", Width = 100, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary },
        new() { Key = "percent_used", HeaderKey = "CephTab_UsedPercent", Width = 80, Format = UsedPercent, Mobile = MobileColumn.Summary },
        new() { Key = "ceph_version_short", HeaderKey = "CephTab_Version", Width = 0 }
    ];

    private static readonly IReadOnlyList<TableColumn> PoolColumns =
    [
        new() { Key = "pool_name", HeaderKey = "Table_Name", Width = 0 },
        new() { Key = "size", HeaderKey = "CephTab_Size", Width = 60 },
        new() { Key = "min_size", HeaderKey = "CephTab_MinSize", Width = 70 },
        new() { Key = "pg_num", HeaderKey = "CephTab_PgNum", Width = 60 },
        new() { Key = "pg_autoscale_mode", HeaderKey = "CephTab_Autoscale", Width = 90 },
        new() { Key = "crush_rule_name", HeaderKey = "CephTab_CrushRule", Width = 130, Mobile = MobileColumn.Summary },
        new() { Key = "bytes_used", HeaderKey = "NodeDisks_Used", Width = 100, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary }
    ];

    public static SubTabsSpec Create(ProxmoxApiClient api, string node, bool canEdit, bool canConsole)
    {
        var install = new List<TableAction>();
        if (canConsole) install.Add(AppParts.Current.CephInstall(api, node));
        if (canEdit) install.Add(CephManage.Init(api, node));
        return new SubTabsSpec(new List<SubTabSpec>
        {
            new("DcHa_Status", () => new CephStatusSpec(() => Guard(() => api.Ceph.StatusJsonAsync(node)),
                "CephTab_StatusHint")),
            new("CephTab_Config", () => new TextSpec(async () => (await Guard(() => api.Ceph.ConfigTextAsync(node)),
                string.Empty), null, "CephTab_ConfigHint") { TopAligned = true }),
            new("CephTab_Monitors", () => CephManage.Service(api, node, "mon", "CephTab_MonitorsHint",
                canEdit, install)),
            new("CephTab_Managers", () => CephManage.Service(api, node, "mgr", "CephTab_ManagersHint",
                canEdit)),
            new("CephTab_Osd", () => new TableSpec(
                async () => (await Guard(() => api.GetCephOsdsAsync(node))).Select(WithOsdState).ToList(), OsdColumns,
                "CephTab_OsdHint",
                canEdit
                    ?
                    [
                        ..CephManage.OsdLifecycle(api, node), ..OsdActions(api, node),
                        ..CephExtras.DaemonControls(api, node, row => $"osd.{Value(row, "id")}"),
                        CephExtras.OsdDetails(api, node), CephExtras.OsdLvInfo(api, node),
                        CephMaintenance.NodeOsdRestart(api, node)
                    ]
                    : [CephExtras.OsdDetails(api, node), CephExtras.OsdLvInfo(api, node)]) { IsLive = true }),
            new("CephTab_CephFs", () => CephManage.FileSystems(api, node, canEdit)),
            new("CephFlags_Tab", () => CephExtras.Flags(api, node, canEdit)),
            CephMaintenance.MutesTab(api, canEdit),
            new("CephTab_Pools", () => new TableSpec(() => Guard(() => api.Ceph.ListPoolsAsync(node)), PoolColumns,
                "CephTab_PoolsHint", canEdit ? PoolActions(api, node) : [CephExtras.PoolStatus(api, node)])),
            new("CephTab_Crush", () => new TextSpec(async () => (await Guard(() => api.Ceph.CrushMapAsync(node)),
                string.Empty), null, "CephTab_CrushHint") { TopAligned = true }),
            new("CephTab_ConfigDb", () => new TableSpec(() => Guard(() => api.Ceph.ConfigDbAsync(node)),
                CephExtras.ConfigDbColumns, "CephTab_ConfigDbHint"),
                api.Ceph.Feature(nameof(CephApi.ConfigDbAsync))),
            new("DcFirewall_Log", () => new TextSpec(async () =>
            {
                var lines = await Guard(() => api.Ceph.LogAsync(node));
                return (string.Join('\n', lines.Select(l => Value(l, "t"))), string.Empty);
            }, null, "CephTab_LogHint") { LogName = $"ceph-{node}" })
        });
    }

    /// <summary>OSD 상태 — 떠 있어도 빠져 있으면(in=0) 데이터를 담지 않으므로 'out' 으로 보인다.</summary>
    private static IReadOnlyDictionary<string, string> WithOsdState(IReadOnlyDictionary<string, string> osd)
    {
        var status = Value(osd, "status");
        return new Dictionary<string, string>(osd)
        {
            ["_state"] = status == "up" && Value(osd, "in") == "0" ? "out" : status
        };
    }

    private static string UsedPercent(string raw)
    {
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
            ? percent.ToString("0.0", CultureInfo.CurrentCulture) + " %"
            : raw;
    }

    /// <summary>
    ///     Ceph 가 설치되지 않은 노드는 서버가 "binary not installed: /usr/bin/ceph-mon" 같은 HTTP 500 을 준다 —
    ///     원문 대신 설치 안내로 바꾼다(웹 UI 의 "Ceph not installed" 와 같은 뜻).
    /// </summary>
    internal static async Task<T> Guard<T>(Func<Task<T>> load)
    {
        try
        {
            return await load();
        }
        catch (ProxmoxApiException ex) when (IsNotInstalled(ex))
        {
            throw new ProxmoxApiException(UiText.T("CephTab_NotInstalled"));
        }
    }

    internal static bool IsNotInstalled(ProxmoxApiException ex)
    {
        return ex.StatusCode == 500 && ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>OSD 넣기(in)·빼기(out)·스크럽 — 빼면 데이터가 다른 OSD 로 옮겨지기 시작한다.</summary>
    private static IReadOnlyList<TableAction> OsdActions(ProxmoxApiClient api, string node)
    {
        TableAction OsdAction(string labelKey, string iconKey, string verb, string? confirmKey) => new()
        {
            LabelKey = labelKey, IconKey = iconKey, NeedsSelection = true,
            AppliesTo = verb == "scrub" ? null : row => Value(row, "in") == "0" == (verb == "in"),
            Confirm = confirmKey is null ? null : row => UiText.T(confirmKey, Value(row!, "name")),
            Run = async (row, _) =>
            {
                var osd = row!;
                await api.Ceph.OsdCommandAsync(node, Value(osd, "id"), verb);
                return UiText.T("CephTab_OsdDone", Value(osd, "name"));
            }
        };

        return
        [
            OsdAction("CephTab_OsdIn", "IconPlay", "in", null),
            OsdAction("CephTab_OsdOut", "IconSquare", "out", "CephTab_OsdOutConfirm"),
            OsdAction("CephTab_Scrub", "IconRefresh", "scrub", null)
        ];
    }

    private static IReadOnlyList<TableAction> PoolActions(ProxmoxApiClient api, string node)
    {
        return
        [
            CephExtras.EditPool(api, node),
            CephExtras.PoolStatus(api, node),
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus",
                Run = (_, owner) => SubmitTaskAsync(api, owner, UiText.T("CephTab_AddPool"),
                [
                    new FormField { Key = "name", LabelKey = "Table_Name", Required = true },
                    new FormField { Key = "size", LabelKey = "CephTab_Size", Initial = "3" },
                    new FormField { Key = "min_size", LabelKey = "CephTab_MinSize", Initial = "2" },
                    new FormField
                    {
                        Key = "pg_autoscale_mode", LabelKey = "CephTab_Autoscale", Kind = FormFieldKind.Choice,
                        Initial = "on", Choices = [("on", "on"), ("warn", "warn"), ("off", "off")]
                    },
                    new FormField
                    {
                        Key = "add_storages", LabelKey = "NodeDisks_AddStorage", Kind = FormFieldKind.Bool,
                        Initial = "1"
                    }
                ], values => api.Ceph.CreatePoolAsync(node, NonEmpty(values)), "CephTab_PoolCreated")
            },
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
                Run = (row, owner) =>
                {
                    var name = row!["pool_name"];
                    return SubmitTaskAsync(api, owner, UiText.T("CephTab_DeletePoolTitle", name),
                    [
                        new FormField
                        {
                            Key = "remove_storages", LabelKey = "NodeDisks_CleanupConfig", Kind = FormFieldKind.Bool,
                            Initial = "1"
                        },
                        TypeToConfirmField()
                    ], values => api.Ceph.DeletePoolAsync(node, name, values["remove_storages"] == "1"),
                        "CephTab_PoolDeleted", TypedMatches(name));
                }
            }
        ];
    }
}
