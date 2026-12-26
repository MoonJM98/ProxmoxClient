using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Settings;

/// <summary>
///     설정 화면의 탭 — PC 의 앱 설정은 왼쪽 세로 목록, 나머지는 위쪽 밑줄 탭이다. 고른 탭만 보인다.
/// </summary>
internal sealed class SettingsTabs : DockPanel
{
    private readonly TabList _bar;
    private readonly Grid _body = new();

    /// <param name="tabs">탭 이름 키와 내용.</param>
    /// <param name="vertical">true: 왼쪽 세로 목록(170px, 데스크톱 앱 설정) · false: 위쪽 밑줄 탭.</param>
    /// <param name="footer">내용 아래에 늘 보일 것.</param>
    public SettingsTabs(IReadOnlyList<(string LabelKey, Control Panel)> tabs, bool vertical, Control footer)
    {
        _bar = vertical
            ? new TabList
            {
                Classes = { "nav" }, [!WidthProperty] = TextScale.Size(170),
                Background = BrushOf("BrushPanel"), BorderBrush = BrushOf("BrushBorder"), BorderThickness = new Thickness(0, 0, 1, 0)
            }
            : new SubTabBar();
        SetDock(_bar, vertical ? Dock.Left : Dock.Top);
        Children.Add(_bar);

        foreach (var (labelKey, _) in tabs)
            _bar.Items.Add(new ListBoxItem { Content = Loc.T(labelKey) });

        foreach (var (_, panel) in tabs)
        {
            panel.IsVisible = false;
            _body.Children.Add(panel);
        }

        Grid.SetRow(footer, 1);
        Children.Add(new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { _body, footer } }); // 놓은 순서 = Tab 순서

        _bar.SelectionChanged += (_, _) => Show(Math.Max(0, _bar.SelectedIndex));
        _bar.SelectedIndex = 0;
    }

    /// <summary>고른 탭이 바뀌었다(인덱스).</summary>
    public event Action<int>? Changed;

    public int SelectedIndex
    {
        get => Math.Max(0, _bar.SelectedIndex);
        set => _bar.SelectedIndex = value;
    }

    /// <summary>입력 칸을 쌓은 탭 — 스크롤한다(안에 탭이나 단추 줄이 있는 것은 스스로 한다).</summary>
    public static Control Form(StackPanel fields)
    {
        fields.Classes.Add("body");
        fields.Margin = PageMargin.All;
        fields.Spacing = 10;
        return new ScrollViewer { Content = new LeftColumn(fields) };
    }

    private void Show(int index)
    {
        for (var i = 0; i < _body.Children.Count; i++) _body.Children[i].IsVisible = i == index;
        Changed?.Invoke(index);
    }

    private static IBrush? BrushOf(string key)
    {
        return Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value)
            ? value as IBrush
            : null;
    }
}

/// <summary>
///     값·글 쌍 목록 콤보 — 앱의 다른 화면과 같이 <see cref="ComboChoices" />(ComboBoxItem + Tag 값)로 채운다.
///     글은 키를 번역해 보이고, 저장할 값은 <see cref="ComboChoices.Selected" /> 로 읽는다.
/// </summary>
internal static class ChoiceBox
{
    public static ComboBox Create((string Value, string Label)[] choices, string? selected, bool stretch)
    {
        var box = new ComboBox { HorizontalAlignment = stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        ComboChoices.Fill(box, choices);
        ComboChoices.Select(box, selected ?? string.Empty);
        return box;
    }
}
