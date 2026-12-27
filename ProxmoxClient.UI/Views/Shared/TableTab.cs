using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     서버 목록 하나를 보여 주는 표(위: 작업 단추 · 새로고침 · 필터 / 가운데: 목록 / 아래: 상태 줄).
///     PC·태블릿은 표(TableTab.Grid.cs), 휴대폰은 카드와 상세 시트(TableTab.Cards.cs)다.
///     다시 읽거나 걸러도 정렬·고른 행·보던 자리는 그대로 둔다.
/// </summary>
public sealed partial class TableTab : UserControl, IShortcutTarget
{
    private const int MaxLooseActions = 5;
    private const int KeepVisibleActions = 4;
    private const string AutoMoreMenu = "GuestLife_MoreMenu";

    /// <summary>행이 이보다 많으면 필터 칸이 저절로 나온다.</summary>
    private const int FilterOverRows = 10;

    private const double RowBarHeight = 4;

    /// <summary>다시 보일 때 이보다 오래된 목록은 새로 읽는다.</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);

    /// <summary>위의 단추와 그 작업 — 펼침 단추면 메뉴에 든 것 모두.</summary>
    private readonly List<(Button Button, IReadOnlyList<TableAction> Actions, string Tip)> _actions = [];
    private readonly IReadOnlyList<TableColumn> _columns;
    private readonly Func<Task<IReadOnlyList<IReadOnlyDictionary<string, string>>>> _load;
    private readonly Action<IReadOnlyDictionary<string, string>, Control?>? _open;
    private readonly bool _filterable;
    private readonly PeriodicRefresher _refresher;
    private readonly TextBox _filter;
    private readonly CheckBox _showHidden = new() { Margin = new Thickness(12, 0, 0, 0), IsVisible = false };
    private readonly FitWrapPanel _actionPanel = new();
    private readonly ProgressBar _loading = new()
        { IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Top, IsVisible = false };
    private readonly ProgressBar _rowBar = new() // 작업하는 줄의 아래 끝에 겹쳐 둔다
        { IsIndeterminate = true, Height = RowBarHeight, VerticalAlignment = VerticalAlignment.Top, IsVisible = false, IsHitTestVisible = false };
    private readonly SelectableTextBlock _empty = new()
    {
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        [KeyboardNavigation.IsTabStopProperty] = false
    };
    private readonly Button _retryEmpty = new()
        { Content = L.T("Tables_Retry"), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _notice;
    private readonly NoticeBar _banner = new() { Margin = new Thickness(0, 2, 0, 10) };
    private readonly WrapPanel _rowFilters = new() { IsVisible = false, Margin = new Thickness(0, 2, 0, 8) };
    private readonly SelectableTextBlock _status = new() { Classes = { "DialogStatus" } };
    private readonly Button _retry = Link("Tables_Retry");
    private readonly Button _log = Link("TaskNotice_OpenLog");
    private readonly ContentControl _footer = new() { Margin = new Thickness(12, 0, 0, 0) };
    private readonly string _about; // 표의 안내
    private readonly TextBlock _hint = new()
    {
        Foreground = Brush("BrushDim"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(PlatformInfo.IsDesktop ? 4 : 0, 0, 0, 4)
    };
    private readonly TextBlock _lacking = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBlock _blocked = new()
        { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _dropped = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
    private int _picks;
    private readonly StackPanel _top;
    private readonly Panel _body;
    private readonly Grid _root;

    /// <summary>고른 행에 하는 작업 — 휴대폰은 상세 시트에, PC 는 오른쪽 클릭 메뉴에도 나온다.</summary>
    private readonly List<TableAction> _rowActions;

    /// <summary>행을 여는 화면이 따로 없을 때 두 번 누르면 할 작업.</summary>
    private readonly TableAction? _default;
    private readonly List<TableRow> _rows = [];
    private readonly Dictionary<TableRow, TableRow> _owners = []; // 딸린 행 → 제 행
    private readonly DispatcherTimer _clock; // 도는 작업의 걸린 시간
    private bool _running; // 작업 실행 중
    private TableRow? _worked; // 실행 중인 작업의 줄 — 고르지 않고 하는 작업이면 null
    private bool _reading;
    private bool _asked; // 다음 읽기는 사용자가 시킨 것
    private bool _isLow; // 눕힌 휴대폰
    private bool _arranging; // 다시 그리는 동안 고른 행이 잠깐 풀린다 — 그때 단추를 끄면 누르던 것이 끊긴다
    private long? _readAt; // 없으면 다시 보일 때 새로 읽는다
    private string? _error;
    private TableBanner? _shownBanner;
    private (string Text, StatusLevel Level)? _result; // 마지막 작업의 결과
    private PveTask? _task; // 마지막 작업이 시작한 서버 작업

    /// <param name="filterable">행이 적어도 필터 칸을 보인다.</param>
    /// <param name="refreshEvery">주면 보이는 동안 이 간격으로 새로 읽는다(상태를 지켜보는 표).</param>
    public TableTab(
        Func<Task<IReadOnlyList<IReadOnlyDictionary<string, string>>>> load,
        IReadOnlyList<TableColumn> columns,
        string hintKey,
        IReadOnlyList<TableAction>? actions = null,
        bool filterable = false,
        Action<IReadOnlyDictionary<string, string>, Control?>? open = null,
        TimeSpan? refreshEvery = null)
    {
        _load = load;
        _open = open;
        _filterable = filterable;
        _about = L.Has(hintKey) ? L.T(hintKey) : string.Empty;
        _refresher = new PeriodicRefresher(refreshEvery ?? StaleAfter, LoadAsync);
        (_titleColumn, _statusColumn) = PickTitleAndStatus(columns);
        _summaryColumns = PickSummary(columns, _titleColumn, _statusColumn);
        _columns = columns.Select((column, i) => WithStateNames(column, i == _statusColumn)).ToList();

        var available = Supported(actions ?? []);
        _rowActions = available.Where(a => a.NeedsSelection).ToList();
        if (open is null)
            _default = available.Find(a => a.IsDefault) ?? _rowActions.Find(a => a.LabelKey == "Action_Edit");
        // 휴대폰은 항목에 하는 작업이 상세 시트에 있으므로 위에는 고르지 않고 하는 작업만 둔다
        AddActions(PlatformInfo.IsDesktop ? available : available.Where(a => !a.NeedsSelection).ToList());
        // 여는 것 말고 할 작업이 없으면(검색 결과 등) 누르면 바로 연다
        TapOpens = (open is not null || _default is not null) && _rowActions.Count == 0;

        _filter = FilterBox();
        _showHidden.IsCheckedChanged += (_, _) => ApplyFilter(Selected);
        Control list;
        if (PlatformInfo.IsDesktop)
        {
            _view = new DataGridCollectionView(_rows) { Filter = row => Matches((TableRow)row) };
            list = _grid = CreateGrid();
        }
        else
        {
            list = CreateCards();
        }

        _notice = new StackPanel
        {
            Spacing = 12, Margin = new Thickness(24), IsVisible = false, VerticalAlignment = VerticalAlignment.Center,
            Children = { _empty, _retryEmpty }
        };
        _retryEmpty.Click += (_, _) => _ = ReloadAsync();
        _retry.Click += (_, _) => _ = ReloadAsync();
        _log.Click += (_, _) => TaskTracker.Current?.OpenLogAsync(_task!);
        _clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => ShowStatus());
        _clock.Stop();

        _top = new StackPanel { Classes = { "body" }, Children = { TopBar(), _lacking, _rowFilters, _banner } };
        _body = new Panel { Children = { list, _dropLine, _loading, _rowBar } };
        _body.LayoutUpdated += (_, _) =>
        {
            if (_running) ShowProgress(); // 줄이 밀리거나 다시 그려져도 따라간다
        };
        var bottom = new StackPanel
        {
            Classes = { "body" }, Margin = new Thickness(0, 10, 0, 0),
            Children = { new WrapPanel { Children = { _status, _retry, _log, _showHidden, _footer, _blocked } }, _dropped }
        };
        if (PlatformInfo.IsDesktop) bottom.Classes.Add("chrome");
        Grid.SetRow(_body, 1);
        Grid.SetRow(bottom, 2);
        Content = _root = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"),
            Margin = PageMargin.All,
            Children = { _top, _body, bottom }
        };
        if (list is RefreshContainer { Content: ListBox cards })
        {
            cards.Tag = _notice; // 목록 안에 있어야 그 위에서도 당겨진다
            LowScreen.Watch(this, low => Lay(cards, low));
        }
        else
        {
            _body.Children.Add(_notice);
        }

        UpdateActionState();

        AttachedToVisualTree += (_, _) =>
        {
            if (refreshEvery is not null) _refresher.Start();
            if (_readAt is not { } at || Environment.TickCount64 - at > (refreshEvery ?? StaleAfter).TotalMilliseconds)
                _ = ReloadAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher.Stop();
    }

    /// <summary>작업이 끝나 목록을 새로 읽었다.</summary>
    public event Action? Changed;

    /// <summary>
    ///     휴대폰: 카드를 누르면 상세 시트 대신 바로 연다(설정 목록처럼 여는 것이 곧 편집인 경우).
    ///     상세 시트(모든 값·다른 작업)는 길게 눌러 연다.
    /// </summary>
    public bool TapOpens { get; set; }

    /// <summary>이 항목을 열 수 있는지(파일 목록의 파일처럼 못 여는 항목은 누르면 상세 시트).</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? OpenableIf { get; set; }

    /// <summary>다른 행에 딸린 행이 있는 표 — <see cref="TableSpec.Nested" />.</summary>
    public (string NameKey, string ParentKey)? Nested { get; init; }

    /// <summary>표 위의 안내 — 목록과 함께 읽는다. 알릴 것이 없으면 null.</summary>
    public Func<Task<TableBanner?>>? Banner { get; init; }

    /// <summary>표 위의 칩으로 골라 보기 — 첫째가 처음 값이다.</summary>
    public IReadOnlyList<RowFilter> RowFilters
    {
        init
        {
            foreach (var filter in value)
            {
                var chip = new RadioButton { Content = L.T(filter.LabelKey), Classes = { "chip" }, IsChecked = filter == value[0] };
                chip.IsCheckedChanged += (_, _) =>
                {
                    if (chip.IsChecked != true) return;

                    _result = null;
                    Narrow = filter.Keep;
                };
                _rowFilters.Children.Add(chip);
            }

            _rowFilters.IsVisible = value.Count > 0;
        }
    }

    /// <summary>평소에는 감추는 행과, 그것도 보이는 확인란의 이름 — 감춘 행이 있을 때만 확인란이 나온다.</summary>
    public (string LabelKey, Func<IReadOnlyDictionary<string, string>, bool> Hides)? Hidden { get; init; }

    /// <summary>줄에서 이것만 따로 복사할 값(MAC 주소·작업 번호) — 메뉴와 상세 시트에 나온다.</summary>
    public (string LabelKey, Func<IReadOnlyDictionary<string, string>, string> Of)? CopyPart { get; init; }

    /// <summary>서버에 있는 전체 개수 — 일부만 읽은 목록이면 상태 줄에 함께 보인다.</summary>
    public int? Total { get; set; }

    /// <summary>찾기 칸과 별개로 보일 행을 좁힌다(칩이나 옆 목록에서 고른 것만).</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? Narrow
    {
        get;
        set
        {
            field = value;
            ApplyFilter(Selected);
        }
    }

    /// <summary>표의 단추 위에 둘 것(조건 고르기 등).</summary>
    public Control Above
    {
        init => _top.Children.Insert(0, value);
    }

    /// <summary>상태 글 뒤에 둘 것(더 보기 단추 등).</summary>
    public Control? Footer
    {
        get => _footer.Content as Control;
        set => _footer.Content = value;
    }

    private TableRow? Selected => _grid?.SelectedItem as TableRow;

    private string Query => _filter.Text?.Trim() ?? string.Empty;

    private bool CanOpen(TableRow row) => _open is not null && (OpenableIf?.Invoke(row.Source) ?? true);

    private bool CanActivate(TableRow row) => CanOpen(row) || _default is not null && Allows(_default, row);

    private static bool Applies(TableAction action, TableRow row) => action.AppliesTo?.Invoke(row.Source) ?? true;

    /// <summary>그 행에 맞는 작업 이름.</summary>
    private static string LabelOf(TableAction action, TableRow? row) =>
        L.T((row is null ? null : action.LabelFor?.Invoke(row.Source)) ?? action.LabelKey);

    private static bool Allows(TableAction action, TableRow row) => Applies(action, row) && LackOf([action], row) is null;

    /// <summary>모자란 권한이 있어 할 수 없으면 그 까닭 — 이름은 한 번씩만.</summary>
    private static string? LackOf(IEnumerable<TableAction> actions, TableRow? row)
    {
        var names = actions.Select(action => action.Lacks?.Invoke(row?.Source)).OfType<string>()
            .SelectMany(lacking => lacking.Split(", ")).Distinct().ToList();
        return names.Count > 0 ? L.T("Rs_NeedsPrivilege", string.Join(", ", names)) : null;
    }

    /// <summary>할 수 없는 까닭 — 꺼진 단추의 툴팁.</summary>
    private string? WhyBlocked(params TableAction[] actions) => Lines(BlockedNow(actions).Prepend(LackOf(actions, Selected)));

    /// <summary>권한은 있어도 지금, 또는 고른 행에 할 수 없는 까닭.</summary>
    private IEnumerable<string?> BlockedNow(IEnumerable<TableAction> actions) => actions
        .Where(action => action.BlockedKey is not null && (action.Enabled?.Invoke() == false || Selected is { } row && !Applies(action, row)))
        .Select(action => L.T(action.BlockedKey!));

    private static string? Lines(IEnumerable<string?> parts)
    {
        var lines = parts.OfType<string>().Distinct().ToList();
        return lines.Count > 0 ? string.Join('\n', lines) : null;
    }

    /// <summary>지금, 고른 행으로 이 작업을 할 수 있는지.</summary>
    private bool CanRun(TableAction action) =>
        action.Enabled?.Invoke() != false && LackOf([action], Selected) is null
                                          && (!action.NeedsSelection || Selected is { } row && Applies(action, row));

    /// <summary>다른 화면 안에 넣을 때 바깥 여백을 없앤다.</summary>
    public TableTab Embedded()
    {
        _root.Margin = new Thickness(0);
        return this;
    }

    private static Geometry? Icon(string key)
    {
        return Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) == true
            ? value as Geometry
            : null;
    }

    private static IBrush? Brush(string key)
    {
        return Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) == true
            ? value as IBrush
            : null;
    }

