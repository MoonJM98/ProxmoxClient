using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     탭 탐색 화면(데이터센터·노드·스토리지) — WPF NavWindow 와 같은 생성자.
///     데스크톱: 왼쪽 탭 목록 + 내용. 모바일: 탭 목록이 보이고, 고르면 그 탭이 새 페이지로 열린다.
///     목록은 묶음(<see cref="NavTab.GroupKey" />)마다 제목을 둔다.
///     <see cref="Show" /> 로 앱 화면 스택에 띄운다(별도 창이 아니라 대화상자·확인 창이 같은 화면 위에 뜬다).
/// </summary>
public sealed class NavWindow : UserControl
{
    /// <summary>창 종류마다 사용자가 마지막으로 고른 탭 — 다른 노드를 열어도 보던 탭에서 시작한다(앱이 켜져 있는 동안만).</summary>
    private static readonly Dictionary<string, string> LastTabs = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Control> _content = new(StringComparer.Ordinal);
    private readonly ContentControl _body = new();
    private readonly ContentControl _headerContent = new() { IsVisible = false };
    private readonly ListBox _list = new() { Classes = { "nav" }, Margin = new Thickness(8) };

    /// <param name="kind">마지막으로 고른 탭을 함께 기억할 창 종류. null 이면 기억하지 않는다.</param>
    public NavWindow(string title, string header, string headerIconKey, IReadOnlyList<NavTab> tabs,
        string? initialTabId = null, string? kind = null)
    {
        Title = title;

        var list = _list;
        string? group = null;
        foreach (var tab in tabs.Where(tab => tab.Requires is not { IsAvailable: false }))
        {
            if (tab.GroupKey is { } key && key != group) list.Items.Add(GroupTitle(key));
            group = tab.GroupKey;
            list.Items.Add(new ListBoxItem
            {
                Content = TabItemView(tab), Tag = tab,
                Padding = new Thickness(12, PlatformInfo.IsTouch ? 12 : 6) // 마우스는 촘촘하게, 손가락은 누르기 쉽게
            });
        }

        if (PlatformInfo.IsDesktop)
        {
            list.SelectionChanged += (_, _) => _body.Content = Selected is { } tab ? Get(tab) : null;
            list.SelectedItem = Item(initialTabId) ?? Item(kind is null ? null : LastTabs.GetValueOrDefault(kind)) ??
                                Items.FirstOrDefault();
            if (kind is not null)
                list.SelectionChanged += (_, _) =>
                {
                    if (Selected is { } tab) LastTabs[kind] = tab.Id;
                };
            var side = new Border
            {
                Width = 230, BorderThickness = new Thickness(0, 0, 1, 0),
                Child = new DockPanel
                {
                    Children =
                    {
                        Docked(new TextBlock { Text = header, Classes = { "headline" }, Margin = new Thickness(16, 16, 16, 4) }),
                        Docked(_headerContent),
                        new ScrollViewer { Content = list }
                    }
                }
            };
            side.Bind(Border.BackgroundProperty, side.GetResourceObservable("CardBackgroundBrush"));
            side.Bind(Border.BorderBrushProperty, side.GetResourceObservable("CardBorderBrush"));
            DockPanel.SetDock(side, Dock.Left);
            Content = new DockPanel { Children = { side, _body } };
        }
        else
        {
            // 모바일: 목록을 누르면 탭 내용을 새 페이지로
            list.SelectionChanged += async (_, _) =>
            {
                if (Selected is not { } tab) return;

                list.SelectedIndex = -1;
                var name = L.T(tab.LabelKey);
                await AppServices.Navigator.PushViewAsync(Target is null ? name : $"{name} · {Target}", Get(tab));
            };
            Content = new DockPanel { Children = { Docked(_headerContent), new ScrollViewer { Content = list } } };
        }
    }

    public string Title { get; }

    /// <summary>이 창의 대상(노드 이름 등) — 휴대폰은 탭이 새 페이지로 열리므로 그 제목에 붙인다("디스크 · pve1").</summary>
    public string? Target { get; init; }

    /// <summary>머리글 아래(휴대폰은 목록 위)에 둘 것 — 예: 게스트 상태와 전원 단추.</summary>
    public Control? HeaderContent
    {
        get => _headerContent.Content as Control;
        set
        {
            _headerContent.Content = value;
            _headerContent.IsVisible = value is not null;
        }
    }

    /// <summary>탭을 연다 — 목록에서 누른 것과 같다. 그 내용을 돌려준다(없는 탭이면 null).</summary>
    public Control? OpenTab(string id)
    {
        _list.SelectedItem = Item(id);
        return _content.GetValueOrDefault(id);
    }

