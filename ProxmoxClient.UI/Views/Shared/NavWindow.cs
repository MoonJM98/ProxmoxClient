using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     탭 탐색 화면(데이터센터·노드·저장소·게스트). 대상의 이름은 화면 제목에만 있다.
///     데스크톱: 왼쪽 탭 목록 + 내용(좁은 태블릿은 목록을 접어 둔다). 모바일: 탭 목록이 보이고, 고르면 그 탭이 새 페이지로 열린다.
///     목록은 묶음(<see cref="NavTab.GroupKey" />)마다 제목을 둔다.
///     <see cref="Show" /> 로 앱 화면 스택에 띄운다(별도 창이 아니라 대화상자·확인 창이 같은 화면 위에 뜬다).
///     단축키: Alt+↑↓ 다른 대상(<see cref="Targets" />), F5·Ctrl+F 는 보이는 탭에 넘긴다.
/// </summary>
public sealed class NavWindow : UserControl, IUnsavedChanges
{
    /// <summary>이보다 좁은 손가락 화면(세워 든 태블릿·펼친 폴더블)은 메뉴를 접어 둔다 — 늘 두면 표에 절반밖에 남지 않는다.</summary>
    public const double NarrowWidth = 900;

    private readonly Dictionary<string, Control> _content = new(StringComparer.Ordinal);
    private readonly ContentControl _body = new();
    private readonly ContentControl _targets = new();
    private readonly ContentControl _headerContent = new() { Classes = { "body" }, IsVisible = false };
    private readonly StackPanel _footer = new();
    private readonly MenuList _list = new() { Classes = { "nav" }, Margin = new Thickness(8) };
    private readonly Border _side = new()
    {
        MinWidth = 230, [!WidthProperty] = TextScale.Size(190), BorderThickness = new Thickness(0, 0, 1, 0), HorizontalAlignment = HorizontalAlignment.Left,
        ZIndex = 1 // Tab 이 메뉴부터 돌게 먼저 놓지만, 접어 둔 것을 열면 내용 위에 온다
    };

    // 접어 둔 메뉴를 여는 단추와, 열려 있는 동안 내용을 가리는 막
    private readonly Button _menu = new()
    {
        Name = "MenuButton", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(PageMargin.Side, 12, PageMargin.Side, 0)
    };

    private readonly Border _scrim = new() { IsVisible = false };
    private readonly string? _kind;
    private readonly ServerSession? _session;
    private TopLevel? _top;
    private bool _running;
    private bool _switching;
    /// <summary>처음 보일 탭을 골랐다 — 그 뒤로 고르는 것만 사용자가 고른 것이다.</summary>
    private bool _opened;

    /// <param name="kind">마지막으로 고른 탭을 함께 기억할 창 종류 — 다른 노드를 열거나 앱을 다시 켜도 그 탭에서 시작한다. null 이면 기억하지 않는다.</param>
    public NavWindow(string title, IReadOnlyList<NavTab> tabs, string? initialTabId = null, string? kind = null)
    {
        Title = title;
        _kind = kind;

        var list = _list;
        Grid.SetRow(_footer, 1);
        var menu = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { new ScrollViewer { Content = list }, _footer } }; // 놓은 순서 = Tab 순서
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