    // ------------------------------------------------------------ 위 줄

    /// <summary>PC: [작업 단추 · 새로고침 · 필터] 설명(좁으면 아래로) / 휴대폰: 작업 단추, 필터(한 줄 전체), 설명을 아래로.</summary>
    private Control TopBar()
    {
        _hint.Text = _about;
        _hint.IsVisible = _about.Length > 0;
        if (!PlatformInfo.IsDesktop) // 새로고침은 목록을 당겨서
        {
            _actionPanel.IsVisible = _actionPanel.Children.Count > 0;
            _actionPanel.Margin = new Thickness(0, 0, 0, 4); // 단추의 여백까지 8 — 설명이 단추에 붙어 보이지 않게
            return new StackPanel { Margin = new Thickness(0, 0, 0, 4), Children = { _actionPanel, _filter, _hint } };
        }

        var refresh = IconButton(null, "IconRefresh");
        ToolTip.SetTip(refresh, L.T("MainWindow_03"));
        refresh.Padding = new Thickness(8, 6);
        refresh.Click += async (_, _) => await ReloadAsync();
        _actionPanel.Children.AddRange([refresh, _filter]);
        return new HintBar(_actionPanel, _hint) { Margin = new Thickness(0, 0, 0, 6) };
    }

    /// <summary>눕힌 휴대폰에서는 단추와 안내를 목록 안으로 옮겨 함께 민다.</summary>
    private void Lay(ListBox list, bool low)
    {
        _isLow = low;
        ShowStatus();
        // 목록은 Tab 이 한 번만 멈춘다 — 단추가 그 안에 있는 동안은 하나씩 지난다
        KeyboardNavigation.SetTabNavigation(list, low ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.Once);
        if (low)
        {
            _root.Children.Remove(_top);
            var header = new StackPanel { Children = { _top } };
            // 목록이 화살표를 받으면 첫 줄이 골라져 열린다
            header.KeyDown += (_, e) => e.Handled |= e.Key.ToNavigationDirection()?.IsDirectional() == true;
            LowScreen.SetHeader(list, header);
        }
        else
        {
            ((Panel)_top.Parent!).Children.Clear();
            LowScreen.SetHeader(list, null);
            _root.Children.Insert(0, _top);
        }
    }

