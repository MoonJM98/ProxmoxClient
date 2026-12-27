using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     고를 수 있는 글을 길게 누르거나 오른쪽 단추로 누르면 뜨는 메뉴 — 고른 글을, 고른 것이 없으면 글 전체를 복사한다.
///     그 글이 웹 주소면 열 수도 있다. 테마의 메뉴는 고른 글만 복사하는데, 손가락으로 누르면 고른 것이 풀려 늘 꺼져 있다.
/// </summary>
public sealed class TextCopyMenu : MenuFlyout
{
    private readonly MenuItem _open = new() { Header = L.T("Tables_OpenAddress") };

    static TextCopyMenu()
    {
        // 대화상자는 같은 칸에 다음 글을 보인다 — 앞 글에서 누른 자리가 남으면 다음 글의 앞부분이 골라진 채로 뜬다
        TextBlock.TextProperty.Changed.AddClassHandler<SelectableTextBlock>((text, _) => text.SelectionStart = text.SelectionEnd = 0);
        // 손가락으로 끄는 것은 화면을 미는 것이다 — 그대로 두면 지나간 글이 골라진 채로 남는다
        InputElement.PointerMovedEvent.AddClassHandler<SelectableTextBlock>((_, e) => e.Handled |= e.Pointer.Type == PointerType.Touch, RoutingStrategies.Tunnel);
    }

    public TextCopyMenu()
    {
        var copy = new MenuItem { Header = L.T("Common_Copy") };
        copy.Click += async (_, _) => await ClipboardHelper.SetTextAsync(Text);
        _open.Click += async (_, _) => await WebLink.OpenAsync(WebLink.Parse(Text)!);
        Items.Add(copy);
        Items.Add(_open);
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

    protected override void OnOpening(CancelEventArgs args)
    {
        _open.IsVisible = WebLink.Parse(Text) is not null;
        base.OnOpening(args);
    }
}
