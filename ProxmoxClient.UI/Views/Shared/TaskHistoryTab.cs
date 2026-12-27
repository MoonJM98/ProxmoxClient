using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     작업 기록(클러스터 전체·노드 하나·게스트 하나) — 상태·유형·사용자·기간은 서버가 거르고, 최근 것부터 100개씩 더 본다.
///     클러스터는 켜진 노드마다 물어 합친다(cluster/tasks 는 최근 몇 개만 주고 거르지도 못한다).
/// </summary>
public sealed class TaskHistoryTab : UserControl
{
    private const int PageSize = 100;
    private const string TypeKey = "TaskType_";

    private static readonly (string LabelKey, string Source, bool ErrorsOnly)[] States =
    [
        ("Cluster_FilterAll", "all", false),
        ("Tables_TasksFailed", "archive", true), // 도는 작업은 아직 결과가 없다
        ("TaskStatus_Running", "active", false)
    ];

    /// <summary>기간 — 지금부터 며칠 전까지. 마지막은 날짜를 직접 고른다.</summary>
    private static readonly (string LabelKey, int? Days)[] Periods =
    [
        ("Tables_PeriodAll", null), ("Tables_PeriodDay", 1), ("Tables_PeriodWeek", 7), ("Tables_PeriodMonth", 30),
        ("Tables_PeriodPick", null)
    ];

    private readonly ServerSession _session;
    private readonly string? _node;
    private readonly PveResource? _guest;
    private readonly List<string> _types;
    private readonly WrapPanel _states = new();
    private readonly ComboBox _type;
    private readonly ComboBox _period;
    private readonly TextBox _user;
    private readonly CalendarDatePicker _from = DateBox("Tables_PeriodFrom");
    private readonly CalendarDatePicker _to = DateBox("Tables_PeriodTo");
    private readonly Panel _dates;
    private readonly Button _clear = new() { Content = L.T("Tables_ClearConditions"), IsVisible = false };
    private readonly Button _conditions = new() { Content = L.T("Tables_Conditions") };
    private readonly Button _more = new() { Content = L.T("Common_More"), IsVisible = false };
    private readonly TextBlock _missing = new()
    {
        Classes = { "DialogStatus" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), IsVisible = false
    };
    private readonly TableTab _table;
    private IReadOnlyList<PveTask> _tasks = [];
    private int _state; // 고른 상태 — 칩을 바꾼 순간에는 앞 칩도 아직 켜져 있어 칩으로 알 수 없다
    private int _count = PageSize;
    private IDisposable? _typing;

