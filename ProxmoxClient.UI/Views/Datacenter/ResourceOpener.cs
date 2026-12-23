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
                TableWindow.ShowModal(null, L.T("DcPools_MembersTitle", row["pool"]), ViewSpecs.Build(
                    PoolMembers.Create(session.Api, row["pool"], session.Permissions.Has("Pool.Allocate"),
                        (member, _) => Open(session, member))));
                return;
            }

            var overview = await session.Api.GetClusterOverviewAsync();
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

    /// <param name="target">게스트(<see cref="PveResource" />)·<see cref="PveNode" />·<see cref="PveStorage" />.</param>
    public static void Open(ServerSession session, ClusterOverview overview, object? target)
    {
        switch (target)
        {
            case PveResource guest when PlatformInfo.IsDesktop:
                GuestNavigator.Create(session, guest).Show();
                break;
            case PveResource guest:
                _ = AppServices.Navigator.PushAsync(new GuestDetailViewModel(session, guest));
                break;
            case PveNode node when PlatformInfo.IsDesktop:
                NodeNavigator.Create(session, node.Node, "summary").Show(); // 상태를 보러 온 것이다
                break;
            case PveNode node:
                _ = AppServices.Navigator.PushAsync(new NodeDetailViewModel(session, node,
                    overview.Guests.Where(g => g.Node == node.Node).ToList()));
                break;
            case PveStorage storage:
                StorageNavigator.Create(session.Api, storage.Node, storage.Storage, storage.Content,
                    session.Permissions, storage.PluginType is { Length: > 0 } type ? type : null).Show();
                break;
            default:
                AppServices.Dialogs.Toast(L.T("Main2_NothingToOpen")); // SDN 이거나 그 사이 지워졌다
                break;
        }
    }
}