        list.Pressed += tab =>
        {
            CloseMenu();
            if (tab.Run is not null) _ = RunAsync(tab);
        };
        if (PlatformInfo.IsDesktop)
        {
            list.SelectionChanged += (_, _) =>
            {
                if (Selected is not { } tab) return;

                _body.Content = Get(tab);
                _menu.Content = L.T(tab.LabelKey);
                IconAssist.SetIcon(_menu, RowDetailSheet.Icon(tab.IconKey));
                if (_opened) RememberTab();
            };
            list.SelectedItem = Item(initialTabId);
            _side.Child = new DockPanel
            {
                Children =
                {
                    Docked(_targets),
                    Docked(_headerContent),
                    menu
                }
            };
            _side.Bind(Border.BackgroundProperty, _side.GetResourceObservable("CardBackgroundBrush"));
            _side.Bind(Border.BorderBrushProperty, _side.GetResourceObservable("CardBorderBrush"));
            _scrim.Bind(Border.BackgroundProperty, _scrim.GetResourceObservable("ScrimBrush"));
            _scrim.PointerPressed += (_, _) => CloseMenu();
            IconAssist.SetDropdown(_menu, true);
            _menu.Click += (_, _) => _side.IsVisible = _scrim.IsVisible = true;
            var main = new DockPanel { Children = { Docked(_menu), _body } };
            Grid.SetColumn(main, 1);
            Grid.SetColumn(_scrim, 1);
            Content = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), Children = { _side, main, _scrim } };
            if (PlatformInfo.IsTouch) SizeChanged += (_, e) => Fold(e.NewSize.Width < NarrowWidth);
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
            Content = new DockPanel { Children = { Docked(_headerContent), menu } };
        }
    }

    public string Title { get; }

    /// <summary>이 창의 대상(노드 이름 등) — 휴대폰은 탭이 새 페이지로 열리므로 그 제목에 붙인다("디스크 · pve1").</summary>
    public string? Target { get; init; }

    /// <summary>연결한 서버 — PC 는 메뉴 맨 아래에 도는 작업과 실패를 보인다(휴대폰은 첫 화면의 하단 탭에 있다).</summary>
    public ServerSession? Session
    {
        init
        {
            _session = value;
            if (value is null || !PlatformInfo.IsDesktop) return;

            var chip = TaskChip.ForWindow(value);
            chip.Margin = new Thickness(12, 6);
            _footer.Children.Add(chip);
        }
    }

    /// <summary>바꿔 볼 수 있는 대상 — PC 는 메뉴 위에 고르는 단추를 둔다. <see cref="Session" /> 과 함께 준다.</summary>
    public NavTargets? Targets { get; init; }

    /// <summary>메뉴 아래에 둘 것 — 예: 걸린 작업. 여기서는 나타나도 메뉴가 밀리지 않는다.</summary>
    public Control FooterContent
    {
        init => _footer.Children.Insert(0, value);
    }

    /// <summary>메뉴 위에 둘 것 — 예: 게스트 상태와 전원 단추.</summary>
    public Control? HeaderContent
    {
        get => _headerContent.Content as Control;
        set
        {
            _headerContent.Content = value;
            _headerContent.IsVisible = value is not null;
        }
    }

    /// <summary>메뉴를 접어 두면 보던 메뉴의 이름이 적힌 단추로 내용 위에 연다.</summary>
    private void Fold(bool narrow)
    {
        if (_menu.IsVisible == narrow) return;

        _menu.IsVisible = narrow;
        _side.IsVisible = !narrow;
        _scrim.IsVisible = false;
        Grid.SetColumn(_side, narrow ? 1 : 0);
    }

    /// <summary>접어 둔 메뉴가 열려 있으면 닫고 true.</summary>
    internal bool CloseMenu()
    {
        if (!_scrim.IsVisible) return false;

        _side.IsVisible = _scrim.IsVisible = false;
        return true;
    }

    /// <summary>탭을 연다 — 목록에서 고른 것과 같다. 그 내용을 돌려준다(없는 탭이면 null).</summary>
    public Control? OpenTab(string id)
    {
        _list.SelectedItem = Item(id);
        return _content.GetValueOrDefault(id);
    }

    private async Task RunAsync(NavTab tab)
    {
        if (_running) return; // 여는 동안 또 누른 것 — 화면이 둘 열리지 않게

        _running = true;
        try
        {
            await tab.Run!();
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T(tab.LabelKey), ErrorText.Describe(ex));
        }
        finally
        {
            _running = false;
        }
    }

    /// <summary>앱 화면 스택에 띄운다(WPF 의 Show 와 같은 이름).</summary>
    public void Show()
    {
        _ = AppServices.Navigator.PushViewAsync(Title, this);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!PlatformInfo.IsDesktop) return;

        _list.SelectedItem ??= Item(LastTab()) ?? Items.FirstOrDefault();
        _opened = true;
        if (Targets is { } targets && _session is { } session)
            _targets.Content ??= new NavTargetBar(session, targets, target => _ = SwitchToAsync(targets, target, Selected?.Id));
        // 막 열려 초점이 이 화면 밖에 있어도 듣는다. 앞 단계(Tunnel)인 것은 초점이 메뉴에 있을 때 화살표를 메뉴가 먼저 쓰기 때문이다
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnTargetKey, RoutingStrategies.Tunnel);
    }

    /// <summary>이 서버에서 같은 종류의 창을 마지막으로 보던 탭.</summary>
    private string? LastTab()
    {
        return _session is { } session && _kind is { } kind ? GuestListStore.Load(session.Profile.Id).Tabs.GetValueOrDefault(kind) : null;
    }

    private void RememberTab()
    {
        if (_session is not { } session || _kind is not { } kind || Selected is not { } tab) return;

        GuestListStore.Remember(session.Profile.Id, memory => memory with { Tabs = new Dictionary<string, string>(memory.Tabs) { [kind] = tab.Id } });
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(KeyDownEvent, OnTargetKey);
        _top = null;
        CloseMenu(); // 메뉴 위의 [콘솔] 로 떠났다가 돌아올 때
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTargetKey(object? sender, KeyEventArgs e)
    {
        var dialogs = AppServices.Dialogs;
        if (e is not { KeyModifiers: KeyModifiers.Alt, Key: Key.Up or Key.Down } || dialogs.IsDialogOpen || dialogs.IsSheetOpen
            || dialogs.IsBusyVisible || (e.Source as Visual)?.FindAncestorOfType<ComboBox>(true) is not null) // 선택 칸은 이 키로 목록을 편다
            return;
        if (Targets is not { } targets || _targets.Content is not NavTargetBar bar) return;

        e.Handled = true;
        if (bar.Neighbor(e.Key == Key.Up ? -1 : 1) is { } target) _ = SwitchToAsync(targets, target, Selected?.Id);
    }

    /// <summary>
    ///     찾아서 고른 것이 이 창에서 갈 수 있는 곳이면 간다 — 같은 대상이면 탭만 바꾸고, 같은 종류의 다른 대상이면 창을 바꿔 끼운다.
    /// </summary>
    /// <param name="key">대상(<see cref="FindItem.Key" />)이나 대상이 하나뿐인 창의 종류.</param>
    /// <param name="tab">갈 탭. null 이면 보던 탭 그대로.</param>
    internal bool TryGo(string key, string? tab)
    {
        if (key == (Targets?.Current ?? _kind))
        {
            if (tab is not null) OpenTab(tab);
            return true;
        }

        if (Targets is not { } targets || _session?.Overview is not { } overview
                                       || targets.List(overview).FirstOrDefault(item => item.Key == key) is not { } target) return false;

        _ = SwitchToAsync(targets, target, tab ?? Selected?.Id);
        return true;
    }

    /// <summary>다른 대상의 창으로 바꿔 끼운다 — 화면은 쌓이지 않는다.</summary>
    private async Task SwitchToAsync(NavTargets targets, FindItem target, string? tab)
    {
        if (_switching || target.Key == targets.Current || !await UnsavedChanges.MayLeaveAsync(this, Title)) return;

        _switching = true;
        var fresh = await FreshAsync(targets, target);
        _switching = false;
        if (_top is null) return; // 읽는 사이 이 창을 떠났다

        _session!.LastViewed = target.Key;
        var window = targets.Create(fresh, tab);
        await AppServices.Navigator.ReplaceViewAsync(window.Title, window);
        window._list.ContainerFromItem(window._list.SelectedItem!)?.Focus(); // 이어서 키보드로 옮겨 다닐 수 있게
    }

    /// <summary>창을 띄운 뒤 다른 노드로 옮겨졌을 수 있어 다시 읽는다 — 못 읽거나 늦으면 가진 것.</summary>
    private async Task<object> FreshAsync(NavTargets targets, FindItem target)
    {
        try
        {
            var overview = await _session!.RecentOverviewAsync().WaitAsync(TimeSpan.FromSeconds(2));
            return targets.List(overview).FirstOrDefault(item => item.Key == target.Key)?.Target ?? target.Target;
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[관리 창] 대상 새로 읽기 실패: {ex.Message}");
            return target.Target;
        }
    }

    public bool HasUnsavedChanges => UnsavedChanges.Any(_content.Values);

    public void DiscardChanges() => UnsavedChanges.Discard(_content.Values);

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

    /// <summary>내용이 있는 탭들(묶음 제목과 바로 하는 항목은 뺀다).</summary>
    private IEnumerable<ListBoxItem> Items => _list.Items.OfType<ListBoxItem>().Where(item => item.Tag is NavTab { Run: null });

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
        if (PlatformInfo.IsDesktop)
        {
            if (tab.Choices is not { } choices) return row;

            var more = new Button
            {
                Classes = { "icon" }, Flyout = choices(), Padding = default, CornerRadius = new CornerRadius(6),
                MinWidth = PlatformInfo.IsTouch ? 44 : 30, MinHeight = 0, VerticalAlignment = VerticalAlignment.Stretch,
                Content = new Avalonia.Controls.Shapes.Path
                {
                    Classes = { "icon" }, [!WidthProperty] = TextScale.Size(13), [!HeightProperty] = TextScale.Size(13), Data = RowDetailSheet.Icon("IconChevronDown")
                }
            };
            ToolTip.SetTip(more, L.T("Shell_OpenAs"));
            DockPanel.SetDock(more, Dock.Right);
            return new DockPanel { Children = { more, row } };
        }

        // 휴대폰은 새 페이지로 열린다 — 게스트 '관리' 목록처럼 꺾쇠를 둔다
        var chevron = new Avalonia.Controls.Shapes.Path
        {
            Classes = { "icon" }, [!WidthProperty] = TextScale.Size(14), [!HeightProperty] = TextScale.Size(14), Data = RowDetailSheet.Icon("IconChevronRight"), Opacity = 0.5
        };
        DockPanel.SetDock(chevron, Dock.Right);
        return new DockPanel { Children = { chevron, row } };
    }

    private Control Get(NavTab tab)
    {
        if (!_content.TryGetValue(tab.Id, out var view))
        {
            view = tab.Create!();
            _content[tab.Id] = view;
        }

        // 모바일은 같은 내용을 다시 열 수 있으므로 이전 부모에서 떼어 낸다
        if (view.Parent is ContentControl owner) owner.Content = null;
        else if (view.Parent is ContentPage page) page.Content = null;
        return view;
    }

    /// <summary>메뉴 목록 — 누른 항목을 알린다(보던 것을 또 누른 것도). 바로 하는 항목(<see cref="NavTab.Run" />)은 고르지 않는다.</summary>
    private sealed class MenuList : TabList
    {
        private object? _last;

        public MenuList()
        {
            SelectionChanged += (_, _) =>
            {
                // 방향키는 지나가는 항목을 고른다 — 초점만 두고(Enter 로 연다) 보던 탭으로 되돌린다
                if (SelectedItem is ListBoxItem { Tag: NavTab { Run: not null } }) SelectedItem = _last;
                else _last = SelectedItem;
            };
        }

        public event Action<NavTab>? Pressed;

        public override bool UpdateSelectionFromEvent(Control container, RoutedEventArgs e)
        {
            if (container is not ListBoxItem { Tag: NavTab tab }) return base.UpdateSelectionFromEvent(container, e);

            var pressed = IsPicking(container, e);
            var handled = tab.Run is null ? base.UpdateSelectionFromEvent(container, e) : pressed;
            if (pressed) Pressed?.Invoke(tab);
            return handled;
        }
    }
}

