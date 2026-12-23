using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Node.Tabs;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>
///     노드 탐색 화면을 만든다. 설정 탭(노트·시간)은 게스트 옵션과 같은 '한 줄씩 보고 고치기' 화면을 쓴다.
/// </summary>
public static class NodeNavigator
{
    /// <summary>노드 설정 묶음 — 서버 경로(nodes/{node}/{Section})와 그 안의 항목.</summary>
    private sealed record Section(string Path, IReadOnlyList<GuestOption> Options);

    private static readonly Section Notes = new("config",
    [
        new GuestOption
        {
            Key = "description", LabelKey = "NodeTab_Notes", Kind = OptionKind.Text,
            EmptyLabelKey = "GuestOptions_NotSet"
        }
    ]);

    private static readonly Section Time = new("time",
    [
        new GuestOption { Key = "timezone", LabelKey = "NodeTime_Timezone", Kind = OptionKind.Text }
    ]);

    public static NavWindow Create(ServerSession session, string node, string? initialTabId = null)
    {
        NavWindow? window = null;
        return window = new NavWindow(
            Loc.T("NodeWindow_Title", node),
            Loc.T("NodeWindow_Title", node),
            "IconServer",
            Tabs(session, node, session.Permissions, id => window?.OpenTab(id)),
            initialTabId, "node")
        {
            Target = node, Session = session,
            HeaderContent = PlatformInfo.IsDesktop ? new NodeHeader(session, node) : null, // 휴대폰은 앞의 노드 화면에 있다
            Targets = new NavTargets(FindItems.NodeKey(node),
                overview => FindItems.Nodes(overview).Where(item => item.Target is PveNode n && (n.IsOnline || n.Node == node)),
                (target, tab) => Create(session, ((PveNode)target).Node, tab))
        };
    }

    /// <summary>
    ///     노드 탭 목록(권한에 맞는 것만). 탐색 창과 검증 등록(<see cref="NodeModule" />)이 같이 쓴다.
    /// </summary>
    /// <param name="open">다른 탭을 열고 그 내용을 돌려준다. 탐색 창 없이 탭만 쓰면 null.</param>
    public static NavTabList Tabs(ServerSession session, string node, PermissionsInfo permissions, Func<string, Control?>? open = null)
    {
        // 조회는 Sys.Audit, 바꾸기는 서버가 Sys.Modify 로 다시 확인한다
        var tabs = new NavTabList();
        AddStatus(tabs, session, node, permissions, open);
        AddSystem(tabs, session.Api, node, permissions);
        AddNetwork(tabs, session.Api, node, permissions);
        AddStorage(tabs, session.Api, node, permissions);
        return tabs;
    }

    private static void AddStatus(NavTabList tabs, ServerSession session, string node, PermissionsInfo permissions,
        Func<string, Control?>? open)
    {
        var api = session.Api;
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupStatus";
        tabs.Add("summary", "GuestTab_Summary", "IconList", audit,
            () => new NodeSummaryTab(api, node,
                [..ReportAction(api, node, audit)],
                () => (open?.Invoke("updates") as SubTabsView)?.Open(UpdateTabs.RepositoriesKey)));
        tabs.Add("guests", "Node_Guests", "IconMonitor", PlatformInfo.IsDesktop, // 휴대폰은 앞의 노드 화면에 있다
            () => SearchTab.GuestsOf(api, node, (row, _) => ResourceOpener.Open(session, row)));
        tabs.Add("notes", "NodeTab_Notes", "IconPencil", audit, () => CreateSectionTab(api, node, Notes));
        tabs.Add("tasks", "GuestTab_Tasks", "IconArchive", true, () => new TaskHistoryTab(session, node));
        tabs.Add("syslog", "NodeTab_Syslog", "IconFile", permissions.CanSyslog, () => NodeLogs.Syslog(api, node));
    }

