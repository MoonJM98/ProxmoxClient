using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     노드 Ceph 화면 — 상태·설정·모니터·매니저·OSD·CephFS·풀·로그. Ceph 가 설치되지 않은 노드는 각 탭에 '설치되지
///     않음' 안내가 보이며, 모니터 탭의 'Ceph 설치'로 설치 마법사를 연다.
/// </summary>
internal static class CephTabs
{
    public static SubTabsSpec Create(ProxmoxApiClient api, string node, bool canEdit, bool canConsole, bool canReadLog = true)
    {
        var install = new List<TableAction>();
        if (canConsole) install.Add(AppParts.Current.CephInstall(api, node));
        if (canEdit) install.Add(CephSetup.Action(api, node));
        return new SubTabsSpec(new List<SubTabSpec>
        {
            new("DcHa_Status", () => new CephStatusSpec(() => Guard(() => api.Ceph.StatusJsonAsync(node)), "CephTab_StatusHint")
                { LoadVersions = () => api.Ceph.ClusterMetadataJsonAsync(), CheckActions = canEdit ? CephMaintenance.CheckActions(api) : [] }),
            new("CephTab_Config", () => new TextSpec(async () => (await Guard(() => api.Ceph.ConfigTextAsync(node)),
                string.Empty), null, "CephTab_ConfigHint") { TopAligned = true }),
            new("CephTab_Monitors", () => CephManage.Service(api, node, "mon", "CephTab_MonitorsHint",
                canEdit, install)),
            new("CephTab_Managers", () => CephManage.Service(api, node, "mgr", "CephTab_ManagersHint",
                canEdit)),
            new("CephTab_Osd", () => CephOsds.Create(api, node, canEdit)),
            new("CephTab_CephFs", () => CephManage.FileSystems(api, node, canEdit)),
            new("CephFlags_Tab", () => CephExtras.Flags(api, node, canEdit)),
            CephMaintenance.MutesTab(api, canEdit),
            new("CephTab_Pools", () => CephPools.Create(api, node, canEdit)),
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
        }.Where(tab => canReadLog || tab.LabelKey != "DcFirewall_Log").ToList());
    }

    /// <summary>
    ///     Ceph 가 설치되지 않은 노드는 서버가 "binary not installed: /usr/bin/ceph-mon" 같은 HTTP 500 을 준다 —
    ///     원문 대신 설치 안내로 바꾼다(웹 UI 의 "Ceph not installed" 와 같은 뜻). 설치만 하고 설정하지 않았을 때도 할 일을 알린다.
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
        catch (ProxmoxApiException ex) when (IsNotSetUp(ex))
        {
            throw new ProxmoxApiException(UiText.T("St_CephNotSetUp"));
        }
    }

    /// <summary>설치는 했지만 설정 파일이 아직 없다("pveceph configuration not initialized - missing '/etc/pve/ceph.conf'").</summary>
    internal static bool IsNotSetUp(ProxmoxApiException ex)
    {
        return ex.StatusCode == 500 && ex.Message.Contains("not initialized", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsNotInstalled(ProxmoxApiException ex)
    {
        return ex.StatusCode == 500 && ex.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase);
    }
}
