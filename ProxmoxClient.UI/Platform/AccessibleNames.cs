using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Views.Files;

namespace ProxmoxClient.UI.Platform;

/// <summary>
///     화면 낭독기(TalkBack·VoiceOver·내레이터)가 읽을 이름 — 아이콘만 있는 단추, 이름이 옆에 따로 적힌 입력 칸, 상태를 색으로만
///     보이는 목록 줄은 그대로 두면 읽지 못한다. 화면마다 적지 않아도 되도록 여기서 한꺼번에 정한다(화면이 직접 정한 이름은 그대로).
/// </summary>
public static class AccessibleNames
{
    private static bool _installed;

    public static void Install()
    {
        if (_installed) return;

        _installed = true;
        ToolTip.TipProperty.Changed.AddClassHandler<Control>((control, e) => NameByTip(control, e.OldValue as string));
        OnLoaded<Button>(button => NameByTip(button)); // 툴팁보다 나중에 글자를 넣은 단추
        OnLoaded<MenuItem>(item => NameByTip(item));
        OnLoaded<TextBox>(NameInput);
        OnLoaded<ComboBox>(NameInput);
        OnLoaded<AutoCompleteBox>(NameInput);
        OnLoaded<NumericUpDown>(NameInput);
        OnLoaded<Slider>(NameInput);
        OnLoaded<ToggleButton>(NameToggle);
        OnLoaded<Button>(NameSplitArrow);
        // 위 막대의 뒤로 가기는 NavigationPage 가 바뀔 때마다 영어로 적는다
        AutomationProperties.NameProperty.Changed.AddClassHandler<Button>((button, e) =>
        {
            if (e.NewValue is "Go back") AutomationProperties.SetName(button, Localization.L.T("Console_Back"));
        });
        // 스크롤 막대·슬라이더의 부품은 읽지 않는다
        OnLoaded<RepeatButton>(part =>
        {
            if (part.TemplatedParent is RangeBase) AutomationProperties.SetAccessibilityView(part, AccessibilityView.Raw);
        });
        StyledElement.DataContextProperty.Changed.AddClassHandler<Button>((row, _) =>
        {
            if (row.Classes.Contains("row")) NameRow(row);
        });
        StyledElement.DataContextProperty.Changed.AddClassHandler<ListBoxItem>((row, _) => NameRow(row));
        StyledElement.DataContextProperty.Changed.AddClassHandler<DataGridRow>((row, _) => NameRow(row));
    }

    private static void OnLoaded<T>(Action<T> name) where T : Control
    {
        Control.LoadedEvent.AddClassHandler<T>((control, _) => name(control), RoutingStrategies.Direct);
    }

    /// <summary>
    ///     그림만 있는 단추는 툴팁(길게 누르면 뜨는 이름)이 이름이다. 글자가 보이면 그 글자를 읽고 툴팁은 설명으로 넘긴다 —
    ///     '한 번 누르면 …' 이 Ctrl·Alt·Shift 의 이름이 되지 않게. 화면이 직접 정한 이름은 그대로.
    /// </summary>
    private static void NameByTip(Control control, string? oldTip = null)
    {
        if (ToolTip.GetTip(control) is not string { Length: > 0 } tip) return;

        var hasWords = ((control as MenuItem)?.Header ?? (control as ContentControl)?.Content) is string text && text.Any(char.IsLetter);
        if (hasWords) AutomationProperties.SetHelpText(control, tip);
        var name = AutomationProperties.GetName(control);
        if (string.IsNullOrEmpty(name) || name == tip || name == oldTip) AutomationProperties.SetName(control, hasWords ? null : tip);
    }

    private static bool IsNamed(Control control)
    {
        return !string.IsNullOrEmpty(AutomationProperties.GetName(control)) || AutomationProperties.GetLabeledBy(control) is not null;
    }

    /// <summary>
    ///     입력 칸 — 앞에 적힌 이름표와 잇는다(Android 는 이름이 아니라 이 연결로 읽는다). 이름표가 없으면 안내 글자,
    ///     그것도 없으면(터미널·콘솔의 키 입력 칸) 화면 제목.
    /// </summary>
    private static void NameInput(Control input)
    {
        // 툴팁은 긴 설명이라 이름표가 먼저다
        if (IsNamed(input) && AutomationProperties.GetName(input) != ToolTip.GetTip(input) as string) return;

        var hint = (input as TextBox)?.PlaceholderText ?? (input as ComboBox)?.PlaceholderText;
        if (LabelBefore(input, !string.IsNullOrEmpty(hint)) is { } label)
        {
            AutomationProperties.SetName(input, null);
            AutomationProperties.SetLabeledBy(input, label);
        }
        else if (!IsNamed(input))
        {
            AutomationProperties.SetName(input,
                string.IsNullOrEmpty(hint) ? input.FindAncestorOfType<ContentPage>()?.Header as string : hint);
        }
    }

