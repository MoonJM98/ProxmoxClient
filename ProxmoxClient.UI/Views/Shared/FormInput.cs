using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>입력 창의 한 칸 — 이름 · 입력 · 안내 · 문제(붉은 글)를 세로로 쌓는다.</summary>
internal sealed class FormInput : StackPanel
{
    private const long MaxLoadBytes = 256 * 1024;
    private const int MaxInlineChoices = 8;
    private static readonly TimeSpan PreviewWait = TimeSpan.FromMilliseconds(500);

    private readonly TextBlock _note = Small(null);
    private readonly TextBlock _problem = Small(RowDetailSheet.Brush("BrushErr"));
    private readonly Func<IReadOnlyDictionary<string, string>> _values;
    private readonly Func<string> _read;
    private Action<string>? _write;
    private Control? _editor;
    private CheckPicker? _guests;
    private PriorityPicker? _priorities;
    private NoticeBar? _notice;
    private List<(string Value, string Label)> _choices = [];
    private string? _choicesOf; // 선택지를 정한 다른 칸의 값
    private string _given; // 창이 채운 값 — 처음 값이거나 다른 칸을 따라 바뀐 값
    private int _previewTurn;

    /// <param name="values">지금 창에 적힌 값들 — 서버에서 찾아보는 칸이 쓴다.</param>
    public FormInput(FormField field, Func<IReadOnlyDictionary<string, string>> values)
    {
        Field = field;
        _values = values;
        Spacing = 4;
        _read = field.Kind switch
        {
            FormFieldKind.Section => AddSection(),
            FormFieldKind.Notice => AddNotice(),
            FormFieldKind.Bool => AddBool(),
            FormFieldKind.Choice when field.CanFind => AddSuggest(),
            FormFieldKind.Choice => AddChoice(),
            FormFieldKind.MultiChoice => AddMultiChoice(),
            FormFieldKind.Multiline => AddMultiline(),
            FormFieldKind.Password => AddPassword(),
            _ when field.HasPriorities => AddPriorities(),
            FormFieldKind.TagColors => AddTagColors(),
            _ when field.IsReadOnly => AddReadOnly(),
            _ when field.Suggest is not null || field.Choices is { Count: > 0 } => AddSuggest(),
            _ when field.Lookup is not null => AddLookup(field.Lookup),
            _ => AddText()
        };
        if (_editor is not null)
        {
            AutomationProperties.SetName(_editor, Label);
            // 칸을 떠날 때 형식이 틀렸으면 바로 알린다 — 비운 필수 칸은 [확인] 때 알린다
            _editor.LostFocus += (_, _) => Problem ??= IsNeeded ? FormatProblem() : null;
        }

        if (field.LiveHint is not null && !PlatformInfo.IsDesktop)
        {
            // 휴대폰에서 길면 접어 두고, 누르면 모두 보인다
            (_note.MaxLines, _note.TextTrimming) = (3, TextTrimming.CharacterEllipsis);
            _note.Tapped += (_, _) => _note.MaxLines = 0;
        }

        ShowNote(_notice is null ? field.Hint : null);
        Problem = field.Problem;
        Children.Add(_note);
        Children.Add(_problem);
        _given = _read();
        if (field.Preview is not null) _ = PreviewAsync(TimeSpan.Zero);
    }

    public FormField Field { get; }

    /// <summary>지금 필요한 칸인가(<see cref="FormField.VisibleWhen" />) — 아니면 보이지 않고 빈 값이다.</summary>
    public bool IsNeeded { get; private set; } = true;

    public string Value => !IsNeeded ? Field.Kind == FormFieldKind.Bool ? "0" : string.Empty
        : Field.Trim && Field.Kind != FormFieldKind.Password ? _read().Trim() : _read();

    /// <summary>사용자가 고친 칸인가 — 확인하려고 적는 이름은 내용이 아니다.</summary>
    public bool IsEdited => IsNeeded && !Field.IsConfirmation && _read() != _given;

    /// <summary>이 칸의 문제. null 이면 줄을 감춘다.</summary>
    public string? Problem
    {
        get => _problem.Text;
        set => Show(_problem, value);
    }

    private string Label => L.T(Field.LabelKey);

    public event Action? Changed;

    /// <summary>다른 칸에 채울 값이 생겼다(<see cref="FormField.Lookup" />·<see cref="FormField.FillOthers" />).</summary>
    public event Action<IReadOnlyDictionary<string, string>>? Filled;

