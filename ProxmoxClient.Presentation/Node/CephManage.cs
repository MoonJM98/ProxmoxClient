using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     Ceph 구성 요소 만들기·없애기 — OSD, 모니터, 매니저, CephFS·MDS. 설치는 앱의 안내 화면(CephGate)이 맡는다.
///     없애는 작업은 이름을 직접 입력해야 한다.
/// </summary>
internal static class CephManage
{
    private static readonly IReadOnlyList<TableColumn> ServiceColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 120 },
        new() { Key = "host", HeaderKey = "Table_Node", Width = 120 },
        new() { Key = "addr", HeaderKey = "Table_Address", Width = 0 },
        new() { Key = "state", HeaderKey = "Table_State", Width = 100 },
        new() { Key = "ceph_version_short", HeaderKey = "CephTab_Version", Width = 100 }
    ];

    private static readonly IReadOnlyList<TableColumn> FsColumns =
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "metadata_pool", HeaderKey = "CephTab_MetadataPool", Width = 160,
            MobileText = CardText.Named("metadata_pool", "CephTab_MetadataPool") },
        new() { Key = "data_pool", HeaderKey = "CephTab_DataPool", Width = 0, MobileText = CardText.Named("data_pool", "CephTab_DataPool") }
    ];

    /// <summary>OSD 만들기·없애기 — 서버는 root@pam 만 받는다.</summary>
    public static IReadOnlyList<TableAction> OsdLifecycle(ProxmoxApiClient api, string node)
    {
        return
        [
            new TableAction
            {
                LabelKey = "CephTab_CreateOsd", IconKey = "IconPlus", Lacks = _ => api.IsRoot ? null : "root@pam",
                Run = (_, owner) => CreateOsdAsync(api, node, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true, Lacks = _ => api.IsRoot ? null : "root@pam",
                AppliesTo = row => !CephOsds.IsUp(row) && !CephOsds.IsIn(row), BlockedKey = "St_OsdDeleteBlocked", // 서버도 거절한다
                Run = async (row, owner) =>
                {
                    var osd = row!;
                    var name = Value(osd, "name");
                    var host = HostOf(osd, node);
                    if (!await CephExtras.ConfirmSafeAsync(api, host, $"osd.{Value(osd, "id")}", "destroy", owner))
                        return null;
                    return await SubmitTaskAsync(api, owner, UiText.T("CephTab_DeleteOsdTitle", name),
                    [
                        new FormField
                        {
                            Key = "cleanup", LabelKey = "NodeDisks_CleanupDisks", Kind = FormFieldKind.Bool,
                            Initial = "1"
                        },
                        TypeToConfirmField(expected: name)
                    ], values => api.Ceph.DeleteOsdAsync(host, Value(osd, "id"), values["cleanup"] == "1"),
                        "CephTab_OsdDeleted", TypedMatches(name));
                }
            }
        ];
    }

    private static async Task<string?> CreateOsdAsync(ProxmoxApiClient api, string node, object? owner)
    {
        var disks = DiskChoices.From(await api.Disks.ListAsync(node, unusedOnly: true));

        return await SubmitTaskAsync(api, owner, UiText.T("CephTab_CreateOsd"),
        [
            new FormField
            {
                Key = "dev", LabelKey = "Table_Device", Kind = FormFieldKind.Choice, Choices = disks, Required = true
            },
            new FormField
            {
                Key = "crush-device-class", LabelKey = "CephTab_Class", Kind = FormFieldKind.Choice, Initial = "",
                Choices = [("", "CephTab_ClassAuto"), ("hdd", "HDD"), ("ssd", "SSD"), ("nvme", "NVMe")]
            },
            new FormField { Key = "encrypted", LabelKey = "CephTab_Encrypted", Kind = FormFieldKind.Bool }
        ], values => api.Ceph.CreateOsdAsync(node, NonEmpty(values)), "CephTab_OsdCreated");
    }

    /// <summary>모니터·매니저 — 이 노드 이름으로 하나씩 만든다(웹 UI 기본값과 같다).</summary>
    public static TableSpec Service(ProxmoxApiClient api, string node, string kind, string hintKey, bool canEdit)
    {
        var isEmpty = false;
        return new TableSpec(async () =>
            {
                var services = await CephTabs.Guard(() => api.Ceph.ListServicesAsync(node, kind));
                isEmpty = services.Count == 0;
                return services;
            },
            ServiceColumns, hintKey,
            [
                new TableAction
                {
                    LabelKey = kind == "mon" ? "CephTab_CreateMon" : "CephTab_CreateMgr", IconKey = "IconPlus",
                    Confirm = _ => UiText.T("CephTab_CreateServiceConfirm", node),
                    Run = async (_, _) => await RunTaskAsync(api,
                        api.Ceph.CreateServiceAsync(node, kind), "CephTab_ServiceCreated")
                }.NeedingModify(canEdit),
                ..ServiceControls(api, node, kind).NeedingModify(canEdit)
            ])
        {
            // 모니터가 하나도 없으면 첫 설정을 마치지 못한 것이다 — 네트워크부터 다시 고를 수 있게 한다
            IsLive = true, Banner = () => Task.FromResult(isEmpty && kind == "mon" && canEdit
                ? new TableBanner(UiText.T("Cm_CephNoMonitor"), false, CephSetup.Action(api, node))
                : null)
        };
    }

    /// <summary>고른 서비스(mon·mgr·mds)의 시작·중지·재시작·삭제.</summary>
    internal static IReadOnlyList<TableAction> ServiceControls(ProxmoxApiClient api, string node, string kind)
    {
        return
        [
            ..CephExtras.DaemonControls(api, node, row => $"{kind}.{Value(row, "name")}",
                row => Value(row, "state") switch { "stopped" => false, "unknown" or "" => null, _ => true }),
            new TableAction
            {
                LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
                Run = async (row, owner) =>
                {
                    var name = Value(row!, "name");
                    var host = HostOf(row!, node);
                    if (!await CephExtras.ConfirmSafeAsync(api, host, $"{kind}.{name}", "destroy", owner)) return null;
                    return await SubmitTaskAsync(api, owner, UiText.T("CephTab_DeleteServiceTitle", $"{kind}.{name}"),
                        [TypeToConfirmField(expected: name)],
                        _ => api.Ceph.DeleteServiceAsync(host, kind, name),
                        "CephTab_ServiceDeleted", TypedMatches(name));
                }
            }
        ];
    }

    /// <summary>
    ///     서비스·OSD 가 도는 호스트 — 목록은 클러스터 전체를 보여 주지만, 없애기는 그 호스트에 요청해야
    ///     서비스와 디스크까지 정리된다. 행에 호스트가 없으면 지금 노드를 쓴다.
    /// </summary>
    internal static string HostOf(IReadOnlyDictionary<string, string> row, string node)
    {
        var host = Value(row, "host");
        return host.Length > 0 ? host : node;
    }

    /// <summary>CephFS — 파일 시스템과, 그것을 돌리는 MDS(메타데이터 서버).</summary>
    public static StackedSpec CephFs(ProxmoxApiClient api, string node, bool canEdit)
    {
        return new StackedSpec(
        [
            ("NodeDisks_FileSystem", () => FileSystems(api, node, canEdit)),
            ("Nd_Mds", () => CephMds.Table(api, node, canEdit))
        ]);
    }

    private static TableSpec FileSystems(ProxmoxApiClient api, string node, bool canEdit)
    {
        var lacksMds = false;
        return new TableSpec(async () =>
            {
                var systems = await CephTabs.Guard(() => api.Ceph.ListFileSystemsAsync(node));
                lacksMds = canEdit && await CephMds.HasNoStandbyAsync(api, node);
                return systems;
            },
            FsColumns, "CephTab_FsHint",
            [
                new TableAction
                {
                    LabelKey = "CephTab_CreateFs", IconKey = "IconPlus", Enabled = () => !lacksMds, BlockedKey = "Nd_MdsNeeded",
                    Run = (_, owner) => SubmitTaskAsync(api, owner, UiText.T("CephTab_CreateFs"),
                    [
                        new FormField { Key = "name", LabelKey = "Table_Name", Required = true, Initial = "cephfs" },
                        new FormField { Key = "pg_num", LabelKey = "CephTab_PgNum", Initial = "128",
                            Number = new NumberRange(8, 32768) },
                        new FormField
                        {
                            Key = "add-storage", LabelKey = "NodeDisks_AddStorage", Kind = FormFieldKind.Bool,
                            Initial = "1"
                        }
                    ], values =>
                    {
                        var form = NonEmpty(values);
                        form.Remove("name");
                        return api.Ceph.CreateFileSystemAsync(node, values["name"], form);
                    }, "CephTab_FsCreated")
                }.NeedingModify(canEdit),
                CephMaintenance.DeleteFileSystem(api, node).NeedingModify(canEdit)
            ])
        {
            IsLive = true,
            Banner = () => Task.FromResult(lacksMds ? new TableBanner(UiText.T("Nd_MdsNeeded"), false, CephMds.Create(api, node)) : null)
        };
    }
}
