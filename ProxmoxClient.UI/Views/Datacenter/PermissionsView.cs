using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>사용자·토큰의 실제 권한 — PC 는 경로 목록과 고른 경로의 권한 표, 휴대폰은 경로 카드와 상세 시트.</summary>
public sealed class PermissionsView : UserControl
{
    private static readonly IReadOnlyList<TableColumn> PathColumns =
    [
        new() { Key = "path", HeaderKey = "Table_Path" },
        new() { Key = "count", HeaderKey = "Sec_PrivCount", Mobile = MobileColumn.Summary, Format = n => L.T("Sec_PrivCountOf", n) },
        new() { Key = "below", HeaderKey = "Sec_AclBelowToo", Mobile = MobileColumn.Detail },
        new() { Key = "here", HeaderKey = "Sec_AclPathOnly", Mobile = MobileColumn.Detail }
    ];

    private readonly TabList _paths = new() { Classes = { "nav" }, Margin = new Thickness(8) };

    public PermissionsView(ProxmoxApiClient api, string id)
    {
        if (!PlatformInfo.IsDesktop)
        {
            Content = new TableTab(async () => ByPath(await UserPermissions.ReadAsync(api, id)), PathColumns, "DcUsers_PermissionsHint",
                filterable: true);
            return;
        }

        var table = new TableTab(async () =>
        {
            var permissions = await UserPermissions.ReadAsync(api, id);
            ShowPaths(permissions);
            return UserPermissions.Rows(permissions);
        }, UserPermissions.Columns, "DcUsers_PermissionsHint", filterable: true);
        _paths.SelectionChanged += (_, _) => table.Narrow = Chosen is { } path ? row => row["path"] == path : null;

        var side = new Border { [!WidthProperty] = TextScale.Size(250), BorderThickness = new Thickness(0, 0, 1, 0), Child = new ScrollViewer { Content = _paths } };
        side.Bind(Border.BackgroundProperty, side.GetResourceObservable("CardBackgroundBrush"));
        side.Bind(Border.BorderBrushProperty, side.GetResourceObservable("CardBorderBrush"));
        DockPanel.SetDock(side, Dock.Left);
        Content = new DockPanel { Children = { side, table } };
    }

    /// <summary>고른 경로. 모든 경로면 null.</summary>
    private string? Chosen => (_paths.SelectedItem as ListBoxItem)?.Tag as string;

    private void ShowPaths(IReadOnlyList<EffectivePermission> permissions)
    {
        var chosen = Chosen;
        var items = permissions.GroupBy(p => p.Path).Select(path => PathItem(path.Key, path.Key, path.Count()))
            .Prepend(PathItem(null, L.T("Sec_AllPaths"), permissions.Count)).ToList();
        _paths.ItemsSource = items;
        _paths.SelectedItem = items.Find(item => item.Tag as string == chosen) ?? items[0];
    }

    private static ListBoxItem PathItem(string? path, string text, int count)
    {
        var number = new TextBlock { Text = count.ToString(), Classes = { "subtle" }, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(number, Dock.Right);
        return new ListBoxItem
        {
            Tag = path, Padding = new Thickness(12, PlatformInfo.IsTouch ? 12 : 6),
            Content = new DockPanel { Children = { number, new TextBlock { Text = text, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis } } }
        };
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, string>> ByPath(IEnumerable<EffectivePermission> permissions)
    {
        return permissions.GroupBy(p => p.Path).Select(path => new Dictionary<string, string>
        {
            ["path"] = path.Key, ["count"] = path.Count().ToString(), ["below"] = Names(path.Where(p => p.Propagates)),
            ["here"] = Names(path.Where(p => !p.Propagates))
        }).ToList();

        static string Names(IEnumerable<EffectivePermission> some) => string.Join('\n', some.Select(p => p.Privilege));
    }
}
