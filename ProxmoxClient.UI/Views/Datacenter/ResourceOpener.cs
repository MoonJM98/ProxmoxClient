using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Storage;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>데이터센터 화면에서 고른 게스트·노드·스토리지를 연다 — 휴대폰은 상세 화면, PC·태블릿은 관리 창.</summary>
internal static class ResourceOpener
{
    /// <summary>검색 결과 한 줄(cluster/resources)을 연다. SDN 은 따로 볼 화면이 없다.</summary>
    public static async void Open(ServerSession session, IReadOnlyDictionary<string, string> row)
    {
        try
        {
            if (row["type"] == "pool")
            {
                OpenPool(session, row["pool"]);
                return;
            }

            var overview = await session.ReadOverviewAsync();
            Open(session, overview, row["type"] switch
            {
                "node" => overview.Nodes.FirstOrDefault(n => n.Node == row["node"]),
                "storage" => overview.Storages.FirstOrDefault(s => s.Id == row["id"]),
                _ => overview.Guests.FirstOrDefault(g => g.Id == row["id"])
            });
        }
        catch (Exception ex)
        {
            AppServices.Dialogs.Toast(ErrorText.Describe(ex));
        }
    }

    /// <param name="tab">처음 보일 탭 — 휴대폰은 상세 화면에서 고른다.</param>
    public static void Open(ServerSession session, PveResource guest, string? tab = null)
    {
        if (PlatformInfo.IsDesktop) GuestNavigator.Create(session, guest, tab).Show();
        else _ = AppServices.Navigator.PushAsync(new GuestDetailViewModel(session, Listed(guest)));
    }

    /// <summary>휴대폰 첫 화면의 목록에 있는 같은 게스트 — 진행 중 작업과 즐겨찾기가 그 객체에 붙는다.</summary>
    internal static PveResource Listed(PveResource guest)
    {
        return (AppServices.Navigator.Home as ClusterViewModel)?.Listed(guest) ?? guest;
    }

    public static void OpenPool(ServerSession session, string pool)
    {
        TableWindow.ShowModal(null, L.T("DcPools_MembersTitle", pool),
            ViewSpecs.Build(PoolMembers.Create(session.Api, pool, session.Permissions.Has("Pool.Allocate"),
                (member, _) => Open(session, member))));
    }

    /// <param name="target">게스트(<see cref="PveResource" />)·<see cref="PveNode" />·<see cref="PveStorage" />.</param>
    /// <param name="tab">관리 창의 탭. 주지 않으면 그 종류의 창에서 마지막에 보던 탭.</param>
    public static void Open(ServerSession session, ClusterOverview overview, object? target, string? tab = null)
    {
        switch (target)
        {
            case PveResource guest:
                Open(session, guest, tab);
                break;
            case PveNode node when PlatformInfo.IsDesktop:
                NodeNavigator.Create(session, node.Node, tab).Show();
                break;
            case PveNode node:
                _ = AppServices.Navigator.PushAsync(new NodeDetailViewModel(session, node,
                    overview.Guests.Where(g => g.Node == node.Node).Select(Listed).ToList()));
                break;
            case PveStorage storage:
                StorageNavigator.Create(session, storage, tab).Show();
                break;
            default:
                AppServices.Dialogs.Toast(L.T("Main2_NothingToOpen")); // SDN 이거나 그 사이 지워졌다
                break;
        }
    }
}
