using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>적거나 고르는 칸 — 적는 동안에는 맞는 것만, 단추를 누르면 모두 보인다. 고르면 값만 적힌다.</summary>
internal sealed class SuggestBox : Grid
{
    private readonly AutoCompleteBox _box = new()
    {
        MinimumPrefixLength = 0, VerticalAlignment = VerticalAlignment.Center,
        ItemTemplate = new FuncDataTemplate<Item>((item, _) => item?.Create())
    };
    private bool _showAll;

    /// <param name="find">단추를 누를 때 목록을 채우는 일 — 보일 것이 없으면 false.</param>
    public SuggestBox(Func<Task<bool>>? find = null)
    {
        _box.ItemFilter = (text, item) => _showAll || item is Item found && found.Matches(text ?? string.Empty);
        _box.TextChanged += (_, _) =>
        {
            _showAll = false;
            TextChanged?.Invoke();
        };
        _box.DropDownClosed += (_, _) => _showAll = false;

        var (icon, tip) = find is null ? ("IconChevronDown", "FormDialog_ShowList") : ("IconSearch", "FormDialog_Refresh");
        var open = new Button
        {
            Classes = { "icon" }, [ToolTip.TipProperty] = L.T(tip), Margin = new Thickness(0, -4), // 글자 칸보다 커서 줄이 벌어지지 않게
            Content = new Avalonia.Controls.Shapes.Path { Classes = { "icon" }, Data = RowDetailSheet.Icon(icon), [!WidthProperty] = TextScale.Size(16), [!HeightProperty] = TextScale.Size(16) }
        };
        AutomationProperties.SetName(open, L.T(tip));
        open.Click += async (_, _) =>
        {
            if (find is not null && !await find()) return;

            _showAll = true;
            _box.IsDropDownOpen = true;
        };
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        SetColumn(open, 1);
        Children.AddRange([_box, open]);
    }

    public event Action? TextChanged;

    /// <summary>글자를 적는 칸.</summary>
    public Control Editor => _box;

    public string Text
    {
        get => _box.Text ?? string.Empty;
        set => _box.Text = value;
    }

    /// <summary>비었을 때 흐리게 보이는 글.</summary>
    public string Placeholder
    {
        set => _box.PlaceholderText = value;
    }

    /// <summary>목록을 바꾼다(값, 설명) — 적힌 글은 목록에 없어도 그대로 둔다.</summary>
    public void Fill(IEnumerable<(string Value, string Label)> choices)
    {
        _box.ItemsSource = choices.Select(choice => new Item(choice.Value, L.T(choice.Label))).ToList();
    }

    private sealed record Item(string Value, string Label)
    {
        /// <summary>적은 글이 들어 있는가 — 다 적었으면 더 권할 것이 없다.</summary>
        public bool Matches(string text) => !Value.Equals(text, StringComparison.OrdinalIgnoreCase) &&
            (Value.Contains(text, StringComparison.OrdinalIgnoreCase) || Label.Contains(text, StringComparison.OrdinalIgnoreCase));

        public Control Create()
        {
            var note = Label.StartsWith(Value, StringComparison.Ordinal) ? Label[Value.Length..] : $"   {Label}"; // "vmbr1 · 꺼짐" 처럼 값이 든 설명도 있다
            return new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Inlines = [new Run(Value), new Run(note) { Foreground = RowDetailSheet.Brush("SubtleTextBrush"), [!TextBlock.FontSizeProperty] = TextScale.Font(12) }]
            };
        }

        public override string ToString() => Value;
    }
}
