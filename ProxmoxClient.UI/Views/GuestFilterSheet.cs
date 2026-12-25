using Avalonia.Controls;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views;

/// <summary>게스트 목록의 정렬·묶기와 필터 — 고르면 뒤 목록에 바로 적용된다.</summary>
public sealed class GuestFilterSheet(ClusterViewModel vm) : PhoneSheet(L.T("Phone_Filter"), Body(vm))
{
    private static StackPanel Body(ClusterViewModel vm)
    {
        var all = L.T("Cluster_FilterAll");
        var body = new StackPanel { Spacing = 2 };
        AddGroup(body, "Phone_Sort", Enum.GetValues<GuestSort>().Select(sort => (GuestListOptions.SortName(sort), sort)),
            vm.Options.Sort, sort => vm.Options = vm.Options with { Sort = sort });
        AddGroup(body, "Shell_GroupBy",
            [(L.T("Shell_GroupNone"), GuestGrouping.None), (L.T("Phone_Node"), GuestGrouping.Node), (L.T("Table_Pool"), GuestGrouping.Pool), (L.T("Phone_Kind"), GuestGrouping.Kind)],
            vm.Grouping, by => vm.Grouping = by);
        AddGroup<ResourceKind?>(body, "Phone_Kind", [(all, null), .. new[] { ResourceKind.Qemu, ResourceKind.Lxc }.Select(kind => (kind.Label(), (ResourceKind?)kind))],
            vm.Options.Kind, kind => vm.Options = vm.Options with { Kind = kind });
        if (vm.GuestNodes.Count > 1)
            AddGroup<string?>(body, "Phone_Node", [(all, null), .. vm.GuestNodes.Select(node => (node, (string?)node))],
                vm.Options.Node, node => vm.Options = vm.Options with { Node = node });
        if (vm.GuestPools.Count > 0)
            AddGroup<string?>(body, "Table_Pool", [(all, null), .. vm.GuestPools.Select(pool => (pool, (string?)pool))],
                vm.Options.Pool, pool => vm.Options = vm.Options with { Pool = pool });
        if (vm.GuestTags.Count > 0)
            AddGroup<string?>(body, "Phone_Tag", [(all, null), .. vm.GuestTags.Select(tag => (tag, (string?)tag))],
                vm.Options.Tag, tag => vm.Options = vm.Options with { Tag = tag });
        return body;
    }

    private static void AddGroup<T>(StackPanel body, string titleKey, IEnumerable<(string Text, T Value)> choices, T current, Action<T> pick)
    {
        var chips = new WrapPanel();
        foreach (var (text, value) in choices)
        {
            var chip = new RadioButton
            {
                Content = text, GroupName = titleKey, Classes = { "chip" }, IsChecked = EqualityComparer<T>.Default.Equals(value, current)
            };
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked == true) pick(value);
            };
            chips.Children.Add(chip);
        }

        body.Children.Add(new TextBlock { Text = L.T(titleKey), Classes = { "section" } });
        body.Children.Add(chips);
    }
}
