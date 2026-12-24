using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>
///     데이터센터(클러스터 전체) 탐색 창을 만든다. 목록형 화면은 <see cref="DatacenterTables" />에 정의한다.
/// </summary>
public static class DatacenterNavigator
{
    /// <summary>창 종류 — 마지막 탭을 기억하고, 바로 찾기가 열린 창을 알아본다.</summary>
    internal const string Kind = "datacenter";

    public static NavWindow Create(ServerSession session)
    {
        return Create(session, null);
    }

    internal static NavWindow Create(ServerSession session, string? initialTabId)
    {
        NavWindow? window = null;
        var title = Loc.T("DcWindow_Title");
        window = new NavWindow(title, Tabs(session, OpenTab), initialTabId, Kind) { Target = title, Session = session };
        return window;

        // 요약에서 작업 기록으로 가는 것은 실패한 작업을 누른 때뿐이다
        void OpenTab(string id)
        {
            if (window?.OpenTab(id) is TaskHistoryTab tasks) tasks.ShowFailed();
        }
    }

    /// <summary>권한에 맞는 탭 목록 — 창과 바로 찾기가 함께 쓴다.</summary>
    internal static NavTabList Tabs(ServerSession session, Action<string> openTab)
    {
        var tabs = new NavTabList();
        // 저장소·풀·작업 목록은 서버가 권한에 맞게 걸러 주므로 늘 보인다
        AddStatus(tabs, session, openTab);
        AddResources(tabs, session);
        AddStorage(tabs, session.Api, session.Permissions);
        AddNetwork(tabs, session.Api, session.Permissions);
        AddAccess(tabs, session.Api, session.Permissions);
        AddSystem(tabs, session.Api, session.Permissions);
        return tabs;
    }

    private static void AddStatus(NavTabList tabs, ServerSession session, Action<string> openTab)
    {
        var api = session.Api;
        var permissions = session.Permissions;
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupStatus";
        tabs.Add("summary", "GuestTab_Summary", "IconDashboard", audit,
            () => new ClusterSummaryView(new ClusterSummaryViewModel(session, openTab)));
        tabs.Add("notes", "NodeTab_Notes", "IconPencil", audit, () => new MemoTab(() => api.Cluster.GetOptionsAsync(),
            changes => api.Cluster.UpdateOptionsAsync(FormHelpers.UpdateForm(changes)), permissions.Missing("Sys.Modify")));
        tabs.Add("search", "DcTab_Search", "IconSearch", true, () => SearchTab.Create(api,
            (row, _) => ResourceOpener.Open(session, row),
            ClusterBulkActions.Create(api, permissions)));
        tabs.Add("tasks", "GuestTab_Tasks", "IconList", true, () => new TaskHistoryTab(session));
        tabs.Add("clusterlog", "ClusterLog_Tab", "IconFile", audit, () => ClusterLogTab.Create(api));
    }

    private static void AddResources(NavTabList tabs, ServerSession session)
    {
        var api = session.Api;
        var permissions = session.Permissions;
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupResources";
        tabs.Add("cluster", "DcTab_Cluster", "IconServer", audit,
            () => ClusterTabs.Cluster(api));
        tabs.Add("ha", "DcTab_Ha", "IconHeartPulse", audit, () => DatacenterTables.Ha(api, permissions));
        tabs.Add("pools", "DcTab_Pools", "IconFolder", true,
            () => DatacenterTables.Pools(api, permissions, (row, _) => ResourceOpener.Open(session, row)));
        tabs.Add("mappings", "DcTab_Mappings", "IconUsb", permissions.CanAuditMappings,
            () => ClusterTabs.Mappings(api, permissions),
            api.Mappings.Feature(nameof(MappingsApi.ListAsync)));
        tabs.Add("cpumodels", "CpuModel_Tab", "IconMonitor", permissions.CanAuditMappings,
            () => CpuModelsTab.Create(api, permissions),
            api.Cluster.Feature(nameof(ClusterApi.CpuModelsAsync)));
    }

    private static void AddStorage(NavTabList tabs, ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupStorage";
        tabs.Add("storage", "DcTab_Storage", "IconDatabase", true,
            () => DatacenterTables.Storage(api, permissions));
        tabs.Add("ceph", "DcTab_Ceph", "IconLifeBuoy", audit, () => ClusterTabs.CephStatus(api, permissions));
        tabs.Add("backup", "GuestTab_Backup", "IconArchive", audit, () => DatacenterTables.BackupJobs(api, permissions));
        tabs.Add("replication", "DcTab_Replication", "IconRefresh", audit, () => DatacenterTables.Replication(api, permissions));
    }

    private static void AddNetwork(NavTabList tabs, ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupNetwork";
        tabs.Add("sdn", "DcTab_Sdn", "IconNetwork", audit, () => ClusterTabs.Sdn(api, permissions));
        tabs.Add("firewall", "GuestTab_Firewall", "IconShield", audit,
            () => FirewallTabs.Create(api, permissions.Missing("Sys.Modify")));
    }

    private static void AddAccess(NavTabList tabs, ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var access = permissions.CanAuditPermissions;
        tabs.GroupKey = "Tables_GroupAccess";
        tabs.Add("users", "DcTab_Users", "IconUser", true, () => DatacenterTables.Users(api, permissions));
        tabs.Add("tokens", "DcTokens_Button", "IconTicket", true, () => TokenActions.All(api, permissions.Has("User.Modify")));
        tabs.Add("groups", "DcTab_Groups", "IconUsers", access, () => DatacenterTables.Groups(api, permissions));
        tabs.Add("roles", "DcTab_Roles", "IconClipboard", access, () => DatacenterTables.Roles(api, permissions));
        tabs.Add("acl", "DcTab_Permissions", "IconLockOpen", access, () => DatacenterTables.Acl(api, permissions));
        tabs.Add("realms", "DcTab_Realms", "IconLink", access, () => RealmSyncJobs.View(api, permissions));
        tabs.Add("tfa", "DcTab_Tfa", "IconKey", true, () => DatacenterTables.Tfa(api, permissions), api.Tfa.Feature(nameof(TfaApi.ListAsync)));
    }

    private static void AddSystem(NavTabList tabs, ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var audit = permissions.CanSysAudit;
        tabs.GroupKey = "Tables_GroupSystem";
        tabs.Add("options", "GuestTab_Options", "IconSettings", audit, () => DatacenterOptions.Create(api, permissions.Missing("Sys.Modify")));
        tabs.Add("notifications", "DcTab_Notifications", "IconBell", permissions.CanAuditMappings,
            () => MonitoringTabs.Notifications(api, permissions),
            api.Notifications.Feature(nameof(NotificationsApi.ListTargetsAsync)));
        tabs.Add("metrics", "DcTab_Metrics", "IconChart", audit, () => MonitoringTabs.Metrics(api, permissions));
        tabs.Add("acme", "DcTab_Acme", "IconIdCard", audit, () => AcmeTabs.Create(api, permissions));
    }
}