    private static void AddSystem(NavTabList tabs, ProxmoxApiClient api, string node, PermissionsInfo permissions)
    {
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupSystem";
        tabs.AddRun("shell", "NodeTab_Shell", "IconTerminal", permissions.CanSysConsole,
            () => ConsoleLauncher.OpenNodeShellAsync(api, node));
        tabs.Add("services", "NodeTab_Services", "IconPlay", audit,
            () => NodeServices.Create(api, node, permissions.CanSysModify,
                permissions.CanSyslog ? service => NodeLogs.ShowService(api, node, service) : null));
        tabs.Add("updates", "NodeTab_Updates", "IconDownload", audit || permissions.CanSysModify,
            () => Updates(api, node, permissions));
        tabs.Add("time", "NodeTab_Time", "IconRotate", audit, () => CreateSectionTab(api, node, Time));
        tabs.Add("certificates", "NodeTab_Certificates", "IconIdCard", audit,
            () => Certificates(api, node, permissions.CanSysModify));
        tabs.Add("options", "GuestTab_Options", "IconSettings", audit, () => NodeSystemTabs.NodeOptions(api, node));
        tabs.Add("subscription", "NodeTab_Subscription", "IconCheck", audit,
            () => NodeSystemTabs.Subscription(api, node, permissions.CanSysModify));
    }

    private static void AddNetwork(NavTabList tabs, ProxmoxApiClient api, string node, PermissionsInfo permissions)
    {
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupNetwork";
        tabs.Add("network", "NodeTab_Network", "IconSwitch", audit,
            () => NodeTables.Network(api, node, permissions.CanSysModify));
        tabs.Add("dns", "NodeTab_Dns", "IconServer", audit, () => NodeSystemTabs.Dns(api, node, permissions.CanSysModify));
        tabs.Add("hosts", "NodeTab_Hosts", "IconLink", audit,
            () => NodeSystemTabs.Hosts(api, node, permissions.CanSysModify));
        tabs.Add("firewall", "GuestTab_Firewall", "IconShield", audit,
            () => FirewallTabs.ForNode(api, node, permissions.CanSysModify, permissions.CanSyslog));
        tabs.Add("sdn", "DcTab_Sdn", "IconSwitch", audit, () => NodeSdnTab.Create(api, node),
            api.Sdn.Feature(nameof(SdnApi.ZoneBridgesAsync)));
    }

    private static void AddStorage(NavTabList tabs, ProxmoxApiClient api, string node, PermissionsInfo permissions)
    {
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupNodeStorage";
        tabs.Add("disks", "NodeTab_Disks", "IconDatabase", audit,
            () => DiskTabs.Create(api, node, permissions.CanSysModify));
        tabs.Add("ceph", "DcTab_Ceph", "IconLifeBuoy", audit,
            () => CephGate.Wrap(api, node, permissions.CanSysModify, () => api.Ceph.StatusJsonAsync(node),
                () => ViewSpecs.Build(CephTabs.Create(api, node, permissions.CanSysModify, permissions.CanSysConsole,
                    permissions.CanSyslog))));
        tabs.Add("replication", "DcTab_Replication", "IconRefresh", audit, () => NodeSystemTabs.Replication(api, node));
    }

    private static TableTab Certificates(ProxmoxApiClient api, string node, bool canEdit)
    {
        var tab = ViewSpecs.Build(NodeTables.Certificates(api, node, canEdit, CertificateView.Show));
        tab.TapOpens = true; // 휴대폰도 카드를 누르면 바로 자세한 내용
        return tab;
    }

    private static SubTabsView Updates(ProxmoxApiClient api, string node, PermissionsInfo permissions)
    {
        SubTabsView? view = null;
        return view = (SubTabsView)ViewSpecs.Build(UpdateTabs.Create(api, node, permissions,
            () => view?.Open(UpdateTabs.RepositoriesKey)));
    }

    /// <summary>시스템 보고서(pvereport) — 지원 문의용 긴 글. 모으는 데 수십 초 걸릴 수 있다.</summary>
    private static IEnumerable<TableAction> ReportAction(ProxmoxApiClient api, string node, bool audit)
    {
        if (!audit) yield break;

        yield return new TableAction
        {
            LabelKey = "NodeReport_Action", IconKey = "IconList",
            Run = async (_, owner) => TextViewWindow.ShowModal(owner, Loc.T("NodeReport_Title", node),
                await api.Nodes.ReportAsync(node))
        };
    }

    private static OptionsTab CreateSectionTab(ProxmoxApiClient api, string node, Section section)
    {
        return new OptionsTab(
            section.Options,
            () => api.GetNodeSectionAsync(node, section.Path),
            async changes => await api.UpdateNodeSectionAsync(node, section.Path, FormHelpers.UpdateForm(changes)));
    }
}
