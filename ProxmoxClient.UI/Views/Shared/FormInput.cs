using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>입력 창의 한 칸 — 이름 · 입력 · 안내 · 문제(붉은 글)를 세로로 쌓는다.</summary>
internal sealed class FormInput : StackPanel
{
    private const long MaxLoadBytes = 256 * 1024;
    private const int MaxInlineChoices = 8;

    private readonly TextBlock _note = Small(null);
    private readonly TextBlock _problem = Small(RowDetailSheet.Brush("BrushErr"));
    private readonly Func<IReadOnlyDictionary<string, string>> _values;
    private readonly Func<string> _read;
    private Control? _editor;
    private List<(string Value, string Label)> _choices = [];
    private string? _choicesOf; // 선택지를 정한 다른 칸의 값

    /// <param name="values">지금 창에 적힌 값들 — 서버에서 찾아보는 칸이 쓴다.</param>
    public FormInput(FormField field, Func<IReadOnlyDictionary<string, string>> values)
    {
        Field = field;
        _values = values;
        Spacing = 4;
        _read = field.Kind switch
        {
            FormFieldKind.Section => AddSection(),
            FormFieldKind.Bool => AddBool(),
            FormFieldKind.Choice => AddChoice(),
            FormFieldKind.MultiChoice => AddMultiChoice(),
            FormFieldKind.Multiline => AddMultiline(),
            FormFieldKind.Password => AddPassword(),
            _ when field.Suggest is not null || field.Choices is { Count: > 0 } => AddSuggest(),
            _ => AddText()
        };
        if (_editor is not null)
        {
            AutomationProperties.SetName(_editor, Label);
            // 칸을 떠날 때 형식이 틀렸으면 바로 알린다 — 비운 필수 칸은 [확인] 때 알린다
            _editor.LostFocus += (_, _) => Problem ??= IsNeeded ? FormatProblem() : null;
        }

        Note = field.HintFor is null ? field.Hint : field.HintFor(Value);
        if (field.HintFor is not null && !PlatformInfo.IsDesktop)
        {
            // 휴대폰에서 길면 접어 두고, 누르면 모두 보인다
            (_note.MaxLines, _note.TextTrimming) = (3, TextTrimming.CharacterEllipsis);
            _note.Tapped += (_, _) => _note.MaxLines = 0;
        }

        Problem = field.Problem;
        Children.Add(_note);
        Children.Add(_problem);
    }

    public FormField Field { get; }

    /// <summary>지금 필요한 칸인가(<see cref="FormField.VisibleWhen" />) — 아니면 보이지 않고 빈 값이다.</summary>
    public bool IsNeeded { get; private set; } = true;

    public string Value => !IsNeeded ? Field.Kind == FormFieldKind.Bool ? "0" : string.Empty
        : Field.Trim && Field.Kind != FormFieldKind.Password ? _read().Trim() : _read();

    /// <summary>이 칸의 문제. null 이면 줄을 감춘다.</summary>
    public string? Problem
    {
        get => _problem.Text;
        set => Show(_problem, value);
    }

    private string? Note
    {
        set => Show(_note, value);
    }

    private string Label => L.T(Field.LabelKey);

    public event Action? Changed;

    /// <summary>필수·숫자 범위·형식을 본다. 맞으면 true.</summary>
    public bool Check()
    {
        Problem = !IsNeeded || Field.Kind == FormFieldKind.Section ? null
            : Field.Required && Value.Length == 0
                ? L.T(Field.Kind is FormFieldKind.Choice or FormFieldKind.MultiChoice ? "FormDialog_RequiredPick" : "FormDialog_Required", Label)
            : FormatProblem();
        return Problem is null;
    }

    /// <summary>지금 값들로 다시 판단한다. 바뀌었으면 true.</summary>
    public bool UpdateNeeded(IReadOnlyDictionary<string, string> values)
    {
        var needed = Field.VisibleWhen?.Invoke(values) ?? true;
        if (needed == IsNeeded) return false;

        IsNeeded = needed;
        return true;
    }

    public void UpdateNote(IReadOnlyDictionary<string, string> values)
    {
        if (Field.LiveHint is { } hint) Note = hint(values);
    }

    private string? FormatProblem()
    {
        return Value.Length == 0 ? null : Field.Number?.Problem(Value) ?? Field.Check?.Invoke(Value);
    }

    public void FocusEditor()
    {
        _editor?.Focus();
    }

    private void OnChanged()
    {
        Problem = Value == Field.Initial ? Field.Problem : null;
        if (Field.HintFor is not null) Note = Field.HintFor(Value);
        Changed?.Invoke();
    }

    private Func<string> AddSection()
    {
        Children.Add(new TextBlock { Text = Label, Classes = { "section" } });
        return () => string.Empty;
    }

    private Func<string> AddBool()
    {
        var check = new CheckBox { Content = Label, IsChecked = Field.Initial == "1" };
        check.IsCheckedChanged += (_, _) => OnChanged();
        Children.Add(_editor = check);
        return () => check.IsChecked == true ? "1" : "0";
    }