    /// <summary>글자·고르기·여러 개 고르기 칸에 값을 채운다.</summary>
    public void Fill(string value)
    {
        if (value == _read()) return; // 사용자가 적은 그대로다

        _write?.Invoke(value);
        _given = _read();
    }

    /// <summary>필수·숫자 범위·형식을 본다. 맞으면 true.</summary>
    public bool Check()
    {
        Problem = !IsNeeded || !Field.IsInput ? null
            : Field.Required && Value.Length == 0
                ? L.T(Field.Kind is FormFieldKind.Choice or FormFieldKind.MultiChoice || Field.HasPriorities ? "FormDialog_RequiredPick" : "FormDialog_Required", Label)
            : FormatProblem();
        return Problem is null;
    }

    /// <summary>지금 값들로 다시 판단한다. 바뀌었으면 true.</summary>
    public bool UpdateNeeded(IReadOnlyDictionary<string, string> values)
    {
        var needed = Field.NoticeText is { } text ? (_notice!.Text = text(values)) is not null : Field.VisibleWhen?.Invoke(values) ?? true;
        if (needed == IsNeeded) return false;

        IsNeeded = needed;
        return true;
    }

    /// <summary>다른 칸의 값에 따라 달라지는 선택지·안내를 맞춘다.</summary>
    public void Follow(IReadOnlyDictionary<string, string> values)
    {
        var byUser = _read() != _given;
        if (Field.ChoicesFrom is { } from) UpdateChoices(from, values.GetValueOrDefault(from.Key, string.Empty));
        if (Field.LiveHint is { } hint) ShowNote(hint(values));
        if (Field.ChoiceNote is { } about && Value.Length > 0) ShowNote(about(Value));
        if (_guests is not null && Field.NodeKey is { } key) _guests.Node = values[key];
        if (_priorities is not null && Field.PrioritiesWhen is { } when) _priorities.HasPriorities = when(values);
        if (!byUser) _given = _read();
    }

    private string? FormatProblem()
    {
        return Value.Length == 0 ? null
            : Field.CanFind && Field.Choices!.All(c => c.Value != Value) ? L.T("Gs_PickFromList")
            : Field.Number?.Problem(Value) ?? Field.Check?.Invoke(Value);
    }

    public void FocusEditor()
    {
        _editor?.Focus();
    }

    private void OnChanged()
    {
        Problem = Value == Field.Initial ? Field.Problem : null;
        if (Field.Preview is not null) _ = PreviewAsync(PreviewWait);
        Changed?.Invoke();
        if (Field.FillOthers is { } fill) Filled?.Invoke(fill(_values()));
    }

    private async Task PreviewAsync(TimeSpan wait)
    {
        var turn = ++_previewTurn;
        await Task.Delay(wait);
        if (turn != _previewTurn) return; // 그사이 또 적었다

        var shown = Value.Length == 0 ? null : await Field.Preview!(Value);
        if (turn != _previewTurn) return;

        ShowNote(shown is { IsError: false } ? shown.Text : Field.Hint);
        if (shown is { IsError: true }) Problem = shown.Text;
    }

    private Func<string> AddSection()
    {
        Children.Add(new TextBlock { Text = Label, Classes = { "section" }, TextWrapping = TextWrapping.Wrap });
        return () => string.Empty;
    }