/// <summary>밑줄 탭 한 줄.</summary>
internal sealed class SubTabBar : TabList
{
    public SubTabBar()
    {
        Classes.AddRange(["SubTabs", "body"]);
    }
}

/// <summary>위쪽의 밑줄 하위 탭 — WPF SubTabsView 와 같은 생성자. 내용은 처음 고를 때 만든다.</summary>
public sealed class SubTabsView : UserControl, IUnsavedChanges
{
    private readonly Dictionary<int, Control> _built = [];
    private readonly IReadOnlyList<(string LabelKey, Func<Control> Create)> _tabs;
    private readonly ContentControl _body = new();
    private readonly SubTabBar _bar = new();

    public SubTabsView(IReadOnlyList<SubTab> tabs)
        : this(tabs.Where(t => t.Requires is not { IsAvailable: false }).Select(t => (t.LabelKey, t.Create)).ToList())
    {
    }

    public SubTabsView(IReadOnlyList<(string LabelKey, Func<Control> Create)> tabs)
    {
        _tabs = tabs;
        // 글자로 넣는다 — ListBoxItem 을 넣으면 안 보이는 동안(다른 메뉴) 바꾼 선택이 다시 보일 때 옛 것으로 돌아간다
        _bar.ItemsSource = tabs.Select(tab => L.T(tab.LabelKey)).ToList();
        _bar.SelectionChanged += (_, _) =>
        {
            _body.Content = Get(_bar.SelectedIndex);
            Changed?.Invoke();
        };
        DockPanel.SetDock(_bar, Dock.Top);
        Content = new DockPanel { Children = { _bar, _body } };
        if (tabs.Count > 0) _bar.SelectedIndex = 0;
    }

    /// <summary>다른 탭을 골랐다.</summary>
    public event Action? Changed;

    public int SelectedIndex => _bar.SelectedIndex;

    /// <summary>하위 탭을 연다 — 탭을 누른 것과 같다.</summary>
    public void Open(string labelKey)
    {
        _bar.SelectedIndex = _tabs.TakeWhile(tab => tab.LabelKey != labelKey).Count();
    }

    public bool HasUnsavedChanges => UnsavedChanges.Any(_built.Values);

    public void DiscardChanges() => UnsavedChanges.Discard(_built.Values);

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
