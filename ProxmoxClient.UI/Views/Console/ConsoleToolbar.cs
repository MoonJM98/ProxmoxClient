using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>콘솔·터미널 화면 위 도구 막대를 이루는 것 — 막대, 단추, 메뉴, [전원 ▾].</summary>
internal static class ConsoleToolbar
{
    private static readonly (GuestPowerAction Action, string Icon)[] PowerActions =
    [
        (GuestPowerAction.Start, "IconPlay"), (GuestPowerAction.Resume, "IconResume"),
        (GuestPowerAction.Shutdown, "IconPower"), (GuestPowerAction.Reboot, "IconRotate"),
        (GuestPowerAction.Suspend, "IconPause"), (GuestPowerAction.Hibernate, "IconMoon"),
        (GuestPowerAction.Stop, "IconSquare"), (GuestPowerAction.Reset, "IconRotate")
    ];

    /// <summary>단추가 넘치면 다음 줄로 꺾이는 막대. <paramref name="last" /> 는 오른쪽 끝에 둔다.</summary>
    public static Border Bar(IEnumerable<Control> buttons, Control? last = null)
    {
        var row = new WrapPanel();
        row.Children.AddRange(buttons);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { row } };
        if (last is not null)
        {
            Grid.SetColumn(last, 1);
            grid.Children.Add(last);
        }

        var bar = new Border
        {
            Classes = { "Toolbar" }, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 6), Child = grid
        };
        bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("BrushPanel"));
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("BrushBorder"));
        return bar;
    }

    /// <summary>단추 — 포커스를 받지 않는다(누른 뒤에도 키보드가 원격 화면으로 간다).</summary>
    public static Button Button(string label, string? iconKey, Func<Task>? run = null, string? tip = null)
    {
        var button = new Button
        {
            Content = label, Margin = new Thickness(0, 0, 6, 0), Focusable = false
        };
        if (!PlatformInfo.IsTouch) button.Scaled(b => b.MinHeight = TextScale.Of(31)); // 한글이 없는 단추도 같은 높이로
        if (iconKey is not null)
        {
            IconAssist.SetIcon(button, RowDetailSheet.Icon(iconKey));
            CompactButton.Apply(button, label);
        }

        if (tip is not null) ToolTip.SetTip(button, tip);
        if (run is not null) button.Click += async (_, _) => await run();
        return button;
    }

    /// <summary>글자와 함께 커지는 크기를 정한다 — 화면에 있는 동안 글자 배율이 바뀌면 다시 정한다.</summary>
    public static T Scaled<T>(this T control, Action<T> size) where T : Control
    {
        void Update() => size(control);
        control.AttachedToVisualTree += (_, _) =>
        {
            Update();
            TextScale.Changed += Update;
        };
        control.DetachedFromVisualTree += (_, _) => TextScale.Changed -= Update;
        return control;
    }

    /// <summary>누르면 메뉴가 열리는 단추로 만든다. 닫히면 <paramref name="closed" />(원격 화면으로 포커스).</summary>
    public static Button WithMenu(this Button button, MenuFlyout menu, Action closed)
    {
        IconAssist.SetDropdown(button, true);
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(closed);
        button.Flyout = menu;
        return button;
    }

    public static Border Separator()
    {
        var border = new Border { Width = 1, Margin = new Thickness(4, 4, 10, 4) };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("BrushBorder"));
        return border;
    }

    public static MenuItem Item(string header, Func<Task> run, string? iconKey = null, string? tip = null)
    {
        var item = new MenuItem { Header = header };
        if (iconKey is not null)
            item.Icon = new Avalonia.Controls.Shapes.Path { Classes = { "icon" }, Data = RowDetailSheet.Icon(iconKey) };
        if (tip is not null) ToolTip.SetTip(item, tip);
        item.Click += async (_, _) => await run();
        return item;
    }

    /// <summary>전원 메뉴 — 열 때 지금 상태로 할 수 있는 것만 보인다(메인 화면과 같은 규칙).</summary>
    public static MenuFlyout PowerMenu(Func<ConsoleViewModelBase?> current)
    {
        var menu = new MenuFlyout();
        foreach (var (action, icon) in PowerActions)
        {
            var item = Item(GuestPowerRules.Label(action), () => current()?.RunPowerAsync(action) ?? Task.CompletedTask, icon);
            item.Tag = action;
            if (action == GuestPowerAction.Stop && item.Icon is Shape square)
                square.Bind(Shape.StrokeProperty, square.GetResourceObservable("BrushErr"));
            menu.Items.Add(item);
        }

        menu.Opening += async (_, _) =>
        {
            Update();
            if (current() is { } vm) await vm.RefreshGuestStatusAsync(); // 화면을 연 뒤 다른 곳에서 켜고 껐을 수 있다
            Update();
        };
        return menu;

        void Update()
        {
            foreach (var item in menu.Items.OfType<MenuItem>())
                item.IsVisible = GuestPowerRules.IsAvailable((GuestPowerAction)item.Tag!, current()?.Guest);
        }
    }
}
