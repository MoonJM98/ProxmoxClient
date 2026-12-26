using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>작업 버튼 줄(표가 아닌 화면용) — WPF ActionBar 와 같은 규칙(같은 MenuKey 는 한 메뉴로).</summary>
public static class ActionBar
{
    /// <summary>단추 옆에 설명이나 주소 칸을 둘 때 그 최소 폭.</summary>
    private const double MinRestWidth = 160;

    /// <summary>
    ///     마지막에 둔 설명·주소 칸의 자리가 모자라면 <paramref name="bar" /> 의 줄을 위아래로 쌓는다 —
    ///     설명이 한 글자씩 세로로 늘어서면 아래의 목록이 화면 밖으로 밀린다.
    /// </summary>
    internal static void StackWhenNarrow(DockPanel bar)
    {
        var rest = bar.Children[^1];
        var sides = bar.Children.SkipLast(1).Select(side => (Side: side, Dock: DockPanel.GetDock(side))).ToList();
        foreach (var part in bar.Children.Append(bar)) KeyboardNavigation.SetTabNavigation(part, KeyboardNavigationMode.Local);
        rest.TabIndex = 1;
        bar.SizeChanged += (_, _) => Fit();
        foreach (var (side, _) in sides) side.SizeChanged += (_, _) => Fit();

        void Fit()
        {
            var room = bar.Bounds.Width - sides.Sum(x => x.Side.DesiredSize.Width);
            var stacked = room < (rest.IsVisible ? TextScale.Of(MinRestWidth) : 1);
            foreach (var (side, dock) in sides)
            {
                DockPanel.SetDock(side, stacked ? Dock.Top : dock);
                side.TabIndex = !stacked && dock == Dock.Right ? 2 : 0; // 오른쪽 것은 먼저 놓이지만 Tab 은 나머지 다음에 간다
            }
        }
    }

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
            MarkDanger(button, panel.Children.LastOrDefault());
            panel.Children.Add(button);
        }
    }

    /// <summary>되돌리기 어려운 작업 — 빨간 글자로, 앞 단추와 떼어 둔다. 간격은 앞 단추에 주어 다음 줄로 내려가도 왼쪽이 맞는다.</summary>
    internal static void MarkDanger(Button button, Control? before)
    {
        button.Classes.Add("danger");
        if (before is not null && PlatformInfo.IsDesktop) before.Margin = new Thickness(0, 0, 20, 4);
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
        button.DisableWithout(action.Lacks?.Invoke(null));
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
        var button = IconButton(Loc.T(menuKey), actions[0].MenuIconKey ?? "IconMore", host);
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
