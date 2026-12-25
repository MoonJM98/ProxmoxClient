using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>찾기 칸과 결과 목록 — 바로 찾기와 관리 창의 대상 고르기가 함께 쓴다.</summary>
public partial class FindList : UserControl
{
    private const int PageRows = 8;

    public static readonly StyledProperty<double> DetailWidthProperty =
        AvaloniaProperty.Register<FindList, double>(nameof(DetailWidth), 120);

    private IReadOnlyList<FindItem> _items = [];
    private string _query = string.Empty;

    public FindList()
    {
        InitializeComponent();
        SizeChanged += (_, e) => DetailWidth = e.NewSize.Width * 0.45; // 이름이 먼저다
        Query.TextChanged += (_, _) =>
        {
            if ((Query.Text ?? string.Empty) != _query) Filter(null);
        };
        Query.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
        List.Tapped += (_, e) =>
        {
            var pressed = e.Source as Visual;
            if (pressed?.FindAncestorOfType<Button>(true) is null
                && pressed?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is FindItem item) Chosen?.Invoke(item);
        };
    }

    public string? Hint { init => Query.PlaceholderText = value; }

    /// <summary>한 번에 보일 줄 수.</summary>
    public int Limit { get; init; } = int.MaxValue;

    /// <summary>줄에서 바로 하는 단추를 둔다.</summary>
    public bool ShowsActions { get; init; }

    public event Action<FindItem>? Chosen;

    public event Action<FindAction>? ActionChosen;

    public FindItem? Selected => List.SelectedItem as FindItem;

    /// <summary>찾은 수.</summary>
    public int Count => List.ItemCount;

    /// <summary>곁들인 글의 가장 넓은 폭.</summary>
    public double DetailWidth
    {
        get => GetValue(DetailWidthProperty);
        private set => SetValue(DetailWidthProperty, value);
    }

    /// <summary>찾을 것을 넣는다 — 고른 줄은 그대로 두고, 처음이면 <paramref name="selected" /> 를 고른다.</summary>
    public void Show(IEnumerable<FindItem> items, string? selected = null)
    {
        _items = [..items];
        Filter(Selected?.Key ?? selected);
    }

    /// <summary>찾는 글을 비우고 바로 칠 수 있게 한다.</summary>
    public void Start(string? selected = null)
    {
        Query.Text = string.Empty;
        Filter(selected);
        Query.Focus();
    }

    /// <param name="selected">고를 줄. 없으면 맨 위 — 찾는 글이 바뀌면 가장 잘 맞는 것을 바로 연다.</param>
    private void Filter(string? selected)
    {
        _query = Query.Text ?? string.Empty;
        var found = _items.Select(item => (Item: item, Rank: item.Rank(_query))).Where(x => x.Rank is not null)
            .OrderBy(x => x.Rank).Take(Limit).Select(x => x.Item).ToList();
        List.ItemsSource = found;
        Select(Math.Max(0, found.FindIndex(item => item.Key == selected)));
        Empty.IsVisible = _items.Count > 0 && found.Count == 0;
    }

    private void Select(int index)
    {
        List.SelectedIndex = Math.Clamp(index, 0, Math.Max(0, List.ItemCount - 1));
        if (List.SelectedItem is { } item) List.ScrollIntoView(item);
    }

    private void OnActionClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is FindAction action) ActionChosen?.Invoke(action);
    }

    /// <summary>찾기 칸에 초점을 둔 채 목록을 움직인다.</summary>
    private void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == AppKeys.Command && Selected?.Actions.FirstOrDefault(a => a.OnCtrlEnter) is { } action)
        {
            e.Handled = true;
            ActionChosen?.Invoke(action);
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None) return;

        switch (e.Key)
        {
            case Key.Up or Key.Down or Key.PageUp or Key.PageDown:
                Select(List.SelectedIndex + e.Key switch { Key.Up => -1, Key.Down => 1, Key.PageUp => -PageRows, _ => PageRows });
                break;
            case Key.Enter when Selected is { } item:
                Chosen?.Invoke(item);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
