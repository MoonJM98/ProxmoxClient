using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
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

    /// <summary>다시 보일 때 이보다 오래된 목록은 새로 읽는다.</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);

    private readonly List<(Button Button, TableAction? Action)> _actions = [];
    private readonly IReadOnlyList<TableColumn> _columns;
    private readonly Func<Task<IReadOnlyList<IReadOnlyDictionary<string, string>>>> _load;
    private readonly Action<IReadOnlyDictionary<string, string>, Control?>? _open;
    private readonly bool _filterable;
    private readonly PeriodicRefresher _refresher;
    private readonly TextBox _filter;
    private readonly WrapPanel _actionPanel = new();
    private readonly ProgressBar _loading = new()
        { IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Top, IsVisible = false };
    private readonly TextBlock _empty = new()
    {
        Foreground = Brush("BrushDim"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(24), IsVisible = false
    };
    private readonly TextBlock _status = new() { Classes = { "DialogStatus" } };
    private readonly ContentControl _footer = new();
    private readonly Grid _root;

    /// <summary>고른 행에 하는 작업 — 휴대폰은 상세 시트에, PC 는 오른쪽 클릭 메뉴에도 나온다.</summary>
    private readonly List<TableAction> _rowActions;

    /// <summary>행을 여는 화면이 따로 없을 때 두 번 누르면 할 작업.</summary>
    private readonly TableAction? _default;
    private readonly List<TableRow> _rows = [];
    private bool _running; // 작업 실행 중
    private bool _asked; // 다음 읽기는 사용자가 시킨 것
    private long? _readAt; // 없으면 다시 보일 때 새로 읽는다
    private string? _error;
    private string? _result; // 마지막 작업의 결과 문구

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
        _refresher = new PeriodicRefresher(refreshEvery ?? StaleAfter, LoadAsync);
        (_titleColumn, _statusColumn) = PickTitleAndStatus(columns);
        _summaryColumns = PickSummary(columns, _titleColumn, _statusColumn);
        _columns = columns.Select((column, i) => WithStateNames(column, i == _statusColumn)).ToList();

        var available = (actions ?? []).Where(a => a.Requires is not { IsAvailable: false }).ToList();
        _rowActions = available.Where(a => a.NeedsSelection).ToList();
        if (open is null)
            _default = _rowActions.Find(a => a.IsDefault) ?? _rowActions.Find(a => a.LabelKey == "Action_Edit");
        // 휴대폰은 항목에 하는 작업이 상세 시트에 있으므로 위에는 고르지 않고 하는 작업만 둔다
        AddActions(PlatformInfo.IsDesktop ? available : available.Where(a => !a.NeedsSelection).ToList());
        // 여는 것 말고 할 작업이 없으면(검색 결과 등) 누르면 바로 연다
        TapOpens = open is not null && _rowActions.Count == 0;

        _filter = FilterBox();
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

        var body = new Panel { Children = { list, _empty, _loading } };
        DockPanel.SetDock(_footer, Dock.Right);
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { _footer, _status } };
        Grid.SetRow(body, 1);
        Grid.SetRow(bottom, 2);
        Content = _root = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"),
            Margin = PlatformInfo.IsDesktop ? new Thickness(20, 16) : new Thickness(12),
            Children = { TopBar(hintKey), body, bottom }
        };
        UpdateActionState();

        AttachedToVisualTree += (_, _) =>
        {
            if (refreshEvery is not null) _refresher.Start();
            if (_readAt is not { } at || Environment.TickCount64 - at > (refreshEvery ?? StaleAfter).TotalMilliseconds)
                _ = ReloadAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher.Stop();
    }

    /// <summary>
    ///     휴대폰: 카드를 누르면 상세 시트 대신 바로 연다(설정 목록처럼 여는 것이 곧 편집인 경우).
    ///     상세 시트(모든 값·다른 작업)는 길게 눌러 연다.
    /// </summary>
    public bool TapOpens { get; set; }

    /// <summary>이 항목을 열 수 있는지(파일 목록의 파일처럼 못 여는 항목은 누르면 상세 시트).</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? OpenableIf { get; set; }

    /// <summary>서버에 있는 전체 개수 — 일부만 읽은 목록이면 상태 줄에 함께 보인다.</summary>
    public int? Total { get; set; }

    /// <summary>상태 줄 오른쪽에 둘 것(더 보기 단추 등).</summary>
    public Control? Footer
    {
        get => _footer.Content as Control;
        set => _footer.Content = value;
    }

    private TableRow? Selected => _grid?.SelectedItem as TableRow;

    private string Query => _filter.Text?.Trim() ?? string.Empty;

    private bool CanOpen(TableRow row) => _open is not null && (OpenableIf?.Invoke(row.Source) ?? true);

    private bool CanActivate(TableRow row) => CanOpen(row) || _default is not null && Applies(_default, row);

    private static bool Applies(TableAction action, TableRow row) => action.AppliesTo?.Invoke(row.Source) ?? true;

    /// <summary>고른 행으로 이 작업을 할 수 있는지(고르지 않아도 되는 작업은 늘).</summary>
    private bool CanRun(TableAction action) => !action.NeedsSelection || Selected is { } row && Applies(action, row);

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

    /// <summary>PC: [작업 단추 · 새로고침 · 필터] 설명 / 휴대폰: 작업 단추, 필터(한 줄 전체), 설명을 아래로.</summary>
    private Control TopBar(string hintKey)
    {
        var hint = new TextBlock
        {
            // 휴대폰용 설명이 따로 있으면 그것(누르기·길게 누르기 안내)
            Text = L.T(!PlatformInfo.IsDesktop && L.Has(hintKey + "_Mobile") ? hintKey + "_Mobile" : hintKey),
            Foreground = Brush("BrushDim"), TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 4), IsVisible = L.Has(hintKey)
        };
        if (!PlatformInfo.IsDesktop) // 새로고침은 목록을 당겨서
        {
            _actionPanel.IsVisible = _actionPanel.Children.Count > 0;
            return new StackPanel { Margin = new Thickness(0, 0, 0, 4), Children = { _actionPanel, _filter, hint } };
        }

        var refresh = IconButton(null, "IconRefresh");
        ToolTip.SetTip(refresh, L.T("MainWindow_03"));
        refresh.Padding = new Thickness(8, 6);
        refresh.Click += async (_, _) => await ReloadAsync();
        var left = new WrapPanel { Children = { _actionPanel, refresh, _filter } };
        DockPanel.SetDock(left, Dock.Left);
        return new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { left, hint } };
    }

    private TextBox FilterBox()
    {
        var clear = new Button
        {
            Classes = { "icon" }, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 4), MinHeight = PlatformInfo.IsTouch ? 40 : 0, IsVisible = false
        };
        IconAssist.SetIcon(clear, Icon("IconX"));
        ToolTip.SetTip(clear, L.T("Tables_ClearText"));
        AutomationProperties.SetName(clear, L.T("Tables_ClearText"));
        var box = new TextBox
        {
            Width = PlatformInfo.IsDesktop ? 220 : double.NaN,
            Margin = PlatformInfo.IsDesktop ? new Thickness(8, 0, 8, 4) : new Thickness(0, 2, 0, 6),
            VerticalAlignment = VerticalAlignment.Center, IsVisible = _filterable,
            IsTabStop = !PlatformInfo.IsTouch, // 화면을 열 때 첫 칸으로 초점이 가며 화면 키보드가 뜨지 않게
            PlaceholderText = L.T("TableTab_Filter"), InnerRightContent = clear,
            InnerLeftContent = new Avalonia.Controls.Shapes.Path
            {
                Classes = { "icon" }, Width = 16, Height = 16, Margin = new Thickness(10, 0, 4, 0), Opacity = 0.7,
                Data = Icon("IconSearch")
            }
        };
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
        else if (IShortcutTarget.IsFind(e) && _filter.IsVisible) _filter.Focus();
        else return false;

        return true;
    }

    private static Button IconButton(string? label, string iconKey)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Top };
        IconAssist.SetIcon(button, Icon(iconKey));
        if (label is not null)
        {
            ToolTip.SetTip(button, label);
            CompactButton.Apply(button, label); // 좁은 화면: 아이콘만, 길게 누르면 이름
        }

        return button;
    }

    private void AddActions(IReadOnlyList<TableAction> requested)
    {
        var actions = CollapseOverflow(requested);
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
            if (action.IconOnly) button.Padding = new Thickness(8, 6);
            button.Click += async (_, _) => await RunActionAsync(action, Selected);
            _actionPanel.Children.Add(button);
            _actions.Add((button, action));
        }
    }

    private static IReadOnlyList<TableAction> CollapseOverflow(IReadOnlyList<TableAction> actions)
    {
        // 휴대폰: 글자 단추는 둘까지, 넘치면 첫 단추(보통 추가)와 "더 보기" 메뉴 — 아이콘만 남은 단추가 줄지어
        // 무엇인지 알 수 없게 되지 않도록
        var (maxLoose, keep) = PlatformInfo.IsDesktop ? (MaxLooseActions, KeepVisibleActions) : (2, 1);
        var loose = actions.Where(action => action.MenuKey is null && !action.IconOnly).ToList();
        if (loose.Count <= maxLoose) return actions;

        var overflow = loose.Skip(keep).ToHashSet(ReferenceEqualityComparer.Instance);
        return actions.Select(action => overflow.Contains(action) ? action with { MenuKey = AutoMoreMenu } : action)
            .ToList();
    }

    /// <summary>같은 MenuKey 작업을 드롭다운 버튼 하나에(아이콘 ⋯ + 이름 + ▾).</summary>
    private void AddMenuButton(string menuKey, IReadOnlyList<TableAction> items)
    {
        var label = L.T(menuKey);
        var button = IconButton(label, "IconMore");
        IconAssist.SetDropdown(button, true);
        ToolTip.SetTip(button, $"{label}: {string.Join(", ", items.Select(item => L.T(item.LabelKey)))}");
        var menu = new MenuFlyout();
        foreach (var action in items) menu.Items.Add(ActionItem(action));
        menu.Opening += (_, _) =>
        {
            for (var i = 0; i < items.Count; i++)
                ((MenuItem)menu.Items[i]!).IsEnabled = CanRun(items[i]);
        };
        button.Flyout = menu;
        _actionPanel.Children.Add(button);
        _actions.Add((button, null));
    }

    private MenuItem ActionItem(TableAction action)
    {
        var item = new MenuItem { Header = L.T(action.LabelKey), Icon = MenuIcon(action.IconKey) };
        item.Click += async (_, _) => await RunActionAsync(action, Selected);
        return item;
    }

    private static Avalonia.Controls.Shapes.Path? MenuIcon(string key)
    {
        return Icon(key) is { } icon
            ? new Avalonia.Controls.Shapes.Path { Data = icon, Classes = { "icon" }, Width = 14, Height = 14 }
            : null;
    }

    private void UpdateActionState()
    {
        foreach (var (button, action) in _actions)
            button.IsEnabled = !_running && (action is null || CanRun(action));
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

    private async Task LoadAsync()
    {
        // 저절로 하는 새로 고침은 작업 중이거나 대화상자·시트가 떠 있으면 쉰다
        if (!_asked && (_running || AppServices.Dialogs.IsDialogOpen || AppServices.Dialogs.IsSheetOpen)) return;

        _loading.IsVisible = _asked || _readAt is null;
        _asked = false;
        try
        {
            Show((await _load()).Select(row => new TableRow(row, _columns)).ToList());
            _error = null;
            _readAt = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            _error = L.T("MainViewModel_M07", ex.Message);
        }

        _loading.IsVisible = false;
        ShowStatus();
    }

    private void Show(IReadOnlyList<TableRow> rows)
    {
        // 그대로인 행은 전의 것을 쓴다 — 바뀐 것이 없으면 화면도 그대로 둔다
        var known = _rows.GroupBy(row => ContentOf(row)).ToDictionary(same => same.Key, same => new Queue<TableRow>(same));
        var fresh = rows.Select(row => known.TryGetValue(ContentOf(row), out var same) && same.TryDequeue(out var old)
            ? old
            : row).ToList();
        if (fresh.SequenceEqual(_rows)) return;

        var selected = Selected is { } old ? FindAgain(old, fresh) : null;
        _rows.Clear();
        _rows.AddRange(fresh);
        FitColumns();
        _filter.IsVisible = _filterable || _rows.Count > FilterOverRows || Query.Length > 0;
        ApplyFilter(selected);
    }

    /// <summary>행의 모든 값 — 서버가 주는 필드 순서는 그때그때 다르다.</summary>
    private static string ContentOf(TableRow row, params string[] except)
    {
        return string.Join('\n', row.Source.Where(field => !except.Contains(field.Key))
            .OrderBy(field => field.Key, StringComparer.Ordinal).Select(field => $"{field.Key}={field.Value}"));
    }

    /// <summary>
    ///     새로 읽은 목록에서 고른 항목을 찾는다 — 자리(pos)만 바뀌었거나 이름·ID 가 같은 것.
    ///     전에도 지금도 하나뿐일 때만 찾은 것으로 본다(다른 항목이 골라진 채 남아 지워지지 않게).
    /// </summary>
    private TableRow? FindAgain(TableRow old, IReadOnlyList<TableRow> rows)
    {
        return Only(row => ContentOf(row, "pos", "digest")) ??
               Only(row => string.Join('\n', new[] { _columns[_titleColumn].Key, "node", "id", "upid" }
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
            _view!.Refresh();
            _grid.SelectedItem = selected is not null && Matches(selected) ? selected : null; // 두면 첫 행이 골라진다
        }

        ShowStatus();
    }

    private bool Matches(TableRow row)
    {
        return Query.Length == 0 || Enumerable.Range(0, _columns.Count).Any(i =>
            i == _statusColumn ? Has(StatusOf(row)?.Text) || Has(RawOf(row, _columns[i]))
            : !TableFormats.IsCheck(_columns[i].Format) && Has(row[_columns[i].Key]));

        bool Has(string? text) => text?.Contains(Query, StringComparison.OrdinalIgnoreCase) == true;
    }

    private void ShowStatus()
    {
        var shown = _view?.Count ?? _cards.Count;
        _empty.IsVisible = shown == 0 && !_loading.IsVisible;
        _empty.Text = _error ?? L.T(_rows.Count == 0 ? "TableTab_Empty" : "Tables_NoMatch");

        var count = shown < _rows.Count ? L.T("TableTab_FilteredCount", shown, _rows.Count)
            : Total > _rows.Count ? L.T("Tables_CountOfTotal", _rows.Count, Total)
            : L.T("TableTab_Count", _rows.Count);
        _status.Text = _result ?? (shown == 0 ? null : _error ?? count);
        _status.Foreground = Brush(_result is not null ? "BrushWarn" : _error is not null ? "BrushErr" : "BrushDim");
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
            ShowResult(L.T("TableTab_ActionFailed", ex.Message));
        }
    }

    private async Task RunActionAsync(TableAction action, TableRow? row)
    {
        if (_running) return;

        if (action.NeedsSelection && row is null)
        {
            ShowResult(L.T("TableTab_SelectRow"));
            return;
        }

        string? result;
        _readAt = null;
        SetRunning(true);
        try
        {
            result = await ActionRunner.RunAsync(action, row?.Source, this);
        }
        catch (Exception ex)
        {
            ShowResult(L.T("TableTab_ActionFailed", ex.Message));
            return;
        }
        finally
        {
            SetRunning(false);
        }

        if (result is not null && await ReloadAsync()) ShowResult(result);
    }

    private void ShowResult(string text)
    {
        _result = text;
        ShowStatus();
    }

    private void SetRunning(bool running)
    {
        _running = running;
        UpdateActionState();
    }
}
