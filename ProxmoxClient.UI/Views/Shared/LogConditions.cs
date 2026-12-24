using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>로그 위의 조건 — 칩(심각도)·기간·서비스. PC 는 한 줄에, 휴대폰은 칩만 보이고 나머지는 [조건]으로 펼친다.</summary>
internal sealed class LogConditions : UserControl
{
    private enum Period
    {
        Latest,
        Hour,
        Today,
        Pick
    }

    private static readonly string[] PeriodKeys = ["Nh_LogLatest", "Nh_LogHour", "Nh_LogToday", "Tables_PeriodPick"];

    private readonly LogSource _source;
    private readonly ComboBox _period = Choice(PeriodKeys.Select(key => L.T(key)), 140);
    private readonly CalendarDatePicker _from = TaskHistoryTab.DateBox("Tables_PeriodFrom");
    private readonly CalendarDatePicker _to = TaskHistoryTab.DateBox("Tables_PeriodTo");
    private readonly ComboBox _fromHour = Choice(Enumerable.Range(0, 24).Select(hour => $"{hour:00}:00"), 84);
    private readonly ComboBox _toHour = Choice(Enumerable.Range(1, 24).Select(hour => $"{hour:00}:00"), 84);
    private readonly ComboBox _unit = Choice([L.T("Nh_LogAllServices")], 200);
    private readonly TextBox _program = new()
    {
        VerticalAlignment = VerticalAlignment.Center, PlaceholderText = L.T("Nh_LogProgram")
    };
    private readonly CheckBox _kernel = new() { Content = L.T("Nh_LogKernelOnly"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _clear = new() { Content = L.T("Tables_ClearConditions"), IsVisible = false };
    private readonly Button _more = new() { Content = L.T("Tables_Conditions"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _dates;
    private string _level;
    private IDisposable? _typing;
    private bool _filling;

    public LogConditions(LogSource source)
    {
        _source = source;
        _level = source.Levels.Count > 0 ? source.Levels[0].Value : string.Empty;
        _toHour.SelectedIndex = 23;
        _program.WidthOnPc(180);
        _dates = Dates();
        _dates.IsVisible = false;
        Content = Layout();

        _period.SelectionChanged += (_, _) =>
        {
            // 날짜를 고르기 전에는 오늘 하루
            if (IsPicked && _from.SelectedDate is null) _from.SelectedDate = _to.SelectedDate = DateTime.Today;
            OnChanged();
        };
        _from.SelectedDateChanged += (_, _) => OnChanged();
        _to.SelectedDateChanged += (_, _) => OnChanged();
        _fromHour.SelectionChanged += (_, _) => OnChanged();
        _toHour.SelectionChanged += (_, _) => OnChanged();
        _unit.SelectionChanged += (_, _) => OnChanged();
        _kernel.IsCheckedChanged += (_, _) => OnChanged();
        _program.TextChanged += (_, _) =>
        {
            _typing?.Dispose();
            _typing = DispatcherTimer.RunOnce(OnChanged, TimeSpan.FromMilliseconds(400));
        };
        _program.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) OnChanged();
        };
        _clear.Click += (_, _) =>
        {
            _filling = true; // 하나 지울 때마다 다시 읽지 않게
            _period.SelectedIndex = _unit.SelectedIndex = 0;
            _program.Text = string.Empty;
            _kernel.IsChecked = false;
            _filling = false;
            OnChanged();
        };
    }

    public event Action? Changed;

    /// <summary>기간을 골랐는지 — 그동안은 새 줄을 이어 받지 않는다.</summary>
    public bool HasPeriod => _period.SelectedIndex > 0;

    private bool IsPicked => _period.SelectedIndex == (int)Period.Pick;

    public LogQuery Query
    {
        get
        {
            var now = DateTime.Now;
            var (since, until) = (Period)_period.SelectedIndex switch
            {
                Period.Hour => (now.AddHours(-1), null),
                Period.Today => (now.Date, null),
                Period.Pick => (_from.SelectedDate?.AddHours(_fromHour.SelectedIndex), _to.SelectedDate?.AddHours(_toHour.SelectedIndex + 1)),
                _ => ((DateTime?)null, (DateTime?)null)
            };
            var kernel = _kernel.IsChecked == true;
            return new LogQuery
            {
                Since = since, Until = until, Level = _level, Kernel = kernel, WithUnits = _source.HasServices && _unit.ItemCount <= 1,
                Unit = kernel || _unit.SelectedIndex <= 0 ? null : (string)_unit.SelectedItem!,
                Program = kernel || string.IsNullOrWhiteSpace(_program.Text) ? null : _program.Text.Trim()
            };
        }
    }

    /// <summary>고를 수 있는 서비스를 채운다 — 서버가 처음 한 번 준다.</summary>
    public void ShowUnits(IReadOnlyList<string> units)
    {
        if (units.Count == 0) return;

        _filling = true; // 목록을 바꾸면 고른 것이 풀렸다 다시 잡힌다 — 조건이 바뀐 것은 아니다
        _unit.ItemsSource = new[] { L.T("Nh_LogAllServices") }.Concat(units.Order(StringComparer.OrdinalIgnoreCase)).ToList();
        _unit.SelectedIndex = 0;
        _filling = false;
    }

    private void OnChanged()
    {
        if (_filling) return;

        _typing?.Dispose();
        _typing = null;
        _dates.IsVisible = IsPicked;
        _unit.IsEnabled = _program.IsEnabled = _kernel.IsChecked != true;
        var query = Query;
        var set = new[] { HasPeriod, query.Unit is not null, query.Program is not null, query.Kernel }.Count(on => on);
        _clear.IsVisible = set > 0;
        _more.Content = set > 0 ? $"{L.T("Tables_Conditions")} {set}" : L.T("Tables_Conditions");
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ 배치

    private Control Layout()
    {
        var levels = new WrapPanel { IsVisible = _source.Levels.Count > 0, [TextBlock.TextWrappingProperty] = TextWrapping.Wrap };
        foreach (var (value, labelKey) in _source.Levels)
        {
            var chip = new RadioButton { Content = L.T(labelKey), Classes = { "chip" }, IsChecked = value == _level };
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked != true) return;

                _level = value;
                OnChanged();
            };
            levels.Children.Add(chip);
        }

        Control[] fields =
        [
            .. _source.HasPeriod ? new Control[] { _period, _dates } : [],
            .. _source.HasServices ? new Control[] { _unit, _program, _kernel } : [], _clear
        ];
        if (PlatformInfo.IsDesktop)
        {
            var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 0, 0, 10), Children = { levels } };
            row.Children.AddRange(fields);
            return row;
        }

