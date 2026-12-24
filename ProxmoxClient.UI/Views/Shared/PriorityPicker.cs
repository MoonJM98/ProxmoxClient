using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>고르면서 우선순위를 적는 목록 — 줄마다 체크와 숫자 칸. 고른 줄에만 적을 수 있다.</summary>
internal sealed class PriorityPicker : StackPanel
{
    private const double NumberWidth = 88;

    private readonly List<(string Name, CheckBox Check, TextBox Priority)> _rows = [];
    private readonly TextBlock _header = new()
        { Text = L.T("Cm_Priority"), Classes = { "subtle" }, Width = NumberWidth, HorizontalAlignment = HorizontalAlignment.Right };

    /// <param name="picked">고른 것 — <see cref="PriorityList" /> 형식. 목록에 없는 것도 그대로 둔다.</param>
    public PriorityPicker(IReadOnlyList<(string Value, string Label)> choices, string picked)
    {
        Spacing = 4;
        Children.Add(_header);
        var chosen = PriorityList.Parse(picked).ToDictionary(item => item.Name, item => item.Priority);
        foreach (var (name, label) in choices) AddRow(name, L.T(label), chosen.GetValueOrDefault(name));
        foreach (var name in chosen.Keys.Except(choices.Select(c => c.Value))) AddRow(name, L.T("FormDialog_NotInList", name), chosen[name]);
    }

    public string Value => PriorityList.Format(_rows.Where(row => row.Check.IsChecked == true)
        .Select(row => (row.Name, _header.IsVisible ? row.Priority.Text ?? string.Empty : string.Empty)));

    /// <summary>우선순위가 쓰이지 않으면 숨기고 이름만 넘긴다.</summary>
    public bool HasPriorities
    {
        set
        {
            _header.IsVisible = value;
            foreach (var row in _rows) row.Priority.IsVisible = value;
        }
    }

    public event Action? Changed;

    /// <param name="priority">고르지 않았으면 null.</param>
    private void AddRow(string name, string label, string? priority)
    {
        var check = new CheckBox { Content = label, IsChecked = priority is not null };
        var number = new TextBox { Text = priority, PlaceholderText = "0", Width = NumberWidth, IsEnabled = priority is not null };
        AutomationProperties.SetName(number, $"{label} {L.T("Cm_Priority")}");
        NumericText.Attach(number, PriorityList.Range);
        check.IsCheckedChanged += (_, _) =>
        {
            number.IsEnabled = check.IsChecked == true;
            Changed?.Invoke();
        };
        number.TextChanged += (_, _) => Changed?.Invoke();

        // 탭 키는 체크 다음에 그 줄의 숫자로 간다
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { check, number } };
        Grid.SetColumn(number, 1);
        Children.Add(row);
        _rows.Add((name, check, number));
    }
}
