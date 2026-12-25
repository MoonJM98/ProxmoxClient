using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Guest.Hardware;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Create;

/// <summary>
///     마법사 단계 화면을 채우는 도우미 — 칸마다 읽기(get)·쓰기(set)를 받아 입력을 바로 모델에 반영한다.
///     <c>check</c> 는 그 칸의 문제(없으면 null) — 칸을 떠날 때 칸 아래에 보이고, 고치면 바로 사라진다.
///     <c>rebuild</c> 를 켠 칸은 값이 바뀌면 단계를 다시 그린다(OS 유형처럼 다른 칸에 영향을 주는 값).
///     고급(advanced) 칸은 화면 아래 "고급" 이 켜졌을 때만 그린다.
///     칸은 모두 한 열로 쌓는다(칸 이름 · 입력 · 힌트) — 412px 폭에서도 잘리지 않는다.
/// </summary>
internal sealed class WizardPage(StackPanel panel, bool showAdvanced, bool showProblems, WizardView view)
{
    private Action? _edited;

    public WizardView Window { get; } = view;

    /// <summary>고급이라 그리지 않은 칸에 고칠 것이 있다.</summary>
    public bool HidesProblem { get; private set; }

    private bool Skip(bool advanced, Func<string?>? check = null)
    {
        if (!advanced || showAdvanced) return false;

        HidesProblem |= check?.Invoke() is not null;
        return true;
    }

