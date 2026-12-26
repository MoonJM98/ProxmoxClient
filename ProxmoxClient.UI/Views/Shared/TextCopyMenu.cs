using Avalonia.Controls;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     고를 수 있는 글을 길게 누르거나 오른쪽 단추로 누르면 뜨는 메뉴 — 고른 글을, 고른 것이 없으면 글 전체를 복사한다.
///     테마의 메뉴는 고른 글만 복사하는데, 손가락으로 누르면 고른 것이 풀려 늘 꺼져 있다.
/// </summary>
public sealed class TextCopyMenu : MenuFlyout
{
    public TextCopyMenu()
    {
        var copy = new MenuItem { Header = L.T("Common_Copy") };
        copy.Click += async (_, _) => await ClipboardHelper.SetTextAsync(Text);
        Items.Add(copy);
    }

    private string Text
    {
        get
        {
            var text = (SelectableTextBlock)Target!;
            if (text.SelectedText is { Length: > 0 } picked) return picked;

            return (text.Inlines is { Count: > 0 } parts ? parts.Text : text.Text) ?? string.Empty;
        }
    }
}