    /// <summary>같은 줄이나 위쪽에서 이 칸보다 먼저 나오는 글자 — 이름표 모양이 있으면 그것을 고른다.</summary>
    private static TextBlock? LabelBefore(Control input, bool labelOnly = false)
    {
        // 콤보·숫자 칸 안의 글 칸은 바깥 칸의 이름을 쓴다
        Visual inner = input.TemplatedParent as Control ?? input;
        foreach (var outer in inner.GetVisualAncestors().Take(5))
        {
            if (outer is Panel panel)
            {
                var before = panel.Children.TakeWhile(c => c != inner)
                    .SelectMany(c => c is Panel group ? group.Children : [c]).OfType<TextBlock>()
                    .Where(t => t.IsVisible && t.Text?.Any(char.IsLetter) == true).ToList();
                var label = before.LastOrDefault(t => t.Classes.Contains("FieldLabel") || t.Classes.Contains("label"));
                if ((label ?? (labelOnly ? null : before.LastOrDefault())) is { } found) return found;
            }

            inner = outer;
        }

        return null;
    }

    /// <summary>글자 없는 스위치·체크 칸(옆의 글자가 이름 노릇) — 같은 줄(부모·조부모)의 첫 글자를 이름으로.</summary>
    private static void NameToggle(ToggleButton toggle)
    {
        if (IsNamed(toggle) || toggle.Content is string { Length: > 0 } ||
            (toggle.Content as Control)?.GetSelfAndLogicalDescendants().OfType<TextBlock>().Any() == true) return;

        // 표 칸의 체크(예: 템플릿 열) — 열 머리글이 이름
        if (DataGridColumn.GetColumnContainingElement(toggle)?.Header is string { Length: > 0 } header)
        {
            AutomationProperties.SetName(toggle, header);
            return;
        }

        var beside = toggle.GetVisualAncestors().Take(2).OfType<Panel>()
            .SelectMany(p => p.GetVisualDescendants().OfType<TextBlock>())
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Text));
        AutomationProperties.SetName(toggle, (beside ?? LabelBefore(toggle))?.Text);
    }

    /// <summary>분할 단추의 화살표 쪽(메뉴 열기) — 글자 없는 템플릿 부품.</summary>
    private static void NameSplitArrow(Button button)
    {
        if (button.TemplatedParent is not SplitButton split || IsNamed(button) || button.Content is string { Length: > 0 }) return;

        var owner = AutomationProperties.GetName(split) is { Length: > 0 } name ? name : split.Content as string;
        AutomationProperties.SetName(button, owner is { Length: > 0 }
            ? Localization.L.T("Common_MoreOf", owner)
            : Localization.L.T("Common_More"));
    }

    /// <summary>목록 한 줄 — 게스트·노드·저장소·작업은 점 색으로만 보이는 상태를 넣는다(상태가 바뀌면 이름도 바뀐다).</summary>
    private static void NameRow(Control row)
    {
        var text = row.DataContext switch
        {
            TableRow table => table.ToString(),
            HardwareRow hardware => $"{hardware.Header}, {hardware.Display}",
            GuestFileRow file => $"{file.Name}, {file.SizeText}",
            _ => null
        };
        if (text is not null) AutomationProperties.SetName(row, text);

        Binding[]? parts = row.DataContext switch
        {
            PveResource => [new(nameof(PveResource.Name)), Status(Conv.StatusName), new(nameof(PveResource.VmId)), new(nameof(PveResource.Node))],
            PveNode => [new(nameof(PveNode.Node)), Status(Conv.StatusName)],
            PveStorage => [new(nameof(PveStorage.Storage)), Status(Conv.StatusName), new(nameof(PveStorage.Node))],
            PveTask => [new() { Converter = Conv.TaskTitle }, Status(Conv.TaskStatusName), new(nameof(PveTask.Node))],
            _ => null
        };
        if (parts is null) return;

        row.Bind(AutomationProperties.NameProperty, new MultiBinding
        {
            Bindings = [..parts],
            Converter = new FuncMultiValueConverter<object?, string>(values => string.Join(", ", values))
        });

        static Binding Status(IValueConverter name) => new("Status") { Converter = name };
    }
}