        var more = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        more.Children.AddRange(fields);
        // 로그는 넓은 화면을 다 쓰지만 고르는 칸은 늘어지지 않게
        var picks = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star) { MaxWidth = 400 } }, Children = { more } };
        if (_source.Levels.Count == 0) return picks; // 기간 하나뿐이면 접어 둘 것이 없다

        more.IsVisible = false;
        _more.IsVisible = _source.HasPeriod || _source.HasServices;
        IconAssist.SetDropdown(_more, true);
        _more.Click += (_, _) => more.IsVisible = !more.IsVisible;
        DockPanel.SetDock(_more, Dock.Right);
        return new StackPanel
        {
            Children = { new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { _more, levels } }, picks }
        };
    }

    /// <summary>[시작일][시각] ~ [종료일][시각] — 휴대폰은 두 줄.</summary>
    private Grid Dates()
    {
        var desktop = PlatformInfo.IsDesktop;
        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse(desktop ? "Auto,Auto,Auto,Auto,Auto" : "*,Auto"),
            RowDefinitions = RowDefinitions.Parse(desktop ? "Auto" : "Auto,Auto"), ColumnSpacing = 6, RowSpacing = 8
        };
        var between = new TextBlock { Text = "~", VerticalAlignment = VerticalAlignment.Center, IsVisible = desktop };
        foreach (var (control, row, column) in desktop
                     ? new (Control, int, int)[] { (_from, 0, 0), (_fromHour, 0, 1), (between, 0, 2), (_to, 0, 3), (_toHour, 0, 4) }
                     : [(_from, 0, 0), (_fromHour, 0, 1), (_to, 1, 0), (_toHour, 1, 1)])
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            grid.Children.Add(control);
        }

        _from.WidthOnPc(140);
        _to.WidthOnPc(140);
        _fromHour[!WidthProperty] = _toHour[!WidthProperty] = TextScale.Size(92);
        return grid;
    }

    private static ComboBox Choice(IEnumerable<string> names, int width)
    {
        return new ComboBox
        {
            ItemsSource = names.ToList(), SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center
        }.WidthOnPc(width);
    }
}