    /// <summary>앱 화면 스택에 띄운다(WPF 의 Show 와 같은 이름).</summary>
    public void Show()
    {
        _ = AppServices.Navigator.PushViewAsync(Title, this);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && _body.GetVisualDescendants().OfType<IShortcutTarget>().FirstOrDefault() is { } target)
            e.Handled = target.OnShortcut(e);
    }

    private static T Docked<T>(T control) where T : Control
    {
        DockPanel.SetDock(control, Dock.Top);
        return control;
    }

    /// <summary>탭 항목들(묶음 제목은 뺀다).</summary>
    private IEnumerable<ListBoxItem> Items => _list.Items.OfType<ListBoxItem>().Where(item => item.Tag is NavTab);

    private NavTab? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as NavTab;

    private ListBoxItem? Item(string? id)
    {
        return Items.FirstOrDefault(item => ((NavTab)item.Tag!).Id == id);
    }

    /// <summary>묶음 제목 — 꺼 두어 누르거나 방향키로 갈 수 없다.</summary>
    private static ListBoxItem GroupTitle(string key)
    {
        return new ListBoxItem
        {
            Content = new TextBlock { Text = L.T(key), Classes = { "section" }, Margin = default },
            Padding = new Thickness(12, 10, 12, 4), IsEnabled = false
        };
    }

    private static Control TabItemView(NavTab tab)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children =
            {
                new Avalonia.Controls.Shapes.Path { Data = RowDetailSheet.Icon(tab.IconKey), Classes = { "icon" } },
                new TextBlock { Text = L.T(tab.LabelKey), VerticalAlignment = VerticalAlignment.Center }
            }
        };
        if (PlatformInfo.IsDesktop) return row;

        // 휴대폰은 새 페이지로 열린다 — 게스트 '관리' 목록처럼 꺾쇠를 둔다
        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Classes = { "icon" }, Width = 14, Height = 14, Data = RowDetailSheet.Icon("IconChevronRight"), Opacity = 0.5
        };
        DockPanel.SetDock(chevron, Dock.Right);
        return new DockPanel { Children = { chevron, row } };
    }

    private Control Get(NavTab tab)
    {
        if (!_content.TryGetValue(tab.Id, out var view))
        {
            view = tab.Create();
            _content[tab.Id] = view;
        }

        // 모바일은 같은 내용을 다시 열 수 있으므로 이전 부모에서 떼어 낸다
        if (view.Parent is ContentControl owner) owner.Content = null;
        else if (view.Parent is ContentPage page) page.Content = null;
        return view;
    }
}

/// <summary>위쪽 칩 모양 하위 탭 — WPF SubTabsView 와 같은 생성자.</summary>
public sealed class SubTabsView : UserControl
{
    private readonly Dictionary<int, Control> _built = [];
    private readonly IReadOnlyList<(string LabelKey, Func<Control> Create)> _tabs;
    private readonly ContentControl _body = new();
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 10, 12, 0) };

    public SubTabsView(IReadOnlyList<SubTab> tabs)
        : this(tabs.Where(t => t.Requires is not { IsAvailable: false }).Select(t => (t.LabelKey, t.Create)).ToList())
    {
    }

    public SubTabsView(IReadOnlyList<(string LabelKey, Func<Control> Create)> tabs)
    {
        _tabs = tabs;
        var group = "sub" + Guid.NewGuid().ToString("N");
        for (var i = 0; i < tabs.Count; i++)
        {
            var index = i;
            var chip = new RadioButton { Content = L.T(tabs[i].LabelKey), GroupName = group, Classes = { "chip" } };
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked != true) return;

                chip.BringIntoView(); // 좁은 화면은 칩 줄이 옆으로 밀린다
                _body.Content = Get(index);
            };
            _bar.Children.Add(chip);
        }

        Content = new DockPanel
        {
            Children =
            {
                Top(new ScrollViewer
                {
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = _bar
                }),
                _body
            }
        };
        if (tabs.Count > 0) Open(tabs[0].LabelKey);
    }

    /// <summary>하위 탭을 연다 — 칩을 누른 것과 같다.</summary>
    public void Open(string labelKey)
    {
        ((RadioButton)_bar.Children[_tabs.TakeWhile(tab => tab.LabelKey != labelKey).Count()]).IsChecked = true;
    }

    public IReadOnlyList<Control> BuildAll()
    {
        return Enumerable.Range(0, _tabs.Count).Select(Get).ToList();
    }

    private static T Top<T>(T control) where T : Control
    {
        DockPanel.SetDock(control, Dock.Top);
        return control;
    }

    private Control Get(int index)
    {
        if (!_built.TryGetValue(index, out var view))
        {
            view = _tabs[index].Create();
            _built[index] = view;
        }

        return view;
    }
}
