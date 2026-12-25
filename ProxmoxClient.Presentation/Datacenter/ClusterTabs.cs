using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Node;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>데이터센터의 클러스터 구성·SDN·리소스 매핑·Ceph 상태 화면.</summary>
internal static class ClusterTabs
{
    private static readonly IReadOnlyList<TableColumn> ZoneColumns =
    [
        new() { Key = "zone", HeaderKey = "Table_Name", Width = 140 },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 90, Format = SdnTypes.Name },
        new() { Key = "bridge", HeaderKey = "DcSdn_Bridge", Width = 110 },
        new() { Key = "nodes", HeaderKey = "Table_Nodes", Width = 0 },
        new() { Key = "mtu", HeaderKey = "NodeNetwork_Mtu", Width = 70 },
        ..SdnPending.StateColumns
    ];

    private static readonly IReadOnlyList<TableColumn> VnetColumns =
    [
        new() { Key = "vnet", HeaderKey = "Table_Name", Width = 140 },
        new() { Key = "zone", HeaderKey = "DcSdn_Zone", Width = 120, MobileText = CardText.Named("zone", "DcSdn_Zone") },
        new() { Key = "tag", HeaderKey = "DcSdn_Tag", Width = 80, MobileText = CardText.Named("tag", "DcSdn_Tag") },
        new() { Key = "alias", HeaderKey = "DcSdn_Alias", Width = 0 },
        new() { Key = "vlanaware", HeaderKey = "NodeNetwork_VlanAware", Width = 80, Format = TableFormats.Flag },
        ..SdnPending.StateColumns
    ];

    private static readonly IReadOnlyList<TableColumn> SdnStatusColumns =
    [
        new() { Key = "sdn", HeaderKey = "Table_Name", Width = 140 },
        new() { Key = "node", HeaderKey = "Table_Node", Width = 140 },
        new() { Key = "_kind", HeaderKey = "Table_Type", Width = 160 },
        new() { Key = "status", HeaderKey = "Table_State", Width = 0 }
    ];

    // ------------------------------------------------------------ 클러스터

    /// <summary>노드와 corosync 링크(최대 8개 — 쓰는 것만).</summary>
    private static IReadOnlyList<TableColumn> ClusterNodeColumns() =>
    [
        new() { Key = "name", HeaderKey = "Table_Name", Width = 160 },
        new() { Key = "nodeid", HeaderKey = "Table_NodeId", Width = 80, Mobile = MobileColumn.Summary, MobileText = CardText.Named("nodeid", "Table_NodeId") },
        new() { Key = "quorum_votes", HeaderKey = "DcCluster_Votes", Width = 80, Mobile = MobileColumn.Detail },
        ..Enumerable.Range(0, 8).Select(link => new TableColumn
        {
            Key = $"ring{link}_addr", HeaderKey = UiText.T("DcCluster_LinkN", link), Width = 160, HideWhenEmpty = true,
            Mobile = link == 0 ? MobileColumn.Summary : MobileColumn.Detail
        })
    ];

    /// <summary>클러스터의 노드 — 위에는 이름·설정 버전과 지금 할 수 있는 일(단독 노드면 만들기·가입)만 둔다.</summary>
    public static TableSpec Cluster(ProxmoxApiClient api)
    {
        var setup = ClusterSetup(api).Needing(api.MissingRoot);
        return new TableSpec(() => api.Cluster.ConfigNodesAsync(), ClusterNodeColumns(), "DcCluster_Hint")
        {
            Banner = async () =>
            {
                try
                {
                    return await api.GetClusterJoinInfoAsync() is { } info
                        ? new TableBanner(UiText.T("Cm_ClusterInfo", info.ClusterName, info.ConfigVersion, info.NodeCount), false, ClusterViews(api, info)) { IsInfo = true }
                        : new TableBanner(UiText.T("DcCluster_NotCluster"), false, setup) { IsInfo = true };
                }
                catch (ProxmoxApiException ex) // 클러스터인지 모르니 만들기·가입도 막지 않는다
                {
                    return new TableBanner(ex.Message, true, setup);
                }
            }
        };
    }

    private static IReadOnlyList<TableAction> ClusterViews(ProxmoxApiClient api, ClusterJoinInfo info)
    {
        return
        [
            new TableAction
            {
                LabelKey = "DcCluster_JoinInfo", IconKey = "IconCopy",
                Run = (_, owner) => Task.FromResult(AppUi.ShowText(owner, UiText.T("DcCluster_JoinInfo"),
                    UiText.T("DcCluster_JoinInfoText", info.IpAddress, info.Fingerprint, info.Encoded)))
            },
            new TableAction
            {
                LabelKey = "DcCluster_Totem", IconKey = "IconSettings",
                Run = async (_, owner) => AppUi.ShowText(owner, UiText.T("DcCluster_Totem"), await api.Cluster.TotemJsonAsync())
            },
            new TableAction
            {
                LabelKey = "DcCluster_QDevice", IconKey = "IconServer",
                Run = async (_, owner) => AppUi.ShowText(owner, UiText.T("DcCluster_QDevice"), await api.Cluster.QDeviceJsonAsync())
            }
        ];
    }

    private static IReadOnlyList<TableAction> ClusterSetup(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "DcCluster_Create", IconKey = "IconPlus",
                Run = (_, owner) => SubmitTaskAsync(api, owner, UiText.T("DcCluster_Create"),
                [
                    new FormField { Key = "clustername", LabelKey = "DcCluster_Name", Required = true, Trim = true },
                    new FormField { Key = "link0", LabelKey = "DcCluster_Link0", Trim = true,
                        Hint = UiText.T("DcCluster_LinkHint") },
                    // 여분 링크(웹 UI 의 '링크 추가') — corosync 는 링크를 최대 8개까지 쓴다
                    new FormField { Key = "link1", LabelKey = "DcCluster_Link1", Trim = true, Advanced = true },
                    new FormField { Key = "link2", LabelKey = "DcCluster_Link2", Trim = true, Advanced = true },
                    new FormField { Key = "link3", LabelKey = "DcCluster_Link3", Trim = true, Advanced = true }
                ], values => api.Cluster.CreateAsync(NonEmpty(values)), "DcCluster_Created")
            },
            new TableAction
            {
                LabelKey = "DcCluster_Join", IconKey = "IconLogIn",
                Run = (_, owner) => JoinAsync(api, owner)
            }
        ];
    }

    /// <summary>
    ///     이 노드를 다른 클러스터에 가입시킨다 — 그 클러스터의 가입 정보와 root 암호가 필요하다.
    ///     가입 정보에 든 링크(peerLinks)마다 이 노드의 주소를 받는다(웹 UI 와 같다 — link0 만 보내면
    ///     링크가 여러 개인 클러스터에는 가입할 수 없다). 게스트가 없는 새 노드에서만 한다(서버도 확인한다).
    /// </summary>
    private static async Task<string?> JoinAsync(ProxmoxApiClient api, object? owner)
    {
        var entered = await AppUi.FormAsync(owner, UiText.T("DcCluster_Join"),
        [
            new FormField { Key = "info", LabelKey = "DcCluster_JoinInfo", Kind = FormFieldKind.Multiline,
                Required = true },
            new FormField { Key = "password", LabelKey = "DcCluster_PeerPassword", Kind = FormFieldKind.Password,
                Required = true }
        ], values => ProxmoxApiClient.ParseClusterJoinInfo(values["info"]) is null
            ? UiText.T("DcCluster_BadJoinInfo")
            : null);
        if (entered is null) return null;

        var info = ProxmoxApiClient.ParseClusterJoinInfo(entered["info"])!;
        var links = info.PeerLinks.Count > 0 ? info.PeerLinks : new Dictionary<int, string> { [0] = info.IpAddress };
        var multi = links.Count > 1;
        return await SubmitTaskAsync(api, owner, UiText.T("DcCluster_JoinLinks", info.IpAddress),
            links.Select(link => new FormField
            {
                Key = $"link{link.Key}", LabelKey = UiText.T("DcCluster_LinkN", link.Key), Trim = true,
                Required = multi, Hint = UiText.T("DcCluster_PeerLinkHint", link.Value)
            }).ToList(), values =>
            {
                var form = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["hostname"] = info.IpAddress, ["fingerprint"] = info.Fingerprint,
                    ["password"] = entered["password"]
                };
                foreach (var (key, value) in values.Where(kv => kv.Value.Length > 0)) form[key] = value;
                return api.Cluster.JoinAsync(form);
            }, "DcCluster_Joined");
    }

    // ------------------------------------------------------------ SDN

    /// <summary>
    ///     노드별 SDN 영역·패브릭 상태. PVE 8 까지는 자원 type=sdn(영역만, 이름은 sdn), PVE 9 부터는 type=network ·
    ///     network-type=zone·fabric(이름은 network)으로 온다 — 실제 PVE 9.2 는 ?type=sdn 에 빈 목록을 준다.
    ///     그래서 전체 자원을 읽어 두 모양을 모두 골라 이름을 sdn 칸으로 맞춘다.
    /// </summary>
    internal static async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> SdnStatusAsync(ProxmoxApiClient api)
    {
        var rows = await api.Cluster.ResourcesAsync();
        return rows.Where(row => Value(row, "type") is "sdn" or "network")
            .Select(row => new Dictionary<string, string>(row) { ["sdn"] = SdnName(row), ["_kind"] = SdnKind(row) }).ToList();
    }

    /// <summary>영역인지 패브릭인지와 그 유형(예: 영역 · VLAN) — 옛 서버는 유형을 주지 않는다.</summary>
    private static string SdnKind(IReadOnlyDictionary<string, string> row)
    {
        var (kindKey, type) = IsSdnZone(row) ? ("DcSdn_Zone", Value(row, "zone-type")) : ("Sec_SdnFabric", Value(row, "protocol"));
        return type.Length == 0 ? UiText.T(kindKey) : $"{UiText.T(kindKey)} · {SdnTypes.Name(type)}";
    }

    internal static bool IsSdnZone(IReadOnlyDictionary<string, string> row)
    {
        return Value(row, "type") switch
        {
            "sdn" => true,
            "network" => Value(row, "network-type") is "" or "zone",
            _ => false
        };
    }

    /// <summary>영역 이름 — sdn(PVE 8)·network(PVE 9), 없으면 id 의 마지막 조각(network/노드/zone/이름).</summary>
    internal static string SdnName(IReadOnlyDictionary<string, string> row)
    {
        if (Value(row, "sdn") is { Length: > 0 } sdn) return sdn;
        if (Value(row, "network") is { Length: > 0 } network) return network;
        var id = Value(row, "id");
        return id[(id.LastIndexOf('/') + 1)..];
    }

    public static SubTabsSpec Sdn(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var lacking = permissions.Missing("SDN.Allocate");
        // 새 노드를 더한 뒤처럼 바꾼 것이 없어도 적용할 때가 있어, 변경이 없을 때도 [더 보기]에 둔다
        var apply = SdnPending.Actions(api, lacking).Select(a => a with { MenuKey = "GuestLife_MoreMenu" });
        TableSpec Table(Func<Task<IReadOnlyList<IReadOnlyDictionary<string, string>>>> load, IReadOnlyList<TableColumn> columns,
            string hintKey, IReadOnlyList<TableAction> actions, params IReadOnlyList<TableAction> acl) =>
            new(() => SdnPending.RowsAsync(load()), columns, hintKey, [..SdnPending.Editable(actions), ..acl, ..apply])
            {
                Banner = SdnPending.Banner(api, lacking)
            };

        return new SubTabsSpec(new List<SubTabSpec>
        {
            // 노드마다 영역이 제대로 적용됐는지(웹 UI 의 SDN 상태) — 적용 뒤 확인용
            new("DcSdn_Status", () => new TableSpec(() => SdnStatusAsync(api), SdnStatusColumns, "DcSdn_StatusHint")
                { IsLive = true, Banner = SdnPending.Banner(api, lacking) }),
            new("DcSdn_Zones", () => Table(() => api.Sdn.ListAsync("zones", pending: true), ZoneColumns, "DcSdn_ZonesHint",
                SdnActions.Zones(api).Needing(lacking),
                AccessActions.AclOf(api, permissions, "Cm_AclZoneTitle", "Cm_AclZoneHint", "zone", row => $"/sdn/zones/{row["zone"]}"))),
            new("DcSdn_Vnets", () => Table(() => api.Sdn.ListAsync("vnets", pending: true), VnetColumns, "DcSdn_VnetsHint",
                [..SdnActions.Vnets(api, lacking), SdnPending.VnetFirewall(api, lacking)],
                [..AccessActions.AclOf(api, permissions, "Cm_AclVnetTitle", "Cm_AclVnetHint", "vnet",
                    row => $"/sdn/zones/{row["zone"]}/{row["vnet"]}", row => Value(row, "vlanaware") == "1").Select(a => a with { MenuKey = "GuestLife_MoreMenu" })])),
            new("DcSdn_Controllers", () => SdnExtras.Controllers(api, lacking)),
            new("DcSdn_Ipam", () => SdnExtras.Ipams(api, lacking)),
            new("DcSdn_Dns", () => SdnExtras.Dns(api, lacking)),
            new("DcSdn_Fabrics", () => Table(() => api.Sdn.ListFabricsAsync(pending: true), SdnFabrics.FabricColumns,
                "DcSdn_FabricsHint", SdnFabrics.Fabrics(api, permissions)), api.Sdn.Feature(nameof(SdnApi.ListFabricsAsync))),
            SdnRouting.Tab(api, lacking)
        });
    }

    // ------------------------------------------------------------ 리소스 매핑

    /// <summary>디렉터리 매핑(8.3+)은 서버가 알 때만 탭을 둔다.</summary>
    public static SubTabsSpec Mappings(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var lacking = permissions.Missing("Mapping.Modify");
        SubTabSpec Tab(string kind, string labelKey, string hintKey) =>
            new(labelKey, () => MappingActions.Table(api, kind, hintKey, lacking), api.Mappings.KindFeature(kind));

        return new SubTabsSpec(new List<SubTabSpec>
        {
            Tab("pci", "DcMapping_Pci", "DcMapping_PciHint"),
            Tab("usb", "DcMapping_Usb", "DcMapping_UsbHint"),
            Tab("dir", "DcMapping_Dir", "DcMapping_DirHint")
        });
    }

    // ------------------------------------------------------------ Ceph

    /// <summary>Ceph 상태 — 설치·OSD·풀 관리는 노드의 Ceph 화면에서 한다.</summary>
    public static CephStatusSpec CephStatus(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        // Ceph 가 없는 클러스터(대부분)는 서버가 HTTP 500 "binary not installed: /usr/bin/ceph-mon" 을 준다(실제 PVE 9 로 확인) —
        // 오류 대신 설치 안내를 본문으로
        return new CephStatusSpec(async () =>
        {
            try
            {
                return await api.Cluster.CephStatusJsonAsync();
            }
            catch (ProxmoxApiException ex) when (Node.CephTabs.IsNotInstalled(ex))
            {
                return UiText.T("DcCeph_NotInstalled");
            }
            catch (ProxmoxApiException ex) when (Node.CephTabs.IsNotSetUp(ex))
            {
                return UiText.T("St_CephNotSetUp");
            }
        }, "DcCeph_Hint")
        {
            LoadVersions = () => api.Ceph.ClusterMetadataJsonAsync(),
            CheckActions = Node.CephMaintenance.CheckActions(api).Needing(permissions.Missing("Sys.Modify"))
        };
    }
}