    private HardwareInput.Row Row(string labelKey, Control input, string? hint)
    {
        var row = new HardwareInput.Row(Loc.T(labelKey), input, hint) { Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(row);
        return row;
    }

    private void Set<T>(Func<T> get, Action<T> set, T value)
    {
        if (EqualityComparer<T>.Default.Equals(get(), value)) return;

        set(value);
        _edited?.Invoke();
        Window.OnEdited();
    }

    private void Input(string labelKey, TextBox box, Func<string> get, Action<string> set, string? hint, Func<string?>? check)
    {
        box.Text = get();
        var row = Row(labelKey, box, hint);
        box.TextChanged += (_, _) =>
        {
            Set(get, set, box.Text ?? string.Empty);
            if (row.Problem is not null) row.Problem = check!();
        };
        if (check is null) return;

        box.LostFocus += (_, _) => row.Problem = check();
        if (showProblems) row.Problem = check();
    }

    public void Section(string labelKey)
    {
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T(labelKey), Classes = { "section" }, Margin = new Thickness(0, 12, 0, 4)
        });
    }

    /// <summary>한 번 읽을 설명 — 폼을 늘이지 않게 칸 위의 작은 글씨로 둔다.</summary>
    public void Note(string text)
    {
        panel.Children.Add(new TextBlock
        {
            Text = text, Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = TextScale.Font(13),
            Margin = new Thickness(0, 0, 0, 10)
        });
    }

    public void Text(string labelKey, Func<string> get, Action<string> set, string? hint = null, bool advanced = false,
        Func<string?>? check = null)
    {
        if (!Skip(advanced, check)) Input(labelKey, new TextBox(), get, set, hint, check);
    }

    /// <summary>숫자 칸 — 다른 글자는 들어가지 않고 휴대폰에는 숫자 키보드가 뜬다.</summary>
    public void Number(string labelKey, Func<string> get, Action<string> set, string? hint = null, bool advanced = false,
        Func<string?>? check = null, bool decimals = false)
    {
        if (!Skip(advanced, check)) Input(labelKey, HardwareInput.Numeric(decimals), get, set, hint, check);
    }

    public void Password(string labelKey, Func<string> get, Action<string> set, Func<string?>? check = null)
    {
        Input(labelKey, new TextBox { PasswordChar = '•', [TextInputOptions.ContentTypeProperty] = TextInputContentType.Password },
            get, set, null, check);
    }

    /// <summary>SSH 공개 키 — 한 줄에 하나씩 적거나 파일에서 불러온다.</summary>
    public void SshKeys(string labelKey, Func<string> get, Action<string> set, string hint)
    {
        Field(new FormField { Key = labelKey, LabelKey = labelKey, Kind = FormFieldKind.Multiline, Initial = get(), Hint = hint,
            Trim = false, AppendsFile = true, Check = WizardChecks.SshKeys }, get, set);
    }

    /// <summary>입력 창에서 쓰는 칸을 그대로 둔다.</summary>
    private void Field(FormField field, Func<string> get, Action<string> set)
    {
        var input = new FormInput(field, () => new Dictionary<string, string>()) { Margin = new Thickness(0, 0, 0, 10) };
        if (input.Value != get()) set(input.Value); // 하나뿐이라 골라 둔 것
        input.Changed += () => Set(get, set, input.Value);
        if (showProblems && !input.Check()) field.Problem = input.Problem; // 고칠 때까지 남긴다
        panel.Children.Add(input);
    }

    /// <summary>적는 동안 함께 바뀌는 한 줄 — 셈할 수 없으면 비운다.</summary>
    public void Live(Func<string?> text)
    {
        var line = new TextBlock { Text = text(), Margin = new Thickness(0, 0, 0, 10) };
        _edited += () => line.Text = text();
        panel.Children.Add(line);
    }

    public void Check(string labelKey, Func<bool> get, Action<bool> set, string? hint = null, bool advanced = false,
        bool rebuild = false, bool enabled = true)
    {
        if (Skip(advanced)) return;
        var box = new CheckBox { IsChecked = get(), IsEnabled = enabled, Margin = new Thickness(0, 4, 0, 0) };
        box.IsCheckedChanged += (_, _) =>
        {
            Set(get, set, box.IsChecked == true);
            if (rebuild) Window.Rebuild();
        };
        Row(labelKey, box, hint);
    }

    /// <summary>선택 칸 — 목록에 없는 현재 값도 잃지 않게 그대로 넣는다.</summary>
    public void Choice(string labelKey, IReadOnlyList<(string Value, string Label)> choices, Func<string> get,
        Action<string> set, string? hint = null, bool advanced = false, bool rebuild = false)
    {
        if (Skip(advanced)) return;
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        ComboChoices.Fill(combo, choices);
        ComboChoices.Select(combo, get());
        // 빈 값이 목록에 없으면 콤보는 첫 항목을 보여 준다 — 보이는 값과 모델이 어긋나지 않게 맞춘다
        if (ComboChoices.Selected(combo) is { Length: > 0 } shown && shown != get()) set(shown);
        combo.SelectionChanged += (_, _) =>
        {
            var value = ComboChoices.Selected(combo);
            if (value == get()) return;
            Set(get, set, value);
            if (rebuild) Window.Rebuild();
        };
        Row(labelKey, combo, hint);
    }

    /// <summary>태그 — 옵션의 태그 편집과 같은 칸(있는 태그는 고르고 없는 태그는 적는다). 고급에 둔다.</summary>
    public void Tags(Func<string> get, Action<string> set)
    {
        if (Skip(advanced: true, () => WizardChecks.Tags(get()))) return;

        var editor = OptionEditors.Tags("tags");
        List<FormInput> inputs = [];
        IReadOnlyDictionary<string, string> Values() => inputs.ToDictionary(input => input.Field.Key, input => input.Value);
        inputs = editor.Fields(get(), new Dictionary<string, string>()).Select(field => new FormInput(field, Values)).ToList();
        foreach (var input in inputs)
        {
            input.Margin = new Thickness(0, 0, 0, 10);
            input.Changed += () => Set(get, set, editor.Build(Values(), string.Empty)["tags"].Replace(";", ", "));
            panel.Children.Add(input);
        }

        if (showProblems) inputs[0].Problem = WizardChecks.Tags(get()); // 다시 그리면 적었던 태그도 고른 것으로 나온다
    }

    /// <summary>ISO·CT 템플릿 고르기 — 이름 일부로 찾는다. 없으면 이 자리에서 노드의 저장소로 받거나 올린다(저장소 화면과 같은 작업).</summary>
    public void File(string labelKey, Func<WizardData> current, string content, Func<string> get, Action<string> set)
    {
        var data = current();
        var files = data.Files(content);
        Field(new FormField { Key = labelKey, LabelKey = labelKey, Kind = FormFieldKind.Choice, CanFind = true, Required = true, Initial = get(), Choices = files,
            Hint = data.ContentPending ? Loc.T("StorageGraph_Loading") : files.Count == 0 ? Loc.T(content == "iso" ? "Wz_NoIso" : "Wz_NoTemplate") : null }, get, set);

        var menu = new MenuFlyout();
        foreach (var (storage, actions) in data.Downloads(content))
        {
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = storage }, IsEnabled = false }); // 글자로 넣으면 밑줄이 사라진다
            foreach (var action in actions)
            {
                var item = new MenuItem { Header = Loc.T(action.LabelKey) };
                item.Click += async (_, _) => await DownloadAsync(current, content, action, get, set);
                menu.Items.Add(item);
            }
        }

        if (menu.Items.Count == 0) return;

        var button = new Button
        {
            Content = Loc.T("Guest2_GetFile"), Flyout = menu, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 10)
        };
        IconAssist.SetIcon(button, HardwareInput.Resource("IconDownload") as Geometry);
        IconAssist.SetDropdown(button, true);
        panel.Children.Add(button);
    }

    /// <summary>받는 동안에도 다른 칸을 채울 수 있다. 끝나면 목록을 다시 읽고 받은 파일을 고른다.</summary>
    private async Task DownloadAsync(Func<WizardData> current, string content, TableAction action, Func<string> get, Action<string> set)
    {
        var data = current();
        var step = Window.CurrentStepKey;
        var before = data.Files(content);
        Window.SetStatus(Loc.T("Guest2_GettingFile"));
        Window.FollowTasks();
        try
        {
            var result = await ActionRunner.RunAsync(action, null, Window) ?? string.Empty;
            if (result.Length > 0) await data.LoadContentAsync();
            if (data != current()) return; // 받는 동안 노드를 바꿨다

            var here = Window.CurrentStepKey == step;
            var added = data.Files(content).Except(before).Select(f => f.Value).FirstOrDefault();
            if (added is not null && (here || get().Length == 0)) Set(get, set, added);
            if (!here) return; // 다른 단계에서 다시 그리면 입력 중인 칸의 키보드가 닫힌다. 결과는 작업 알림이 알린다

            Window.Rebuild();
            Window.SetStatus(added is null ? result : string.Empty);
        }
        catch (Exception ex)
        {
            Window.SetStatus(ErrorText.Describe(ex), isProblem: true);
        }
    }

    public void Button(string labelKey, Action onClick)
    {
        var button = new Button
        {
            Content = Loc.T(labelKey), HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 10), MinWidth = 120
        };
        button.Click += (_, _) =>
        {
            Window.OnEdited();
            onClick();
        };
        panel.Children.Add(button);
    }

    /// <summary>확인 단계 — 단계마다 고른 내용 한 줄. 서버로 보내는 값(웹 UI 의 Confirm 탭)은 고급에 둔다.</summary>
    public void Summary(IReadOnlyDictionary<string, string> values)
    {
        foreach (var (label, value) in Window.Summaries) SummaryRow(label, value);
        if (!showAdvanced) return;

        Section("Guest2_ServerValues");
        foreach (var (key, value) in values.OrderBy(kv => kv.Key, StringComparer.Ordinal)) SummaryRow(key, value);
    }

    private void SummaryRow(string label, string value)
    {
        var name = new TextBlock { Text = label, Classes = { "subtle" }, [!TextBlock.FontSizeProperty] = TextScale.Font(13), [!Layoutable.WidthProperty] = TextScale.Size(120), TextWrapping = TextWrapping.Wrap };
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(text, 1);
        panel.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 4), Children = { name, text } });
    }
}
