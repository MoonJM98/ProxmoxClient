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

/// <summary>
///     로그 위의 조건 — 칩(심각도)·기간·서비스. PC 는 한 줄에(<see cref="Bar" />), 휴대폰은 칩만 보이고(<see cref="Head" />)
///     나머지는 [조건]으로 펼친다(<see cref="Fields" />).
/// </summary>
public sealed class LogConditions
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
    private readonly ComboBox _unit = Choice([L.T("Nh_LogAllServices")], PlatformInfo.IsDesktop ? 200 : 160);
    private readonly TextBox _program = new()
    {
        VerticalAlignment = VerticalAlignment.Center, PlaceholderText = L.T("Nh_LogProgram")
    };
    private readonly CheckBox _kernel = new() { Content = L.T("Nh_LogKernelOnly"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _clear = new() { Content = L.T("Tables_ClearConditions"), IsVisible = false };
    private readonly Button _more = new() { Content = L.T("Tables_Conditions"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Panel _dates;
    private string _level;
    private IDisposable? _typing;
    private bool _filling;

    public LogConditions(LogSource source)
    {
        _source = source;
        _level = source.Levels.Count > 0 ? source.Levels[0].Value : string.Empty;
        _toHour.SelectedIndex = 23;
        SetWidth(_program, 180);
        _dates = Dates();
        _dates.IsVisible = false;
        Lay();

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

    /// <summary>PC — 조건 모두.</summary>
    public FitWrapPanel Bar { get; } = new() { ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 0, 0, 10) };

    /// <summary>휴대폰 — 늘 보이는 것.</summary>
    public Grid Head { get; } = new();

    /// <summary>휴대폰 — 펼쳐 보는 것.</summary>
    public FieldFlow Fields { get; } = new() { IsVisible = false };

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
        if (_source.Levels.Count == 0) Fields.IsVisible = set > 0; // 기간 하나뿐이면 접어 둘 것이 없다
        _more.Content = set > 0 ? $"{L.T("Tables_Conditions")} {set}" : L.T("Tables_Conditions");
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ 배치

    private void Lay()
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

        Control[] services = _source.HasServices ? [_unit, _program, _kernel] : [];
        Control[] period = _source.HasPeriod ? [_period, _dates] : [];
        if (PlatformInfo.IsDesktop)
        {
            Bar.Children.AddRange([levels, .. period, .. services, _clear]);
        }
        else if (_source.Levels.Count == 0)
        {
            // 로그는 넓은 화면을 다 쓰지만 고르는 칸은 늘어지지 않게
            Head.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star) { MaxWidth = 400 });
            Head.Children.Add(_period);
            Fields.Children.AddRange([_dates, _clear]);
        }
        else
        {
            Head.ColumnDefinitions = ColumnDefinitions.Parse("*,Auto");
            _more.IsVisible = _source.HasPeriod || _source.HasServices;
            IconAssist.SetDropdown(_more, true);
            _more.Click += (_, _) => Fields.IsVisible = !Fields.IsVisible;
            Grid.SetColumn(_more, 1);
            Head.Children.AddRange([levels, _more]);
            Fields.Children.AddRange([.. period, .. services, _clear]);
        }
    }

    /// <summary>[시작일][시각] ~ [종료일][시각] — 좁으면 줄을 바꾼다.</summary>
    private Panel Dates()
    {
        var (from, to) = (TaskHistoryTab.Erasable(_from), TaskHistoryTab.Erasable(_to));
        _fromHour[!Layoutable.WidthProperty] = _toHour[!Layoutable.WidthProperty] = TextScale.Size(PlatformInfo.IsDesktop ? 92 : 80);
        if (!PlatformInfo.IsDesktop) return new FieldFlow { Children = { Pair(from, _fromHour), Pair(to, _toHour) } };

        return new FitWrapPanel
        {
            ItemSpacing = 6, LineSpacing = 8,
            Children = { from, _fromHour, new TextBlock { Text = "~", VerticalAlignment = VerticalAlignment.Center }, to, _toHour }
        };
    }

    private static Grid Pair(Control date, Control hour)
    {
        Grid.SetColumn(hour, 1);
        return new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 6, Children = { date, hour } };
    }

    private static ComboBox Choice(IEnumerable<string> names, int width)
    {
        var box = new ComboBox
        {
            ItemsSource = names.ToList(), SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center
        };
        SetWidth(box, width);
        return box;
    }

    /// <summary>휴대폰은 세우면 폭을 채우고, 눕히면 고른 것에 따라 폭이 흔들리지 않게 가장 좁은 폭만 정한다.</summary>
    private static void SetWidth(Control input, int width)
    {
        input[PlatformInfo.IsDesktop ? !Layoutable.WidthProperty : !Layoutable.MinWidthProperty] = TextScale.Size(width);
    }
}
