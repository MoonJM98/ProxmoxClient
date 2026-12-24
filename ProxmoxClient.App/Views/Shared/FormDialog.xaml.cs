using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ProxmoxClient.App.Controls;
using ProxmoxClient.App.Localization;
using ProxmoxClient.Core.Api.Versioning;

namespace ProxmoxClient.App.Views.Shared;

/// <summary>여러 칸을 한 번에 입력받는 대화상자 — 사용자·그룹·권한 추가처럼 필드 목록만 다른 입력에 쓴다.</summary>
public partial class FormDialog : Window
{
    private const double LabelWidth = 110;
    private const double MultilineHeight = 110;

    /// <summary>PEM 인증서·키는 몇 KB 수준 — 이보다 크면 잘못 고른 파일로 본다.</summary>
    private const long MaxLoadBytes = 256 * 1024;

    private readonly List<Row> _rows = [];

    /// <summary>다른 칸의 값에 따라 달라지는 것(선택지·주의 글) — 값이 바뀔 때마다 부른다.</summary>
    private readonly List<Action<IReadOnlyDictionary<string, string>>> _followers = [];

    private readonly Func<IReadOnlyDictionary<string, string>, string?>? _validate;

    /// <param name="validate">추가 검사 — 문제가 있으면 보여 줄 문구, 없으면 null.</param>
    /// <param name="target">
    ///     입력을 보낼 API 요청 — 지금 서버가 모르는 파라미터(키 이름이 같은 칸)는 창에 두지 않는다.
    /// </param>
    public FormDialog(string title, IReadOnlyList<FormField> fields,
        Func<IReadOnlyDictionary<string, string>, string?>? validate = null, ApiFeature? target = null)
    {
        fields = Available(fields, target);
        _validate = validate;
        InitializeComponent();
        WindowTheme.ApplyDarkTitleBar(this);
        Title = title;

        foreach (var field in fields) AddField(field);

        AdvancedCheck.Visibility = fields.Any(f => f.Advanced) ? Visibility.Visible : Visibility.Collapsed;
        // 어느 칸이 바뀌든 이벤트가 여기까지 올라온다
        FieldPanel.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdateRows()));
        FieldPanel.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => UpdateRows()));
        FieldPanel.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => UpdateRows()));
        FieldPanel.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => UpdateRows()));
        UpdateRows();

        Loaded += (_, _) => FieldPanel.Children.OfType<FrameworkElement>().FirstOrDefault()?.MoveFocus(
            new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
    }

    /// <summary>서버가 쓸 수 있는 칸만 — 칸의 Requires, 그리고 보낼 요청(target)이 받는 파라미터인지.</summary>
    internal static IReadOnlyList<FormField> Available(IReadOnlyList<FormField> fields, ApiFeature? target)
    {
        return fields.Where(f => !f.OnlyFills && f.Requires is not { IsAvailable: false } && (target?.Accepts(f.Key) ?? true))
            .ToList();
    }

    /// <summary>확인을 눌렀을 때의 값(취소면 null). 빈 칸도 키는 들어 있다.</summary>
    public IReadOnlyDictionary<string, string>? Result { get; private set; }

    /// <summary>칸 하나를 넣는다 — 안내 문구와 함께 한 묶음으로 두어 통째로 숨긴다.</summary>
    private void AddField(FormField field)
    {
        var before = FieldPanel.Children.Count;
        var read = AddInput(field);
        var added = FieldPanel.Children.Cast<UIElement>().Skip(before).ToList();

        var group = new StackPanel();
        foreach (var element in added)
        {
            FieldPanel.Children.Remove(element);
            group.Children.Add(element);
        }

        // 안내 문구는 라벨 옆 (i) 아이콘 툴팁으로 — 줄마다 긴 설명이 붙어 대화상자가 길어지지 않게
        if (field.Hint is { Length: > 0 } hint && added.OfType<FormRow>().FirstOrDefault() is { } row)
            row.Hint = hint;
        else if (field.Hint is { Length: > 0 } rowless)
            group.Children.Add(new TextBlock
            {
                Text = rowless, FontSize = 11, TextWrapping = TextWrapping.Wrap, Opacity = 0.7,
                Margin = new Thickness(LabelWidth + 8, -4, 0, 8)
            });

        FieldPanel.Children.Add(group);
        _rows.Add(new Row(field, group, read));
    }

    private void OnAdvancedChanged(object sender, RoutedEventArgs e)
    {
        UpdateRows();
    }

    /// <summary>지금 값에 필요한 칸만 보인다 — 한 칸이 사라지면 그 칸을 보는 다른 칸도 달라지므로 멎을 때까지.</summary>
    private void UpdateRows()
    {
        foreach (var follow in _followers) follow(CurrentValues());
        foreach (var _ in _rows)
        {
            var values = CurrentValues();
            var changed = _rows.Where(row => row.IsNeeded != row.IsNeededFor(values)).ToList();
            if (changed.Count == 0) break;
            foreach (var row in changed) row.IsNeeded = !row.IsNeeded;
        }

        foreach (var row in _rows)
            row.Panel.Visibility = row.IsNeeded && (!row.Field.Advanced || AdvancedCheck.IsChecked == true)
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private Func<string> AddInput(FormField field)
    {
        var label = Loc.T(field.LabelKey);
        switch (field.Kind)
        {
            case FormFieldKind.Section:
                FieldPanel.Children.Add(new TextBlock
                {
                    Text = label, Style = (Style)FindResource("FormSection"), Margin = new Thickness(0, 10, 0, 6)
                });
                return () => string.Empty;
            case FormFieldKind.Notice:
            {
                var notice = new TextBlock
                {
                    Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8),
                    Foreground = (System.Windows.Media.Brush)FindResource("BrushWarn")
                };
                if (field.NoticeText is { } text) _followers.Add(values => notice.Text = text(values) ?? string.Empty);
                FieldPanel.Children.Add(notice);
                return () => string.Empty;
            }
            case FormFieldKind.Bool or FormFieldKind.Submit:
            {
                var check = new CheckBox
                {
                    Content = label, IsChecked = field.Initial == "1", Margin = new Thickness(0, 4, 0, 8)
                };
                FieldPanel.Children.Add(check);
                return () => check.IsChecked == true ? "1" : "0";
            }
            case FormFieldKind.Choice:
            {
                var combo = new ComboBox();
                ComboChoices.Fill(combo, field.Choices ?? []);
                ComboChoices.Select(combo, field.Initial);
                if (field.ChoicesFrom is { } from)
                    _followers.Add(values => FollowChoices(combo, from, values.GetValueOrDefault(from.Key, string.Empty)));
                AddRow(label, combo);
                return () => ComboChoices.Selected(combo);
            }
            case FormFieldKind.Multiline:
                return AddMultiline(label, field);
            case FormFieldKind.MultiChoice:
                return AddMultiChoice(label, field);
            case FormFieldKind.Password:
            {
                var box = new PasswordBox();
                AddRow(label, box);
                return () => box.Password;
            }
            case FormFieldKind.Text when field.Suggest is not null:
                return AddSuggest(label, field);
            default:
            {
                var box = new TextBox { Text = field.Initial };
                AddRow(label, box);
                return () => field.Trim ? box.Text.Trim() : box.Text;
            }
        }
    }

    /// <summary>선택지를 정하는 칸이 바뀌었으면 다시 읽는다.</summary>
    private async void FollowChoices(ComboBox combo, ChoiceSource from, string source)
    {
        if (combo.Tag as string == source) return;

        combo.Tag = source;
        combo.Items.Clear();
        if (source.Length == 0) return;

        try
        {
            var choices = await from.Load(source);
            if (combo.Tag as string != source) return; // 읽는 사이 또 바뀌었다

            ComboChoices.Fill(combo, choices);
            if (choices.Count == 1 || (choices.Count > 0 && from.PickFirst)) combo.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            ErrorText.Text = Loc.T("FormDialog_ScanFailed", ex.Message);
        }
    }

    /// <summary>직접 적거나 서버에서 찾은 목록에서 고르는 칸 — 목록은 펼칠 때마다 지금 입력한 값으로 다시 불러온다.</summary>
    private Func<string> AddSuggest(string label, FormField field)
    {
        var combo = new ComboBox { IsEditable = true, IsTextSearchEnabled = false, Text = field.Initial };
        var loading = false;
        var justLoaded = false; // 새로고침 버튼이 방금 불러와 펼쳤다 — 펼칠 때 또 부르지 않는다

        async Task LoadAsync()
        {
            if (loading) return;

            loading = true;
            try
            {
                await LoadSuggestionsAsync(combo, field.Suggest!);
            }
            finally
            {
                loading = false;
            }
        }

        combo.DropDownOpened += async (_, _) =>
        {
            if (justLoaded) justLoaded = false;
            else await LoadAsync();
        };
        var refresh = new Button
        {
            ToolTip = Loc.T("FormDialog_Refresh"), Margin = new Thickness(4, 0, 0, 0), MinWidth = 0, Padding =
                new Thickness(7, 4, 7, 4)
        };
        IconAssist.SetIcon(refresh, (System.Windows.Media.Geometry)FindResource("IconRefresh"));
        refresh.Click += async (_, _) =>
        {
            await LoadAsync();
            if (combo.Items.Count == 0) return;
            justLoaded = true;
            combo.IsDropDownOpen = true;
        };
        DockPanel.SetDock(refresh, Dock.Right);
        AddRow(label, new DockPanel { Children = { refresh, combo } });
        return () => field.Trim ? combo.Text.Trim() : combo.Text;
    }

    private async Task LoadSuggestionsAsync(ComboBox combo,
        Func<IReadOnlyDictionary<string, string>, Task<IReadOnlyList<(string Value, string Description)>>> suggest)
    {
        var typed = combo.Text;
        ErrorText.Text = Loc.T("FormDialog_Scanning");
        try
        {
            var found = await suggest(CurrentValues());
            combo.Items.Clear();
            foreach (var (value, description) in found)
            {
                var item = new ComboBoxItem
                {
                    Content = description.Length > 0 ? $"{value} - {description}" : value
                };
                TextSearch.SetText(item, value); // 고르면 칸에는 설명 없이 값만
                combo.Items.Add(item);
            }

            combo.Text = typed;
            ErrorText.Text = found.Count == 0 ? Loc.T("FormDialog_NothingFound") : string.Empty;
        }
        catch (Exception ex)
        {
            combo.IsDropDownOpen = false;
            ErrorText.Text = Loc.T("FormDialog_ScanFailed", ex.Message);
        }
    }

    /// <summary>지금 창에 입력된 값 — 숨은 칸은 비어 있다.</summary>
    private Dictionary<string, string> CurrentValues()
    {
        return _rows.Where(row => row.Field.IsInput).ToDictionary(row => row.Field.Key, row => row.Value, StringComparer.Ordinal);
    }

    private Func<string> AddMultiChoice(string label, FormField field)
    {
        var selected = field.Initial.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        var panel = new StackPanel();
        var checks = new List<(CheckBox Box, string Value)>();
        var choices = (field.Choices ?? []).ToList();
        choices.AddRange(selected.Where(v => choices.All(c => c.Value != v)).Order(StringComparer.Ordinal)
            .Select(v => (v, v)));
        foreach (var (value, text) in choices)
        {
            var check = new CheckBox
            {
                Content = Loc.T(text), IsChecked = selected.Contains(value), Margin = new Thickness(0, 2, 0, 2)
            };
            panel.Children.Add(check);
            checks.Add((check, value));
        }

        if (checks.Count == 0)
            panel.Children.Add(new TextBlock { Text = Loc.T("FormDialog_NoChoices"), Opacity = 0.7 });

        AddRow(label, panel);
        return () => string.Join(",", checks.Where(c => c.Box.IsChecked == true).Select(c => c.Value));
    }

    private Func<string> AddMultiline(string label, FormField field)
    {
        var box = new TextBox
        {
            Text = field.Initial, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = MultilineHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas")
        };
        var panel = new StackPanel();
        panel.Children.Add(box);
        if (field.CanLoadFile)
        {
            var load = new Button { Content = Loc.T("FormDialog_LoadFile"), Margin = new Thickness(0, 4, 0, 0) };
            load.Click += (_, _) => LoadFileInto(box);
            panel.Children.Add(new DockPanel { LastChildFill = false, Children = { load } });
        }
        AddRow(label, panel);
        return () => field.Trim ? box.Text.Trim() : box.Text;
    }

    /// <summary>사용자가 고른 텍스트 파일을 칸에 넣는다 — 너무 큰 파일은 인증서가 아니므로 거절한다.</summary>
    private void LoadFileInto(TextBox box)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.T("FormDialog_PemFilter")
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var info = new System.IO.FileInfo(dialog.FileName);
            if (info.Length > MaxLoadBytes)
            {
                ErrorText.Text = Loc.T("FormDialog_FileTooLarge");
                return;
            }

            box.Text = System.IO.File.ReadAllText(dialog.FileName);
            ErrorText.Text = string.Empty;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            ErrorText.Text = Loc.T("FormDialog_FileReadFailed", ex.Message);
        }
    }

    private void AddRow(string label, UIElement input)
    {
        FieldPanel.Children.Add(new FormRow { Label = label, LabelWidth = LabelWidth, Content = input });
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var values = CurrentValues();
        var problem = _rows.Where(row => row.IsNeeded).Select(row => Problem(row, values)).FirstOrDefault(text => text is not null)
                      ?? _validate?.Invoke(values);
        if (problem is not null)
        {
            ErrorText.Text = problem;
            AdvancedCheck.IsChecked = true; // 접어 둔 고급 칸 때문일 수 있다
            return;
        }

        Result = values;
        DialogResult = true;
    }

    /// <summary>필수·숫자 범위·형식, 지금 보낼 수 없는 까닭. 맞으면 null.</summary>
    private static string? Problem(Row row, IReadOnlyDictionary<string, string> values)
    {
        var field = row.Field;
        var label = Loc.T(field.LabelKey);
        if (field.IsBlocking) return field.NoticeText?.Invoke(values) ?? label;
        if (!field.IsInput) return null;
        if (row.Value.Length == 0) return field.Required ? Loc.T("FormDialog_Required", label) : null;

        return (field.Number?.Problem(row.Value) ?? field.Check?.Invoke(row.Value)) is { } wrong ? $"{label}: {wrong}" : null;
    }

    /// <summary>칸 하나와 그 묶음.</summary>
    private sealed class Row(FormField source, FrameworkElement panel, Func<string> read)
    {
        public FormField Field { get; } = source;

        public FrameworkElement Panel { get; } = panel;

        public bool IsNeeded { get; set; } = true;

        public string Value => IsNeeded ? read() : Field.Kind == FormFieldKind.Bool ? "0" : string.Empty;

        public bool IsNeededFor(IReadOnlyDictionary<string, string> values)
        {
            return Field.NoticeText is { } text ? text(values) is not null : Field.VisibleWhen?.Invoke(values) ?? true;
        }
    }
}