    /// <param name="node">이 노드의 작업만.</param>
    /// <param name="guest">이 게스트의 작업만 — 지금 있는 노드에서 찾는다.</param>
    public TaskHistoryTab(ServerSession session, string? node = null, PveResource? guest = null)
    {
        _session = session;
        _node = node;
        _guest = guest;
        _types = L.Keys(TypeKey).Select(key => key[TypeKey.Length..])
            .OrderBy(TaskTypes.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _type = Choice([L.T("Tables_TypeAll"), .. _types.Select(TaskTypes.Name)], 190);
        _period = Choice(Periods.Select(p => L.T(p.LabelKey)), 140);
        _user = new TextBox
        {
            VerticalAlignment = VerticalAlignment.Center, PlaceholderText = L.T("MainWindow_60")
        }.WidthOnPc(140);
        _dates = PlatformInfo.IsDesktop ? new FitWrapPanel { LineSpacing = 8 } : new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto,*") };
        _dates.IsVisible = false;
        _dates.Children.AddRange([Erasable(_from), new TextBlock { Text = "~", Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center }, Erasable(_to)]);
        Grid.SetColumn(_dates.Children[1], 1);
        Grid.SetColumn(_dates.Children[2], 2);

        TableColumn[] columns =
        [
            new() { Key = "status", HeaderKey = "MainWindow_42", Width = 110, Format = StatusText },
            new() { Key = "type", HeaderKey = "MainWindow_54", Width = 200, Mobile = MobileColumn.Title },
            new() { Key = "node", HeaderKey = "Table_Node", Width = 90, Mobile = MobileColumn.Summary },
            new() { Key = "start", HeaderKey = "MainWindow_TaskStart", Width = 150, Format = TableFormats.EpochDate, Mobile = MobileColumn.Summary },
            new() { Key = "elapsed", HeaderKey = "Tables_Elapsed", Width = 100, Format = raw => TableFormats.FormatUptime(long.Parse(raw)), Mobile = MobileColumn.Detail },
            new() { Key = "user", HeaderKey = "MainWindow_60", Width = 0, Mobile = MobileColumn.Summary }
        ];
        _table = new TableTab(LoadAsync, columns.Where(c => node is null && guest is null || c.Key != "node").ToList(), "Tables_TasksHint",
            [LogAction(), StopAction()], refreshEvery: TimeSpan.FromSeconds(10))
        {
            TapOpens = true, Footer = _more, Above = new StackPanel { Children = { Conditions(), _missing } },
            CopyPart = ("Mb_CopyTaskNumber", row => row["upid"])
        };
        DialogFooter.Track(_more);
        Content = _table;

        _type.SelectionChanged += (_, _) => Changed();
        _period.SelectionChanged += (_, _) => Changed();
        _from.SelectedDateChanged += (_, _) => Changed();
        _to.SelectedDateChanged += (_, _) => Changed();
        _user.TextChanged += (_, _) =>
        {
            _typing?.Dispose();
            _typing = DispatcherTimer.RunOnce(Changed, TimeSpan.FromMilliseconds(400));
        };
        _clear.Click += (_, _) => Clear();
        _more.Click += (_, _) =>
        {
            _count += PageSize;
            _ = _table.ReloadAsync();
        };
    }

    /// <summary>지난 24시간에 실패한 작업만 보인다(요약의 문제 목록에서 열 때).</summary>
    public void ShowFailed()
    {
        Clear();
        ((RadioButton)_states.Children[1]).IsChecked = true;
        _period.SelectedIndex = 1;
    }

    /// <summary>지금 다시 읽는다 — 하던 작업이 있거나 창이 떠 있으면 쉰다.</summary>
    public Task RefreshAsync() => _table.RefreshAsync();

    // ------------------------------------------------------------ 조건

    /// <summary>PC: 한 줄 / 휴대폰: 상태 칩과 [조건] 단추, 나머지는 펼쳐서.</summary>
    private Control Conditions()
    {
        for (var i = 0; i < States.Length; i++)
        {
            var state = i;
            var chip = new RadioButton { Content = L.T(States[i].LabelKey), Classes = { "chip" }, IsChecked = i == 0 };
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked != true) return;

                _state = state;
                Changed();
            };
            _states.Children.Add(chip);
        }

