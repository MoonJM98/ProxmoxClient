using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>작업 버튼 줄(표가 아닌 화면용) — WPF ActionBar 와 같은 규칙(같은 MenuKey 는 한 메뉴로).</summary>
public static class ActionBar
{
    public static void Populate(Panel panel, IEnumerable<TableAction> actions, Control host, TextBlock status)
    {
        var available = actions.Where(action => action.Requires is not { IsAvailable: false })
            .OrderBy(action => action.IsDanger).ToList();
        var menus = available.Where(action => action.MenuKey is not null)
            .GroupBy(action => action.MenuKey!)
            .Where(group => group.Count() > 1)
            .ToList();
        var inMenu = menus.SelectMany(group => group).ToHashSet(ReferenceEqualityComparer.Instance);

        var loose = available.Where(action => !inMenu.Contains(action)).ToList();
        var danger = loose.Where(action => action.IsDanger).ToList();
        if (!PlatformInfo.IsDesktop && danger.Count > 0)
        {
            // 좁은 화면에서 위험한 작업이 이름 없는 아이콘으로 남지 않게 나머지를 ⋯ 로 모은다
            foreach (var action in danger) AddDanger(action);
            var others = available.Except(danger).ToList();
            if (others.Count > 0) panel.Children.Add(CreateMenuButton("Common_More", others, host, status));
            return;
        }

        foreach (var action in loose.Except(danger))
            panel.Children.Add(CreateButton(action, host, status));
        foreach (var menu in menus)
            panel.Children.Add(CreateMenuButton(menu.Key, menu.ToList(), host, status));
        foreach (var action in danger) AddDanger(action);

        void AddDanger(TableAction action)
        {
            var button = CreateButton(action, host, status);
            MarkDanger(button, apart: panel.Children.Count > 0);
            panel.Children.Add(button);
        }
    }

    /// <summary>되돌리기 어려운 작업 — 빨간 글자로, 옆 단추와 떼어 둔다.</summary>
    internal static void MarkDanger(Button button, bool apart)
    {
        button.Classes.Add("danger");
        if (apart && PlatformInfo.IsDesktop) button.Margin = new Thickness(12, 0, 8, 4);
    }

    /// <summary>WPF 와 같은 아이콘 버튼(IconAssist — 아이콘 + 글자, 아이콘만이면 글자 없이 툴팁).</summary>
    /// <param name="keepLabel">좁은 화면에서도 글자를 숨기지 않는다.</param>
    internal static Button IconButton(string label, string iconKey, Control host, bool iconOnly = false,
        bool keepLabel = false)
    {
        var button = new Button
        {
            Content = iconOnly ? null : label, Margin = new Thickness(0, 0, 8, 4),
            Padding = iconOnly ? new Thickness(8, 6) : new Thickness(12, 6)
        };
        if ((host.TryFindResource(iconKey, out var icon) ||
             Application.Current?.TryGetResource(iconKey, Application.Current.ActualThemeVariant, out icon) == true) &&
            icon is Geometry geometry)
            Controls.IconAssist.SetIcon(button, geometry);
        ToolTip.SetTip(button, label);
        if (!keepLabel) Controls.CompactButton.Apply(button, label); // 좁은 화면: 아이콘만, 길게 누르면 이름
        return button;
    }

    private static Button CreateButton(TableAction action, Control host, TextBlock status)
    {
        var button = IconButton(Loc.T(action.LabelKey), action.IconKey, host, action.IconOnly, keepLabel: action.IsDanger);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                await RunAsync(action, host, status);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    private static Button CreateMenuButton(string menuKey, IReadOnlyList<TableAction> actions, Control host,
        TextBlock status)
    {
        var button = IconButton(Loc.T(menuKey), "IconMore", host);
        Controls.IconAssist.SetDropdown(button, true);
        var menu = new MenuFlyout();
        foreach (var action in actions)
        {
            var item = new MenuItem { Header = Loc.T(action.LabelKey) };
            if (action.IsDanger) item.Classes.Add("danger");
            item.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try
                {
                    await RunAsync(action, host, status);
                }
                finally
                {
                    button.IsEnabled = true;
                }
            };
            menu.Items.Add(item);
        }

        button.Flyout = menu;
        return button;
    }

    private static async Task RunAsync(TableAction action, Control host, TextBlock status)
    {
        status.Text = string.Empty; // 이번에 잘되면 알릴 글이 없을 수 있다 — 앞의 실패가 남지 않게
        try
        {
            if (await ActionRunner.RunAsync(action, null, host) is { } result) status.Show(result, StatusLevel.Good);
        }
        catch (Exception ex)
        {
            status.Show(Loc.T("TableTab_ActionFailed", ErrorText.Describe(ex)), StatusLevel.Error);
        }
    }
}
