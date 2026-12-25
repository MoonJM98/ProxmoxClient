using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Services;

/// <summary>찾아서 여는 것 하나.</summary>
/// <param name="Key">같은 것인지 가리는 값 — 목록을 새로 읽어도 고른 줄이 그대로 남는다.</param>
/// <param name="Target">여는 것(<see cref="PveResource" />·<see cref="PveNode" />·<see cref="PveStorage" />). 메뉴는 여는 함수.</param>
/// <param name="Detail">이름 옆의 흐린 글.</param>
/// <param name="Rank">찾는 글에 얼마나 잘 맞나(<see cref="FindRank" />).</param>
public sealed record FindItem(string Key, object Target, string Title, string Detail, string IconKey, Func<string?, int?> Rank)
{
    public Geometry? Icon => RowDetailSheet.Icon(IconKey);

    /// <summary>상태 점. 상태가 없는 것이면 null.</summary>
    public IBrush? Dot { get; init; }

    public bool HasDot => Dot is not null;

    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>열지 않고 줄에서 바로 하는 일.</summary>
    public IReadOnlyList<FindAction> Actions { get; init; } = [];

    /// <summary>화면 읽기가 읽는 글.</summary>
    public override string ToString() => $"{Title}, {Detail}";
}

/// <param name="OnCtrlEnter">Ctrl+Enter 로도 한다.</param>
public sealed record FindAction(string Label, string IconKey, Func<Task> Run, bool OnCtrlEnter = false)
{
    public Geometry? Icon => RowDetailSheet.Icon(IconKey);
}

/// <summary>클러스터 현황에서 찾을 것들을 뽑는다.</summary>
internal static class FindItems
{
    public static IEnumerable<FindItem> Guests(ClusterOverview overview)
    {
        return overview.Guests.OrderBy(g => g.VmId).Select(guest =>
            new FindItem(guest.Id, guest, $"{guest.VmId} {guest.Name}",
                Join([guest.Kind.Label(), guest.Node, guest.Pool is { } pool ? $"{L.T("Table_Pool")} {pool}" : null]),
                guest.Kind == ResourceKind.Lxc ? "IconBox" : "IconMonitor", query => GuestSearch.Rank(guest, query))
            {
                Dot = Dot(guest.Status), Tags = guest.Tags
            });
    }

    public static IEnumerable<FindItem> Nodes(ClusterOverview overview)
    {
        var kind = L.T("Table_Node");
        return overview.Nodes.OrderBy(n => n.Node, StringComparer.OrdinalIgnoreCase).Select(node =>
            new FindItem(NodeKey(node.Node), node, node.Node, Join([kind, StatusNames.Resource(node.Status)]), "IconServer",
                query => FindRank.Of(query, node.Node, null, [kind])) { Dot = Dot(node.Status) });
    }

    public static string NodeKey(string node)
    {
        return "node/" + node;
    }

    public static IEnumerable<FindItem> Storages(ClusterOverview overview)
    {
        var kind = L.T("Table_Storage");
        return overview.Storages.OrderBy(s => s.Storage, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Node, StringComparer.OrdinalIgnoreCase).Select(storage =>
                new FindItem(storage.Id, storage, storage.Storage, Join([kind, storage.IsShared ? L.T("Table_Shared") : storage.Node]), "IconDatabase",
                    query => FindRank.Of(query, storage.Storage, null, [kind, storage.Node, storage.PluginType]))
                {
                    Dot = Dot(storage.Status)
                });
    }

    /// <summary>목록과 같은 색 — PC 와 휴대폰의 팔레트가 다르다.</summary>
    private static IBrush Dot(string status)
    {
        return PlatformInfo.IsDesktop ? StatusChip.BrushOf(StatusNames.ResourceLevel(status)) : Conv.StatusToBrush(status);
    }

    private static string Join(IEnumerable<string?> parts)
    {
        return string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part)));
    }
}