        if (PlatformInfo.IsDesktop)
            return new FitWrapPanel
            {
                ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 0, 0, 12),
                Children = { _states, _type, _user, _period, _dates, _clear }
            };

        var fields = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 0, 0, 8), IsVisible = false,
            Children = { _type, _user, _period, _dates, _clear }
        };
        IconAssist.SetDropdown(_conditions, true);
        _conditions.Click += (_, _) => fields.IsVisible = !fields.IsVisible;
        DockPanel.SetDock(_conditions, Dock.Right);
        return new StackPanel
        {
            Children = { new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { _conditions, _states } }, fields }
        };
    }

    private static ComboBox Choice(IEnumerable<string> names, int width)
    {
        return new ComboBox
        {
            ItemsSource = names.ToList(), SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center
        }.WidthOnPc(width);
    }

    /// <summary>날짜 칸을 놓는다 — 손가락 화면은 글을 지울 수 없으니, 고른 뒤에는 화살표 자리에 ×를 둔다.</summary>
    internal static Control Erasable(CalendarDatePicker box)
    {
        if (!PlatformInfo.IsTouch) return box.WidthOnPc(140);

        var erase = new Button
        {
            Classes = { "icon" }, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(10, 4),
            Margin = new Thickness(0, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch,
            IsVisible = false, [AutomationProperties.NameProperty] = L.T("Tables_ClearDate")
        };
        IconAssist.SetIcon(erase, RowDetailSheet.Icon("IconX"));
        erase.Click += (_, _) => box.SelectedDate = null;
        box.SelectedDateChanged += (_, _) =>
        {
            erase.IsVisible = box.SelectedDate is not null;
            box.Classes.Set("erasable", erase.IsVisible);
        };
        return new Panel { Children = { box, erase } }.WidthOnPc(140);
    }

    /// <summary>날짜 칸 — 옆의 고르는 칸(ComboBox)과 같은 모양으로.</summary>
    internal static CalendarDatePicker DateBox(string labelKey)
    {
        var box = new CalendarDatePicker
        {
            PlaceholderText = L.T(labelKey), [!MinHeightProperty] = TextScale.InputHeight, Padding = new Thickness(6, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            [AutomationProperties.NameProperty] = L.T(labelKey)
        };
        box.Bind(BackgroundProperty, box.GetResourceObservable("BrushControl"));
        box.Bind(BorderBrushProperty, box.GetResourceObservable("BrushBorder"));
        // 달력이 초점을 잃은 것을 칸에 알리지 않는다 — 칸은 제가 잃은 줄 알고, 앱이 바쁘면 아직 옛 글을 되읽어 고른 날짜를 되돌린다
        box.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<Calendar>("PART_Calendar") is { } calendar) calendar.LostFocus += (_, lost) => lost.Handled = true;
        };
        if (PlatformInfo.IsTouch) // 어디를 눌러도 화면 키보드가 아니라 달력이 열리게
            box.Styles.Add(Style(x => x.OfType<CalendarDatePicker>().Template().OfType<TextBox>(), new Setter(IsHitTestVisibleProperty, false)));
        box.Styles.Add(Style(x => x.OfType<CalendarDatePicker>().Template().OfType<Button>(),
            new Setter(BackgroundProperty, Brushes.Transparent), new Setter(BorderThicknessProperty, new Thickness(0)),
            new Setter(MinHeightProperty, 0d), new Setter(PaddingProperty, new Thickness(0)),
            new Setter(IconAssist.DropdownProperty, true), new Setter(AutomationProperties.NameProperty, L.T(labelKey))));
        box.Styles.Add(Style(x => x.OfType<CalendarDatePicker>().Class("erasable").Template().OfType<Button>(), new Setter(IsVisibleProperty, false)));

        // 달력 — 칸의 왼쪽 끝에 맞춰 열고, 앱의 다른 목록과 같은 색·글자 크기로
        box.Styles.Add(Style(x => x.OfType<CalendarDatePicker>().Template().OfType<Popup>(),
            new Setter(Popup.PlacementProperty, PlacementMode.BottomEdgeAlignedLeft)));
        box.Styles.Add(Style(x => x.OfType<Calendar>(),
            new Setter(BackgroundProperty, RowDetailSheet.Brush("BrushPanel")), new Setter(BorderThicknessProperty, new Thickness(1)),
            new Setter(BorderBrushProperty, RowDetailSheet.Brush("BrushControl")))); // 날짜 칸의 바탕도 이 색이다
        box.Styles.Add(Style(x => x.OfType<CalendarItem>().Template().OfType<Button>(),
            new Setter(BackgroundProperty, Brushes.Transparent), new Setter(BorderThicknessProperty, new Thickness(0)),
            new Setter(MinHeightProperty, 0d), new Setter(MinWidthProperty, 0d)));
        foreach (var (part, name) in new[] { ("PART_PreviousButton", "Tables_PreviousMonth"), ("PART_NextButton", "Tables_NextMonth") })
            box.Styles.Add(Style(x => x.OfType<CalendarItem>().Template().Name(part),
                new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Center),
                new Setter(PaddingProperty, new Thickness(0)), new Setter(AutomationProperties.NameProperty, L.T(name))));
        box.Styles.Add(Style(x => x.OfType<CalendarDayButton>(), new Setter(FontSizeProperty, TextScale.Font(13))));
        return box;

        static Style Style(Func<Selector?, Selector> selector, params SetterBase[] setters)
        {
            var style = new Style(selector);
            foreach (var setter in setters) style.Setters.Add(setter);
            return style;
        }
    }

    private void Changed()
    {
        _count = PageSize;
        _dates.IsVisible = _period.SelectedIndex == Periods.Length - 1;
        var set = (_type.SelectedIndex > 0 ? 1 : 0) + (_user.Text is { Length: > 0 } ? 1 : 0) + (_period.SelectedIndex > 0 ? 1 : 0);
        _clear.IsVisible = set > 0;
        _conditions.Content = set > 0 ? $"{L.T("Tables_Conditions")} {set}" : L.T("Tables_Conditions");
        _ = _table.ReloadAsync();
    }

    private void Clear()
    {
        _type.SelectedIndex = _period.SelectedIndex = 0;
        _user.Text = string.Empty;
        _from.SelectedDate = _to.SelectedDate = null;
    }

    private TaskQuery Query()
    {
        var (_, source, errorsOnly) = States[_state];
        var picked = _dates.IsVisible;
        DateTime? ago = Periods[_period.SelectedIndex].Days is { } days ? DateTime.Now.AddDays(-days) : null;
        return new TaskQuery
        {
            Source = source, ErrorsOnly = errorsOnly, Limit = _count, VmId = _guest?.VmId,
            Type = _type.SelectedIndex > 0 ? _types[_type.SelectedIndex - 1] : null,
            User = _user.Text?.Trim() is { Length: > 0 } user ? user : null,
            Since = picked ? _from.SelectedDate : ago,
            Until = picked ? _to.SelectedDate?.AddDays(1).AddSeconds(-1) : null
        };
    }

    // ------------------------------------------------------------ 읽기

    private async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> LoadAsync()
    {
        var query = Query();
        var nodes = (_guest?.Node ?? _node) is { } node
            ? [new PveNode { Node = node, Status = "online" }]
            : await _session.Api.GetNodesAsync();
        var reads = nodes.Where(n => n.IsOnline)
            .ToDictionary(n => n.Node, n => _session.Api.FindNodeTasksAsync(n.Node, query));
        try
        {
            await Task.WhenAll(reads.Values);
        }
        catch (Exception) when (reads.Values.Any(read => read.IsCompletedSuccessfully))
        {
            // 읽은 노드의 것만 보이고, 못 읽은 노드는 아래에서 알린다
        }

        var read = reads.Where(r => r.Value.IsCompletedSuccessfully).ToDictionary(r => r.Key, r => r.Value.Result);
        var missing = nodes.Select(n => n.Node).Where(name => !read.ContainsKey(name)).ToList();
        _missing.Show(L.T("Tables_TasksMissing", string.Join(", ", missing)), StatusLevel.Warning);
        _missing.IsVisible = missing.Count > 0;

        _tasks = read.Values.SelectMany(r => r.Tasks).OrderByDescending(t => t.IsRunning)
            .ThenByDescending(t => t.StartTimeUtc).Take(query.Limit).ToList();
        _table.Total = read.Values.Sum(r => r.Total);
        _more.IsVisible = _table.Total > _tasks.Count;
        return _tasks.Select(ToRow).ToList();
    }

    private static IReadOnlyDictionary<string, string> ToRow(PveTask task)
    {
        var elapsed = (task.EndTimeUtc ?? DateTime.UtcNow) - task.StartTimeUtc;
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["upid"] = task.Upid,
            ["status"] = task.Status,
            ["type"] = TaskTypes.Describe(task),
            ["node"] = task.Node,
            ["start"] = new DateTimeOffset(task.StartTimeUtc).ToUnixTimeSeconds().ToString(),
            ["elapsed"] = Math.Max(0, (long)elapsed.TotalSeconds).ToString(),
            ["user"] = task.User
        };
    }

    /// <summary>실패·경고는 서버가 준 까닭을 그대로 보인다.</summary>
    private static string StatusText(string status)
    {
        return StatusNames.TaskLevel(status) is StatusLevel.Error or StatusLevel.Warning ? status : StatusNames.Task(status);
    }

    // ------------------------------------------------------------ 작업

    private PveTask TaskOf(IReadOnlyDictionary<string, string>? row)
    {
        return _tasks.First(t => t.Upid == row!["upid"]);
    }

    private TableAction LogAction()
    {
        return new TableAction
        {
            LabelKey = "TasksTab_Log", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
            Run = async (row, _) =>
            {
                await AppServices.Navigator.PushAsync(new TaskLogViewModel(_session.Api, TaskOf(row)));
                return null;
            }
        };
    }

    private TableAction StopAction()
    {
        return new TableAction
        {
            LabelKey = "Tables_StopTask", IconKey = "IconSquare", NeedsSelection = true,
            AppliesTo = row => StatusNames.TaskLevel(row["status"]) == StatusLevel.Busy,
            Confirm = row => L.T("Tables_StopTaskConfirm", row!["type"]),
            Run = async (row, _) =>
            {
                var task = TaskOf(row);
                await _session.Api.Tasks.StopAsync(task.Node, task.Upid);
                return L.T("TasksTab_Stopped");
            }
        };
    }
}