    private Func<string> AddNotice()
    {
        Children.Add(_notice = new NoticeBar { Text = $"{Label}\n{Field.Hint}".TrimEnd(), IsError = Field.IsBlocking });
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
        var combo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new FuncDataTemplate<string>((text, _) => ChoiceItem(text)),
            SelectionBoxItemTemplate = new FuncDataTemplate<string>((text, _) => ChoiceName(text))
        };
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
        _write = value =>
        {
            if (_choices.FindIndex(c => c.Value == value) is >= 0 and var index) combo.SelectedIndex = index; // 목록에 없으면 고른 것을 둔다
        };
        AddLabeled(combo);
        return () => combo.SelectedIndex >= 0 ? _choices[combo.SelectedIndex].Value : string.Empty;
    }

    /// <summary>항목의 이름 — 디스크처럼 긴 글도 끝까지.</summary>
    private static TextBlock ChoiceName(string? text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>펼친 목록의 항목 — 설명이 있으면 이름 아래에.</summary>
    private Control ChoiceItem(string? text)
    {
        var name = ChoiceName(text);
        if (text is null || Field.ChoiceNote is not { } note) return name;

        return new StackPanel
        {
            Children =
            {
                name, new TextBlock
                {
                    Text = note(_choices.First(c => L.T(c.Label) == text).Value), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap
                }
            }
        };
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
    private async void UpdateChoices(ChoiceSource from, string source)
    {
        if (source == _choicesOf) return;

        _choicesOf = source;
        var combo = (ComboBox)_editor!;
        var chosen = combo.SelectedIndex > 0 ? _read() : null;
        combo.SelectedIndex = -1;
        ShowNote(L.T("FormDialog_Scanning"));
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
        if (_read() != chosen) _given = _read();
        combo.IsEnabled = choices.Count > 1;
        if (source.Length == 0) combo.PlaceholderText = L.T("Gs_PickAboveFirst");
        ShowNote(Field.Hint);
        Problem = problem;
    }

    private Func<string> AddMultiChoice()
    {
        var selected = Field.Initial.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
        var choices = (Field.Choices ?? []).ToList();
        choices.AddRange(selected.Where(v => !choices.Exists(c => c.Value == v)).Order(StringComparer.Ordinal)
            .Select(v => (v, Field.Guests is null ? v : L.T("Dc2_GuestMissing", v))));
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
            if (Field.Guests is not null) _guests = picker;
            _write = picker.Pick;
            AddLabeled(picker);
            return () => picker.Value;
        }

        var panel = new WrapPanel();
        // 밑줄 하나는 단축 글자 표시로 읽혀 안 보인다
        var checks = choices.Select(c => (Box: new CheckBox
        {
            Content = L.T(c.Label).Replace("_", "__"), IsChecked = selected.Contains(c.Value), Margin = new Thickness(0, 0, 12, 0)
        }, c.Value)).ToList();
        foreach (var (box, _) in checks)
        {
            box.IsCheckedChanged += (_, _) => OnChanged();
            panel.Children.Add(box);
        }

        _write = value =>
        {
            var picked = value.Split(',');
            foreach (var check in checks) check.Box.IsChecked = picked.Contains(check.Value);
        };
        if (checks.Count == 0) panel.Children.Add(new TextBlock { Text = L.T("FormDialog_NoChoices"), Classes = { "dim" } });
        AddLabeled(panel);
        return () => string.Join(",", checks.Where(c => c.Box.IsChecked == true).Select(c => c.Value));
    }

    private Func<string> AddPriorities()
    {
        _priorities = new PriorityPicker(Field.Choices ?? [], Field.Initial);
        _priorities.Changed += OnChanged;
        AddLabeled(_priorities);
        return () => _priorities.Value;
    }

    private Func<string> AddTagColors()
    {
        var colors = new TagColorEditor(Field.Initial);
        colors.Changed += OnChanged;
        AddLabeled(colors);
        _editor = null; // 줄 안의 칸을 오가는 동안에는 문제를 알리지 않는다
        return () => colors.Value;
    }

    private Func<string> AddReadOnly()
    {
        Children.Add(CopyBox.Create(Field.LabelKey, Field.Initial));
        return () => Field.Initial;
    }

    private Func<string> AddText()
    {
        var box = new TextBox { Text = Field.Initial, PlaceholderText = Field.Placeholder };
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
            Text = Field.Initial, AcceptsReturn = true, [!HeightProperty] = TextScale.Size(20 * Field.Rows + 20),
            // 손으로 적는 글(메모 등)은 긴 줄이 옆으로 숨지 않게 접는다
            TextWrapping = Field.CanLoadFile ? TextWrapping.NoWrap : TextWrapping.Wrap,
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
        _write = value => box.Text = value;
        AddLabeled(box);
        return () => box.Text ?? string.Empty;
    }

    private Func<string> AddLookup(FormLookup lookup)
    {
        var box = new TextBox { Text = Field.Initial };
        var ask = new Button { Content = L.T(lookup.LabelKey), Margin = new Thickness(8, 0, 0, 0) };
        ask.Click += async (_, _) => await AskAsync(ask, lookup);
        box.TextChanged += (_, _) =>
        {
            ShowNote(Field.Hint); // 앞의 답은 다른 값의 것이다
            OnChanged();
        };
        _write = value => box.Text = value;
        Grid.SetColumn(ask, 1);
        AddLabeled(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { box, ask } });
        _editor = box;
        return () => box.Text ?? string.Empty;
    }

    private async Task AskAsync(Button ask, FormLookup lookup)
    {
        if (!Check()) return;

        var asked = Value;
        ask.IsEnabled = false;
        ShowNote(L.T("FormDialog_Scanning"));
        try
        {
            var answer = await lookup.Ask(_values());
            if (Value != asked) return;

            Filled?.Invoke(answer.Fill);
            ShowNote(answer.Note ?? Field.Hint, answer.IsWarning);
        }
        catch (Exception ex)
        {
            if (Value != asked) return;

            ShowNote(Field.Hint);
            Problem = ErrorText.Describe(ex);
        }
        finally
        {
            ask.IsEnabled = true;
        }
    }

    /// <summary>적거나 고르는 칸 — 목록은 정해져 있거나, 펼칠 때 서버에서 찾아온다.</summary>
    private Func<string> AddSuggest()
    {
        SuggestBox box = null!;
        box = new SuggestBox(Field.Suggest is null ? null : () => FindAsync(box)) { Text = Field.Initial };
        box.Fill(Field.Choices ?? []);
        if (Field.CanFind)
        {
            box.Placeholder = L.T(Field.Choices!.Count == 0 ? "FormDialog_NoChoices" : "Gs_FindOrPick");
            if (Field is { Initial: "", Required: true, Choices: [var only] }) box.Text = only.Value; // 하나뿐이면 고른 것과 같다
        }

        box.TextChanged += OnChanged;
        _write = value => box.Text = value;
        AddLabeled(box);
        _editor = box.Editor;
        return () => box.Text;
    }

    /// <summary>지금 창에 적힌 값들로 서버에서 찾아 목록을 채운다 — 찾은 것이 있으면 true.</summary>
    private async Task<bool> FindAsync(SuggestBox box)
    {
        Problem = null;
        ShowNote(L.T("FormDialog_Scanning"));
        try
        {
            var found = await Field.Suggest!(_values());
            box.Fill(found);
            ShowNote(found.Count == 0 ? L.T("FormDialog_NothingFound") : Field.Hint);
            return found.Count > 0;
        }
        catch (Exception ex)
        {
            ShowNote(Field.Hint);
            Problem = L.T("FormDialog_ScanFailed", ErrorText.Describe(ex));
            return false;
        }
    }

    private async Task LoadFileAsync(TextBox box)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false });
        if (files.Count == 0) return;

        try
        {
            await using var stream = await files[0].OpenReadAsync();
            if (stream.CanSeek && stream.Length > MaxLoadBytes) Problem = L.T("FormDialog_FileTooLarge");
            else Load(box, await new StreamReader(stream).ReadToEndAsync());
        }
        catch (Exception ex) // 안드로이드의 파일 오류는 IOException 이 아니다
        {
            Problem = L.T("FormDialog_FileReadFailed", ex.Message);
        }

        if (Problem is not null) Dispatcher.UIThread.Post(_problem.BringIntoView, DispatcherPriority.Loaded); // 화면 아래에 가려져 있을 수 있다
    }

    private void Load(TextBox box, string text)
    {
        Problem = Field.Check?.Invoke(text); // 잘못 고른 파일(개인 키 등)이면 적어 둔 글을 그대로 둔다
        if (Problem is null) box.Text = Field.AppendsFile && box.Text is { Length: > 0 } before ? $"{before.TrimEnd()}\n{text}" : text;
    }

    private void AddLabeled(Control editor)
    {
        _editor = editor;
        Children.Add(new TextBlock { Text = Label, Classes = { "label" } });
        Children.Add(editor);
    }

    private void ShowNote(string? text, bool isWarning = false)
    {
        Show(_note, text);
        if (isWarning) _note.Foreground = RowDetailSheet.Brush("BrushWarn");
        else _note.ClearValue(TextBlock.ForegroundProperty);
    }

    private static TextBlock Small(IBrush? color)
    {
        var text = color is null
            ? new TextBlock { Classes = { "subtle" } }
            : new SelectableTextBlock { Foreground = color, [KeyboardNavigation.IsTabStopProperty] = false };
        text[!TextBlock.FontSizeProperty] = TextScale.Font(12);
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None;
        return text;
    }

    private static void Show(TextBlock line, string? text)
    {
        line.Text = text;
        line.IsVisible = !string.IsNullOrEmpty(text);
    }
}