    private TextBox FilterBox()
    {
        var clear = new Button
        {
            Classes = { "icon" }, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 4), MinHeight = PlatformInfo.IsTouch ? 44 : 0, IsVisible = false,
            Margin = new Thickness(0, PlatformInfo.IsTouch ? -1 : 0), // 테두리까지 덮는다 — 나올 때 칸이 커지지 않게
            Focusable = false, [InputMethod.IsInputMethodEnabledProperty] = false
        };
        IconAssist.SetIcon(clear, Icon("IconX"));
        ToolTip.SetTip(clear, L.T("Tables_ClearText"));
        AutomationProperties.SetName(clear, L.T("Tables_ClearText"));
        var box = new TextBox
        {
            Margin = PlatformInfo.IsDesktop ? new Thickness(0, 0, 8, 4) : new Thickness(0, 2, 0, 6),
            VerticalAlignment = VerticalAlignment.Center, IsVisible = _filterable,
            IsTabStop = !PlatformInfo.IsTouch, // 화면을 열 때 첫 칸으로 초점이 가며 화면 키보드가 뜨지 않게
            PlaceholderText = L.T("TableTab_Filter"), InnerRightContent = clear,
            [TextInputOptions.ContentTypeProperty] = TextInputContentType.Search,
            InnerLeftContent = new Avalonia.Controls.Shapes.Path
            {
                Classes = { "icon" }, [!WidthProperty] = TextScale.Size(16), [!HeightProperty] = TextScale.Size(16), Margin = new Thickness(10, 0, 4, 0), Opacity = 0.7,
                Data = Icon("IconSearch")
            }
        }.WidthOnPc(220);
        // 적던 중이면 이어서 적게, 적지 않을 때는 칸이 포커스를 받아 화면 키보드가 뜨지 않게
        if (PlatformInfo.IsTouch) clear.Bind(FocusableProperty, box.GetObservable(IsKeyboardFocusWithinProperty, typing => !typing));
        clear.Click += (_, _) => box.Text = string.Empty;
        box.TextChanged += (_, _) =>
        {
            clear.IsVisible = Query.Length > 0;
            _result = null;
            ApplyFilter(Selected);
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Query.Length == 0) return;

