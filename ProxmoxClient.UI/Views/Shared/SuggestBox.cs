using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>고르거나 직접 적는 칸 — 펼친 목록에는 설명도 나오고, 고르면 값만 적힌다.</summary>
internal sealed class SuggestBox : ComboBox
{
    private sealed record Item(string Value, string Label)
    {
        public override string ToString() => Value;
    }

    public SuggestBox()
    {
        IsEditable = true;
        ItemTemplate = new FuncDataTemplate<Item>((item, _) => new TextBlock { Text = item?.Label });
    }

    public event Action? TextChanged;

    protected override Type StyleKeyOverride => typeof(ComboBox);

    /// <summary>목록을 바꾼다 — 적힌 글은 목록에 없어도 그대로 둔다.</summary>
    public void Fill(IEnumerable<(string Value, string Label)> choices)
    {
        var text = Text;
        ItemsSource = choices.Select(choice => new Item(choice.Value, choice.Label)).ToList();
        Text = text;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) TextChanged?.Invoke();
    }
}
