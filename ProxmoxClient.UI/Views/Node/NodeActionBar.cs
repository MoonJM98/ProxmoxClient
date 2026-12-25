using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>노드에 할 일(<see cref="NodeActions" />)의 단추 줄 — 셸 · 일괄 작업 ▾ · 전원 ▾, 꺼진 노드면 깨우기.</summary>
public sealed class NodeActionBar : UserControl
{
    public static readonly StyledProperty<IReadOnlyList<TableAction>> ActionsProperty =
        AvaloniaProperty.Register<NodeActionBar, IReadOnlyList<TableAction>>(nameof(Actions), []);

    private readonly bool _fill;
    private readonly Panel _buttons;

    public NodeActionBar() : this(false)
    {
    }

    /// <param name="fill">좁은 칸을 둘씩 채운다 — 관리 창의 머리글.</param>
    public NodeActionBar(bool fill)
    {
        _fill = fill;
        Content = _buttons = fill
            ? new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"),
                ColumnSpacing = 8, RowSpacing = 8
            }
            : new WrapPanel { ItemSpacing = 6, LineSpacing = 6, ItemsAlignment = WrapPanelItemsAlignment.End };
    }

    public IReadOnlyList<TableAction> Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ActionsProperty) return;

        _buttons.Children.Clear();
        foreach (var group in Actions.GroupBy(action => action.MenuKey ?? action.LabelKey))
        {
            var button = group.First().MenuKey is null ? Single(group.First()) : Menu(group.Key, group);
            Grid.SetRow(button, _buttons.Children.Count / 2);
            Grid.SetColumn(button, _buttons.Children.Count % 2);
            _buttons.Children.Add(button);
        }

        if (_buttons.Children.Count % 2 == 1) Grid.SetColumnSpan(_buttons.Children[^1], 2); // 홀로 남은 단추는 줄을 채운다
        IsVisible = Actions.Count > 0;
    }

    private Button Single(TableAction action)
    {
        var button = Create(L.T(action.LabelKey), action.IconKey);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false; // 거듭 눌러도 한 번만 보낸다
            await NodeActions.RunAsync(action);
            button.IsEnabled = true;
        };
        return button;
    }

    private Button Menu(string menuKey, IEnumerable<TableAction> actions)
    {
        var button = Create(L.T(menuKey), _fill ? string.Empty : NodeActions.MenuIcon(menuKey)); // 좁은 칸에는 화살표만
        IconAssist.SetDropdown(button, true);
        button.Flyout = NodeActions.Menu(actions.Select(action => action with { MenuKey = null }));
        return button;
    }

    private Button Create(string label, string iconKey)
    {
        var button = ActionBar.IconButton(label, iconKey, this);
        button.Margin = default;
        if (!_fill) return button;

        button.Padding = new Thickness(6);
        button[!FontSizeProperty] = TextScale.Font(12);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        return button;
    }
}