            box.Text = string.Empty;
            e.Handled = true;
        };
        return box;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled) e.Handled = OnShortcut(e);
    }

    public bool OnShortcut(KeyEventArgs e)
    {
        if (e.Key == Key.F5) _ = ReloadAsync();
        else if (IShortcutTarget.IsFind(e) && _filter.IsVisible) FocusFilter();
        else return false;

        return true;
    }

    internal void FocusFilter() => _filter.Focus();

    private static Button IconButton(string? label, string iconKey)
    {
        var button = new Button
            { Content = label, Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Top, [TextBlock.TextWrappingProperty] = TextWrapping.Wrap };
        IconAssist.SetIcon(button, Icon(iconKey));
        if (label is not null)
        {
            ToolTip.SetTip(button, label);
            CompactButton.Apply(button, label); // 좁은 화면: 아이콘만, 길게 누르면 이름
        }

        return button;
    }

    /// <summary>글자만 있는 작은 단추(상태 줄 옆).</summary>
    private static Button Link(string key)
    {
        return new Button { Content = L.T(key), Classes = { "link" }, IsVisible = false };
    }

    private void AddActions(IReadOnlyList<TableAction> requested)
    {
        // 되돌리기 어려운 작업은 맨 뒤로
        var actions = CollapseOverflow(requested.OrderBy(action => action.IsDanger).ToList());
        var menus = actions.Where(action => action.MenuKey is not null)
            .GroupBy(action => action.MenuKey!)
            .Where(group => group.Count() > 1)
            .ToDictionary(group => group.Key, group => group.ToList());
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in actions)
        {
            if (action.MenuKey is { } key && menus.TryGetValue(key, out var items))
            {
                if (placed.Add(key)) AddMenuButton(key, items);
                continue;
            }

            var label = L.T(action.LabelKey);
            var button = IconButton(action.IconOnly ? null : label, action.IconKey);
            ToolTip.SetTip(button, label);
            ToolTip.SetShowOnDisabled(button, true); // 꺼진 까닭
            if (action.IconOnly) button.Padding = new Thickness(8, 6);
            if (action.IsDanger) ActionBar.MarkDanger(button, _actionPanel.Children.LastOrDefault());
            button.Click += async (_, _) => await RunActionAsync(action, Selected);
            _actionPanel.Children.Add(button);
            _actions.Add((button, [action], label));
        }
    }

    private static IReadOnlyList<TableAction> CollapseOverflow(IReadOnlyList<TableAction> actions)
    {
        // 휴대폰: 글자 단추는 둘까지, 넘치면 첫 단추(보통 추가)와 "더 보기" 메뉴 — 아이콘만 남은 단추가 줄지어
        // 무엇인지 알 수 없게 되지 않도록
        var (maxLoose, keep) = PlatformInfo.IsDesktop ? (MaxLooseActions, KeepVisibleActions) : (2, 1);
        var loose = actions.Where(action => action.MenuKey is null && !action.IconOnly).ToList();
        if (loose.Count <= maxLoose) return actions;

        // PC 에서 [삭제]는 메뉴에 넣지 않는다
        var delete = PlatformInfo.IsDesktop ? loose.Find(action => action.IsDanger) : null;
        var overflow = loose.Where(action => action != delete).Skip(delete is null ? keep : keep - 1)
            .ToHashSet(ReferenceEqualityComparer.Instance);
        return actions.Select(action => overflow.Contains(action) ? action with { MenuKey = AutoMoreMenu } : action)
            .ToList();
    }

    /// <summary>같은 MenuKey 작업을 드롭다운 버튼 하나에(아이콘 + 이름 + ▾).</summary>
    private void AddMenuButton(string menuKey, IReadOnlyList<TableAction> items)
    {
        var label = L.T(menuKey);
        var button = IconButton(label, items.FirstOrDefault(item => item.MenuIconKey is not null)?.MenuIconKey ?? "IconMore");
        IconAssist.SetDropdown(button, true);
        var menu = new MenuFlyout();
        AddItems(menu, items);
        menu.Opening += (_, _) => UpdateItems(menu);
        ToolTip.SetShowOnDisabled(button, true);
        button.Flyout = menu;
        _actionPanel.Children.Add(button);
        _actions.Add((button, items, $"{label}: {string.Join(", ", items.Select(item => L.T(item.LabelKey)))}"));
    }

    private void UpdateItems(MenuFlyout menu)
    {
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Tag is not TableAction action) continue;

            var (label, why) = (LabelOf(action, Selected), WhyBlocked(action));
            item.Header = PlatformInfo.IsTouch && why is not null ? $"{label}\n{why}" : label;
            item.IsEnabled = CanRun(action);
            ToolTip.SetTip(item, why);
            AutomationProperties.SetName(item, label); // 까닭이 이름을 대신하지 않게
        }
    }

    /// <summary>작업들을 메뉴에 — 되돌리기 어려운 것은 구분선 아래 빨간 글자로.</summary>
    private void AddItems(MenuFlyout menu, IEnumerable<TableAction> actions)
    {
        foreach (var group in actions.GroupBy(action => action.IsDanger).OrderBy(group => group.Key))
        {
            if (menu.Items.Count > 0 && group.Key) menu.Items.Add(new Separator());
            foreach (var action in group)
            {
                var item = new MenuItem { Header = LabelOf(action, Selected), Icon = MenuIcon(action.IconKey), Tag = action };
                if (action.IsDanger) item.Classes.Add("danger");
                ToolTip.SetShowOnDisabled(item, true);
                item.Click += async (_, _) => await RunActionAsync(action, Selected);
                menu.Items.Add(item);
            }
        }
    }

    private static Avalonia.Controls.Shapes.Path? MenuIcon(string key)
    {
        return Icon(key) is { } icon
            ? new Avalonia.Controls.Shapes.Path { Data = icon, Classes = { "icon" }, [!WidthProperty] = TextScale.Size(14), [!HeightProperty] = TextScale.Size(14) }
            : null;
    }

    private void UpdateActionState()
    {
        _banner.IsEnabled = !_running;
        foreach (var (button, actions, tip) in _actions)
        {
            var canRun = actions.Any(CanRun);
            button.IsEnabled = !_running && canRun;
            var label = tip;
            if (actions is [var action])
            {
                label = LabelOf(action, Selected);
                if (!action.IconOnly) CompactButton.SetLabel(button, label);
            }

            ToolTip.SetTip(button, canRun ? label : WhyBlocked([.. actions]) ?? label);
            AutomationProperties.SetName(button, label); // 까닭이 이름을 대신하지 않게
        }

        ShowLacking();
    }

    /// <summary>
    ///     손가락으로는 꺼진 단추의 툴팁을 볼 수 없어 글로 보인다 — 안내에 붙은 단추도. 고른 행의 까닭은 표 아래에 — 위에 두면
    ///     표가 밀려 두 번 누를 때 옆 행이 눌린다.
    /// </summary>
    private void ShowLacking()
    {
        if (!PlatformInfo.IsTouch) return;

        var blocked = _actions.Where(entry => !entry.Actions.Any(CanRun)).SelectMany(entry => entry.Actions).ToList();
        _lacking.Text = LackOf(blocked.Concat(Supported(_shownBanner?.Actions ?? [])), null);
        _lacking.IsVisible = _lacking.Text is not null;

        var lacking = LackOf(blocked, Selected);
        _ = ShowBlockedAsync(Lines(BlockedNow(blocked).Prepend(lacking == LackOf(blocked, null) ? null : lacking)));
    }

    /// <summary>고른 행의 까닭 — 두 번째 두드림이 지난 뒤에 바꾼다. 그 전에 표가 줄면 누른 맨 아래 행이 까닭에 가려 열리지 않는다.</summary>
    private async Task ShowBlockedAsync(string? reason)
    {
        var pick = ++_picks;
        await Task.Delay(500);
        if (pick != _picks || reason == _blocked.Text) return;

        // 표가 줄어도 고른 행은 보이게 — 다른 곳을 보고 있었으면 그대로 둔다
        var picked = _grid?.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(row => row is { IsSelected: true, IsVisible: true });
        _blocked.Text = reason;
        _blocked.IsVisible = reason is not null;
        if (picked is null) return;

        _grid!.UpdateLayout();
        _grid.ScrollIntoView(picked.DataContext, null);
    }

    // ------------------------------------------------------------ 읽기 · 거르기

    /// <summary>다시 불러온다. 성공하면 true.</summary>
    public async Task<bool> ReloadAsync()
    {
        _asked = true;
        _result = null;
        await _refresher.RefreshNowAsync();
        return _error is null;
    }

    /// <summary>저절로 하는 새로 고침을 지금 — 마지막 작업의 결과는 남고, 작업 중이거나 창이 떠 있으면 쉰다.</summary>
    public Task RefreshAsync() => _refresher.RefreshNowAsync();

    /// <summary>상태 줄에 잠깐 보일 말(창에 필요한 목록을 불러오는 중 등). null 이면 지운다.</summary>
    public void Say(string? text)
    {
        _result = text is null ? null : (text, StatusLevel.Neutral);
        ShowStatus();
    }

    private async Task LoadAsync()
    {
        // 저절로 하는 새로 고침은 작업 중이거나 대화상자·시트가 떠 있으면 쉰다
        if (!_asked && (_running || AppServices.Dialogs.IsDialogOpen || AppServices.Dialogs.IsSheetOpen)) return;

        _reading = _asked || _readAt is null;
        _asked = false;
        ShowStatus();
        try
        {
            Show((await _load()).Select(row => new TableRow(row, _columns)).ToList());
            _error = null;
            _readAt = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            _error = ex is ProxmoxApiException { StatusCode: 403 }
                ? L.T("Tables_NoPermission", ex.Message)
                : L.T("MainViewModel_M07", ErrorText.Describe(ex));
        }

        _reading = false;
        ShowStatus();
        UpdateActionState();
        if (Banner is not null) await ShowBannerAsync(Banner);
    }

    private async Task ShowBannerAsync(Func<Task<TableBanner?>> read)
    {
        TableBanner? banner = null;
        try
        {
            banner = await read();
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[표] 안내를 읽지 못함: {ex.Message}"); // 목록은 그대로 쓸 수 있다
        }

        var isSame = Look(banner) == Look(_shownBanner);
        _shownBanner = banner; // 작업은 늘 새로 읽은 것으로 한다 — 그때의 변경 내용을 담고 있기도 하다
        if (isSame) return; // 단추를 다시 만들면 누르던 것과 초점이 끊긴다

        _banner.IsError = banner?.IsError == true;
        _banner.IsInfo = banner?.IsInfo == true;
        _banner.Buttons = Supported(banner?.Actions ?? []).Select(BannerButton).ToList();
        _banner.Text = banner?.Text;
        ShowLacking();

        static string Look(TableBanner? banner) => banner is null ? "" : string.Join('\n', [$"{banner.IsError}", banner.Text, ..banner.Actions.Select(a => a.LabelKey)]);
    }

    /// <summary>이 서버가 할 수 있는 작업만.</summary>
    private static List<TableAction> Supported(IEnumerable<TableAction> actions)
    {
        return actions.Where(a => a.Requires is not { IsAvailable: false }).ToList();
    }

    private Button BannerButton(TableAction action)
    {
        var button = new Button { Content = L.T(action.LabelKey), Margin = new Thickness(0, 0, 8, 0) };
        IconAssist.SetIcon(button, Icon(action.IconKey));
        if (action.IsDanger) button.Classes.Add("danger");
        button.DisableWithout(action.Lacks?.Invoke(null));
        button.Click += async (_, _) =>
        {
            if (_shownBanner?.Actions.FirstOrDefault(a => a.LabelKey == action.LabelKey) is { } latest) await RunActionAsync(latest, null);
        };
        return button;
    }

    private void Show(IReadOnlyList<TableRow> rows)
    {
        // 그대로인 행은 전의 것을 쓴다 — 바뀐 것이 없으면 화면도 그대로 둔다
        var known = _rows.GroupBy(row => ContentOf(row)).ToDictionary(same => same.Key, same => new Queue<TableRow>(same));
        var fresh = rows.Select(row => known.TryGetValue(ContentOf(row), out var same) && same.TryDequeue(out var old)
            ? old
            : row).ToList();
        if (fresh.SequenceEqual(_rows))
        {
            if (_fitted.Length == 0) FitColumns(); // 처음부터 빈 목록도 머리글은 다 보이게
            return;
        }

        var selected = Selected is { } old ? FindAgain(old, fresh) : null;
        _rows.Clear();
        _rows.AddRange(fresh);
        _owners.Clear();
        if (Nested is var (name, parent))
            foreach (var row in _rows)
                if (_rows.Find(other => other.Source[name] == row.Source.GetValueOrDefault(parent)) is { } owner) _owners[row] = owner;
        FitColumns();
        _filter.IsVisible = _filterable || _rows.Count > FilterOverRows || Query.Length > 0;
        if (Hidden is { } hidden)
        {
            _showHidden.Content = L.T(hidden.LabelKey);
            _showHidden.IsVisible = _rows.Any(row => hidden.Hides(row.Source));
        }

        ApplyFilter(selected);
    }

    /// <summary>행의 모든 값 — 서버가 주는 필드 순서는 그때그때 다르다.</summary>
    private static string ContentOf(TableRow row, params string[] except)
    {
        return string.Join('\n', row.Source.Where(field => !except.Contains(field.Key))
            .OrderBy(field => field.Key, StringComparer.Ordinal).Select(field => $"{field.Key}={field.Value}"));
    }

    /// <summary>
    ///     새로 읽은 목록에서 고른 항목을 찾는다 — 자리(pos)만 바뀌었거나, 누르는 칸만 바뀌었거나, 이름·ID 가 같은 것.
    ///     전에도 지금도 하나뿐일 때만 찾은 것으로 본다(다른 항목이 골라진 채 남아 지워지지 않게).
    /// </summary>
    private TableRow? FindAgain(TableRow old, IReadOnlyList<TableRow> rows)
    {
        return Only(row => ContentOf(row, "pos", "digest")) ??
               Only(row => ContentOf(row, [.. _columns.Where(c => c.Press is not null).Select(c => c.Key), "digest"])) ??
               Only(row => string.Join('\n', new[] { _columns[_titleColumn].Key, "node", "id", "upid", "volid" }
                   .Select(key => row.Source.GetValueOrDefault(key))));

        TableRow? Only(Func<TableRow, string> identity)
        {
            var wanted = identity(old);
            var found = rows.Where(row => identity(row) == wanted).ToList();
            return found.Count == 1 && _rows.Count(row => identity(row) == wanted) == 1 ? found[0] : null;
        }
    }

    private void ApplyFilter(TableRow? selected)
    {
        if (_grid is null)
        {
            CollectionSync.Arrange(_cards, _rows.Where(Matches).ToList());
        }
        else
        {
            _arranging = true;
            try
            {
                _view!.Refresh();
                _grid.SelectedItem = selected is not null && Matches(selected) ? selected : null; // 두면 첫 행이 골라진다
            }
            finally
            {
                _arranging = false;
            }

            UpdateActionState();
        }

        ShowStatus();
    }

    private bool Matches(TableRow row)
    {
        if (Narrow?.Invoke(row.Source) == false || (_showHidden.IsChecked != true && Hidden?.Hides(row.Source) == true)) return false;

        return Query.Length == 0 || Enumerable.Range(0, _columns.Count).Any(i =>
            i == _statusColumn ? Has(StatusOf(row)?.Text) || Has(RawOf(row, _columns[i]))
            : !TableFormats.IsCheck(_columns[i].Format) && (Has(row[_columns[i].Key]) || Has(NoteOf(row, _columns[i])))
              || _grid is null && Has(_columns[i].MobileText?.Invoke(row.Source)));

        bool Has(string? text) => text?.Contains(Query, StringComparison.OrdinalIgnoreCase) == true;
    }

    private void ShowStatus()
    {
        var doing = _running && _task is { IsRunning: true } task
            ? L.T("Tables_Doing", TaskTypes.Describe(task), Format.Duration(DateTime.UtcNow - task.StartTimeUtc))
            : null;
        ShowProgress();

        var shown = _view?.Count ?? _cards.Count;
        _notice.IsVisible = shown == 0 && !_reading;
        _empty.Text = _error ?? L.T(_rows.Count == 0 ? "TableTab_Empty" : "Tables_NoMatch");
        _empty.Foreground = Brush(_error is null ? "BrushDim" : "BrushErr");
        _retryEmpty.IsVisible = _error is not null;

        var count = shown < _rows.Count ? L.T("TableTab_FilteredCount", shown, _rows.Count)
            : Total > _rows.Count ? L.T("Tables_CountOfTotal", _rows.Count, Total)
            : L.T("TableTab_Count", _rows.Count);
        var problem = shown > 0 ? _error : null; // 빈 목록이면 가운데에 보인다
        var (text, level) = doing is not null ? (doing, StatusLevel.Neutral)
            : problem is not null ? (_result is { } done ? $"{done.Text}\n{problem}" : problem, StatusLevel.Error)
            : _result ?? (shown == 0 ? string.Empty : count, StatusLevel.Neutral);
        _status.Show(text, level);
        _status.IsVisible = !_isLow || text != count; // 눕힌 휴대폰은 낮다 — 개수는 감춰 목록과 찾기 칸에 자리를 준다
        _retry.IsVisible = problem is not null && doing is null;
        _log.IsVisible = _task is not null && (doing is not null || _result is not null);
    }

    /// <summary>작업이 도는 동안 그 줄에 진행 막대를 — 줄이 없거나 보이지 않으면 목록 위에.</summary>
    private void ShowProgress()
    {
        // 묻는 창이나 입력 창이 떠 있는 동안은 아직 하지 않은 것이다
        var working = _running && !AppServices.Dialogs.IsDialogOpen && !AppServices.Dialogs.IsSheetOpen;
        var line = working && _worked is not null
            ? _body.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(line => line is DataGridRow or ListBoxItem && line.DataContext == _worked && line.IsEffectivelyVisible)
            : null;
        var end = line?.TranslatePoint(new Point(0, line.Bounds.Height), _body) ?? default;
        _rowBar.IsVisible = end.Y >= RowBarHeight && end.Y <= _body.Bounds.Height;
        if (_rowBar.IsVisible) _rowBar.Margin = new Thickness(end.X, end.Y - RowBarHeight, end.X, 0);
        _loading.IsVisible = _reading || working && !_rowBar.IsVisible;
    }

    // ------------------------------------------------------------ 열기 · 작업

    /// <summary>두 번 누르기·Enter(휴대폰은 바로 여는 목록의 카드 누르기).</summary>
    private void Activate(TableRow row)
    {
        if (CanOpen(row)) Open(row);
        else if (CanActivate(row)) _ = RunActionAsync(_default!, row);
    }

    private void Open(TableRow row)
    {
        if (_running) return;

        _readAt = null; // 열었던 화면에서 바꾼 것이 돌아왔을 때 보이게
        try
        {
            _open!(row.Source, this);
        }
        catch (Exception ex)
        {
            ShowResult(L.T("TableTab_ActionFailed", ErrorText.Describe(ex)), StatusLevel.Error);
        }
    }

    private async Task RunActionAsync(TableAction action, TableRow? row)
    {
        if (_running) return;

        if (action.NeedsSelection && row is null)
        {
            ShowResult(L.T("TableTab_SelectRow"), StatusLevel.Warning);
            return;
        }

        (string Text, StatusLevel Level)? result = null;
        _readAt = null;
        _task = null;
        _worked = action.NeedsSelection ? row : null;
        SetRunning(true);
        TaskTracker.Following = OnTaskStarted;
        try
        {
            if (await ActionRunner.RunAsync(action, row?.Source, this) is { } done)
                result = (done, _task is null ? StatusLevel.Good : LevelOf(_task));
        }
        catch (ProxmoxApiException ex) when (ex.IsDigestMismatch)
        {
            result = (L.T("Digest_Changed"), StatusLevel.Warning); // 아래에서 최신 내용을 다시 읽는다
        }
        catch (Exception ex)
        {
            // 누군가 멈춘 작업은 실패가 아니다
            result = _task is { IsRunning: false } stopped && LevelOf(stopped) == StatusLevel.Neutral
                ? (StatusNames.Task(stopped.Status), StatusLevel.Neutral)
                : (L.T("TableTab_ActionFailed", ErrorText.Describe(ex)), StatusLevel.Error);
        }

        SetRunning(false);
        if (result is not { } outcome) return;

        await ReloadAsync(); // 실패해도 일부는 바뀌었을 수 있다
        ShowResult(outcome.Text, outcome.Level);
        Changed?.Invoke();
    }

    /// <summary>시작만 한 작업은 잘된 것으로 본다 — 끝난 결과는 따로 알린다.</summary>
    private static StatusLevel LevelOf(PveTask task)
    {
        return task.IsRunning ? StatusLevel.Good : StatusNames.TaskLevel(task.Status);
    }

    private void OnTaskStarted(PveTask task)
    {
        if (!_running) return;

        _task = task;
        _clock.Start();
        ShowStatus();
    }

    private void ShowResult(string text, StatusLevel level)
    {
        _result = (text, level);
        ShowStatus();
    }

    private void SetRunning(bool running)
    {
        _running = running;
        if (running) AppServices.Dialogs.PropertyChanged += OnDialogChanged;
        else AppServices.Dialogs.PropertyChanged -= OnDialogChanged;
        if (!running) _clock.Stop();
        UpdateActionState();
        ShowStatus();
    }

    private void OnDialogChanged(object? sender, PropertyChangedEventArgs e) => ShowProgress();
}