    private Func<string> AddChoice()
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        if (Field.ChoicesFrom is null)
        {
            _choices = (Field.Choices ?? []).ToList();
            // 목록에 없는 지금 값(꺼진 저장소 등) — 말없이 다른 것으로 바뀌지 않게 그대로 골라 둔다
            if (Field.Initial.Length > 0 && !_choices.Exists(c => c.Value == Field.Initial))
                _choices.Insert(0, (Field.Initial, L.T("FormDialog_NotInList", Field.Initial)));
        }

        ShowChoices(combo, _choices.FindIndex(c => c.Value == Field.Initial));
        // 꼭 골라야 하는데 하나뿐이면 고른 것과 같다. 여럿이면 첫 항목을 고르지 않는다 — 엉뚱한 대상에 적용된다
        if (combo.SelectedIndex < 0 && Field.Required && _choices.Count == 1) combo.SelectedIndex = 0;
        combo.SelectionChanged += (_, _) => OnChanged();
        AddLabeled(combo);
        return () => combo.SelectedIndex >= 0 ? _choices[combo.SelectedIndex].Value : string.Empty;
    }

    private void ShowChoices(ComboBox combo, int selected)
    {
        combo.ItemsSource = _choices.Select(c => L.T(c.Label)).ToList();
        combo.PlaceholderText = _choices.Count == 0 ? L.T("FormDialog_NoChoices") : Field.Required ? L.T("FormDialog_Pick") : null;
        combo.SelectedIndex = selected;
    }

    /// <summary>
    ///     선택지를 정하는 칸(<see cref="FormField.ChoicesFrom" />)이 바뀌었으면 다시 채운다 — 첫 항목 말고 다른 것을 골라 두었고
    ///     새 목록에도 있으면 그대로 둔다. 하나뿐이면 보여 주기만 한다.
    /// </summary>
    public async void UpdateChoices(IReadOnlyDictionary<string, string> values)
    {
        if (Field.ChoicesFrom is not { } from) return;

        var source = values.GetValueOrDefault(from.Key, string.Empty);
        if (source == _choicesOf) return;

        _choicesOf = source;
        var combo = (ComboBox)_editor!;
        var chosen = combo.SelectedIndex > 0 ? _read() : null;
        combo.SelectedIndex = -1;
        Note = L.T("FormDialog_Scanning");
        string? problem = null;
        List<(string Value, string Label)> choices = [];
        try
        {
            if (source.Length > 0) choices = (await from.Load(source)).ToList();
        }
        catch (Exception ex)
        {
            problem = L.T("FormDialog_ScanFailed", ErrorText.Describe(ex));
        }

        if (source != _choicesOf) return; // 읽는 사이 또 바뀌었다

        _choices = choices;
        var selected = choices.FindIndex(c => c.Value == chosen);
        if (selected < 0 && (choices.Count == 1 || (choices.Count > 0 && from.PickFirst))) selected = 0;
        ShowChoices(combo, selected);
        combo.IsEnabled = choices.Count > 1;
        if (source.Length == 0) combo.PlaceholderText = L.T("Gs_PickAboveFirst");
        Note = Field.Hint;
        Problem = problem;
    }

    private Func<string> AddMultiChoice()
    {
        var selected = Field.Initial.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        var choices = (Field.Choices ?? []).ToList();
        choices.AddRange(selected.Where(v => !choices.Exists(c => c.Value == v)).Order(StringComparer.Ordinal).Select(v => (v, v)));
        if (Field.IsOrdered)
        {
            var order = new OrderPicker(choices.Select(c => (c.Value, L.T(c.Label), string.Empty, selected.Contains(c.Value))));
            order.Changed += OnChanged;
            AddLabeled(order);
            return () => string.Join(",", order.Picked);
        }

        if (Field.Guests is not null || choices.Count > MaxInlineChoices)
        {
            var picker = new CheckPicker(PickItem.From(choices, Field.Guests, selected), Field.Guests is not null);
            picker.Changed += OnChanged;
            AddLabeled(picker);
            return () => picker.Value;
        }

        var panel = new WrapPanel();
        var checks = choices.Select(c => (Box: new CheckBox
        {
            Content = L.T(c.Label), IsChecked = selected.Contains(c.Value), Margin = new Thickness(0, 0, 12, 0)
        }, c.Value)).ToList();
        foreach (var (box, _) in checks)
        {
            box.IsCheckedChanged += (_, _) => OnChanged();
            panel.Children.Add(box);
        }

        if (checks.Count == 0) panel.Children.Add(new TextBlock { Text = L.T("FormDialog_NoChoices"), Opacity = 0.7 });
        AddLabeled(panel);
        return () => string.Join(",", checks.Where(c => c.Box.IsChecked == true).Select(c => c.Value));
    }

    private Func<string> AddText()
    {
        var box = new TextBox { Text = Field.Initial };
        if (Field.Number is { } number) NumericText.Attach(box, number);
        return AddBox(box);
    }

    private Func<string> AddPassword()
    {
        var box = new TextBox { PasswordChar = '•' };
        TextInputOptions.SetIsSensitive(box, true);
        return AddBox(box);
    }

    private Func<string> AddMultiline()
    {
        var box = new TextBox
        {
            Text = Field.Initial, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 120,
            VerticalContentAlignment = VerticalAlignment.Top, FontFamily = AppFonts.MonoText
        };
        var read = AddBox(box);
        if (!Field.CanLoadFile) return read;

        var load = new Button { Content = L.T("FormDialog_LoadFile"), HorizontalAlignment = HorizontalAlignment.Left };
        load.Click += async (_, _) => await LoadFileAsync(box);
        Children.Add(load);
        return read;
    }

    private Func<string> AddBox(TextBox box)
    {
        box.TextChanged += (_, _) => OnChanged();
        AddLabeled(box);
        return () => box.Text ?? string.Empty;
    }

    /// <summary>적거나 고르는 칸 — 적는 동안에는 맞는 것만, 단추를 누르면 모두 보인다. 목록은 정해져 있거나 서버에서 찾아온다.</summary>
    private Func<string> AddSuggest()
    {
        var showAll = false;
        var box = new AutoCompleteBox
        {
            Text = Field.Initial, MinimumPrefixLength = 0, VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = Suggestion.From(Field.Choices ?? []),
            ItemFilter = (text, item) => showAll || item is Suggestion found && found.Matches(text ?? string.Empty),
            ItemTemplate = new FuncDataTemplate<Suggestion>((found, _) => new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Inlines = [new Run(found?.Value), new Run($"   {found?.Description}") { Foreground = RowDetailSheet.Brush("SubtleTextBrush"), FontSize = 12 }]
            })
        };
        box.TextChanged += (_, _) =>
        {
            showAll = false;
            OnChanged();
        };
        box.DropDownClosed += (_, _) => showAll = false;

        var (icon, tip) = Field.Suggest is null ? ("IconChevronDown", "Sec_ShowList") : ("IconSearch", "FormDialog_Refresh");
        var open = new Button
        {
            Classes = { "icon" }, [ToolTip.TipProperty] = L.T(tip), Margin = new Thickness(0, -4), // 글자 칸보다 커서 줄이 벌어지지 않게
            Content = new Avalonia.Controls.Shapes.Path { Classes = { "icon" }, Data = RowDetailSheet.Icon(icon), Width = 16, Height = 16 }
        };
        AutomationProperties.SetName(open, L.T(tip));
        open.Click += async (_, _) =>
        {
            if (Field.Suggest is not null && !await FindAsync(box)) return;
            showAll = true;
            box.IsDropDownOpen = true;
        };
        DockPanel.SetDock(open, Dock.Right);
        AddLabeled(new DockPanel { Children = { open, box } });
        _editor = box;
        return () => box.Text ?? string.Empty;
    }

    /// <summary>서버에서 찾아 목록을 채운다 — 찾은 것이 있으면 true.</summary>
    private async Task<bool> FindAsync(AutoCompleteBox box)
    {
        Problem = null;
        Note = L.T("FormDialog_Scanning");
        try
        {
            var found = await Field.Suggest!(_values());
            box.ItemsSource = Suggestion.From(found);
            Note = found.Count == 0 ? L.T("FormDialog_NothingFound") : Field.Hint;
            return found.Count > 0;
        }
        catch (Exception ex)
        {
            Note = Field.Hint;
            Problem = L.T("FormDialog_ScanFailed", ex.Message);
            return false;
        }
    }

    /// <summary>목록의 한 줄 — 고르면 값만 칸에 들어간다.</summary>
    private sealed record Suggestion(string Value, string Description)
    {
        public static List<Suggestion> From(IReadOnlyList<(string Value, string Description)> found) =>
            found.Select(f => new Suggestion(f.Value, L.T(f.Description))).ToList();

        /// <summary>적은 글이 들어 있는가 — 다 적었으면 더 권할 것이 없다.</summary>
        public bool Matches(string text) => !Value.Equals(text, StringComparison.OrdinalIgnoreCase) &&
            (Value.Contains(text, StringComparison.OrdinalIgnoreCase) || Description.Contains(text, StringComparison.OrdinalIgnoreCase));

        public override string ToString() => Value;
    }

    private async Task LoadFileAsync(TextBox box)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
        if (files.Count == 0) return;

        try
        {
            await using var stream = await files[0].OpenReadAsync();
            if (stream.CanSeek && stream.Length > MaxLoadBytes)
            {
                Problem = L.T("FormDialog_FileTooLarge");
                return;
            }

            using var reader = new StreamReader(stream);
            box.Text = await reader.ReadToEndAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = L.T("FormDialog_FileReadFailed", ex.Message);
        }
    }

    private void AddLabeled(Control editor)
    {
        _editor = editor;
        Children.Add(new TextBlock { Text = Label, Classes = { "label" } });
        Children.Add(editor);
    }

    private static TextBlock Small(IBrush? color)
    {
        var text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        if (color is null) text.Classes.Add("subtle");
        else text.Foreground = color;
        text.TextTrimming = TextTrimming.None;
        return text;
    }

    private static void Show(TextBlock line, string? text)
    {
        line.Text = text;
        line.IsVisible = !string.IsNullOrEmpty(text);
    }
}
