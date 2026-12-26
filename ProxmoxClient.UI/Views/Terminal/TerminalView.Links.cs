using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     링크 — 마우스로 가리키면 밑줄이 생기고, 잠시 두면 곁에 [주소 복사][열기]가 뜬다. Ctrl(맥 ⌘)을 누르고 누르면 바로 열린다.
///     손가락으로 누르는 것은 TerminalView.Touch.cs.
/// </summary>
public sealed partial class TerminalView
{
    private static readonly Cursor TextCursor = new(StandardCursorType.Ibeam);
    private static readonly Cursor LinkCursor = new(StandardCursorType.Hand);
    private static readonly Cursor PlainCursor = new(StandardCursorType.Arrow);

    /// <summary>마우스가 링크 위에 이만큼 멈춰 있으면 막대를 띄운다 — 지나갈 때는 띄우지 않는다.</summary>
    private const int LinkBarMs = 400;

    private Border? _linkBar;
    private TextBlock _linkAddress = null!;
    private TerminalBuffer.Link? _barLink; // 막대를 띄운 링크
    private double _linkBarX;
    private int _hover; // 마우스가 움직인 횟수

    private Point? _pointer; // 마우스가 있는 곳(화면 밖이면 null)
    private KeyModifiers _modifiers; // 누르고 있는 수식키
    private TerminalBuffer.Link? _link; // 가리키는 링크
    private TerminalBuffer.Link? _pressedLink;

    /// <summary>누르고 있으면 링크를 여는 키.</summary>
    private static KeyModifiers LinkModifier => PlatformInfo.HasCommandKey ? KeyModifiers.Meta : KeyModifiers.Control;

    private TerminalBuffer.Link? LinkAt(Point pos)
    {
        lock (Buffer.Gate) return Buffer.LinkAt(CellAt(pos));
    }

    /// <summary>마우스가 가리키는 것에 맞춘다 — 스크롤 막대, 링크, 고를 수 있는 글.</summary>
    private void UpdatePointer()
    {
        if (_barLink is not null && _pointer is { } over && _linkBar!.Bounds.Contains(over)) return; // 막대를 누르러 왔다

        var overBar = _pointer is { } p && ScrollThumb is { } thumb && p.X >= thumb.Left;
        var link = _pointer is { } at && !overBar ? LinkAt(at) : null;
        _surface.Cursor = link is not null && _modifiers == LinkModifier ? LinkCursor : overBar || ProgramHasMouse(_modifiers) ? PlainCursor : TextCursor;
        if (link == _link && overBar == _overBar) return;

        _overBar = overBar;
        _link = link;
        HideLinkBar();
        _surface.InvalidateVisual();
    }

    /// <summary>마우스가 링크 위에 멈췄으면 막대를 띄운다.</summary>
    private async void OfferLink()
    {
        var hover = ++_hover;
        if (_link is null || _barLink is not null || _modifiers == LinkModifier) return;

        await Task.Delay(LinkBarMs);
        if (hover != _hover || _link is not { } link || _pointer is not { } at) return;

        if (_linkBar is null) _overlay.Children.Add(_linkBar = BuildLinkBar());
        _barLink = link;
        _linkBarX = at.X - 20;
        _linkAddress.Text = link.Address.AbsoluteUri;
        _linkAddress.IsVisible = link.IsHidden; // 보이는 글과 다른 주소면 어디로 가는지 보인다
        _linkBar.IsVisible = true;
        PlaceLinkBar();
    }

    private Border BuildLinkBar()
    {
        _linkAddress = new TextBlock { MaxWidth = TextScale.Of(420), Margin = new Thickness(12, 8, 12, 2), TextWrapping = TextWrapping.Wrap };
        var bar = Floating(new StackPanel
        {
            Children =
            {
                _linkAddress,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { Choice(L.T("Term_CopyLink"), CopyAddressAsync), Choice(L.T("GuestFiles_Open"), OpenLinkAsync, L.T("Term_GuideLink")) }
                }
            }
        });
        bar.PointerPressed += (_, e) => e.Handled = true;
        return bar;

        Button Choice(string text, Func<TerminalBuffer.Link, Task> run, string? tip = null)
        {
            var button = BarButton(text, () =>
            {
                var link = _barLink!;
                HideLinkBar();
                return run(link);
            });
            ToolTip.SetTip(button, tip);
            return button;
        }
    }

    /// <summary>막대를 링크 바로 위(자리가 없으면 바로 아래)에 붙인다 — 마우스가 링크를 벗어나지 않고 옮겨 갈 수 있게.</summary>
    private void PlaceLinkBar()
    {
        if (_barLink is not { } link) return;

        List<Rect> rows;
        lock (Buffer.Gate) rows = Buffer.LinkAt(link.Range.Start) == link ? [.. CellRects(link.Range, ScrollOffset)] : [];
        if (rows.Count == 0)
        {
            HideLinkBar(); // 화면 밖으로 밀렸거나 지워졌다
            return;
        }

        _linkBar!.Measure(Size.Infinity);
        var (size, view) = (_linkBar.DesiredSize, _surface.Bounds.Size);
        var y = rows[0].Top - size.Height;
        Canvas.SetTop(_linkBar, y >= 0 ? y : Math.Min(rows[^1].Bottom, view.Height - size.Height));
        Canvas.SetLeft(_linkBar, Math.Clamp(_linkBarX, 0, Math.Max(0, view.Width - size.Width)));
    }

    private void HideLinkBar()
    {
        _hover++;
        _barLink = null;
        if (_linkBar is not null) _linkBar.IsVisible = false;
    }

    internal static Task CopyAddressAsync(TerminalBuffer.Link link) => ClipboardHelper.SetTextAsync(link.Address.OriginalString);

    /// <summary>마우스를 둔 채 Ctrl(⌘)만 누르고 뗄 때도 손 모양이 바뀌게.</summary>
    private void OnLinkKey(object? sender, KeyEventArgs e)
    {
        if (!(PlatformInfo.HasCommandKey ? e.Key is Key.LWin or Key.RWin : e.Key is Key.LeftCtrl or Key.RightCtrl)) return;

        _modifiers = e.RoutedEvent == KeyDownEvent ? LinkModifier : KeyModifiers.None;
        UpdatePointer();
    }

    /// <summary>링크를 연다 — 보이는 글이 주소와 다르면(OSC 8) 먼저 주소를 보이고 묻는다.</summary>
    internal async Task OpenLinkAsync(TerminalBuffer.Link link)
    {
        var dialogs = AppServices.Dialogs;
        var address = link.Address.AbsoluteUri;
        if (link.IsHidden && !await dialogs.ConfirmAsync(L.T("Mb_OpenLinkTitle"), address, L.T("Mb_OpenLink"))) return;

        if (!await TopLevel.GetTopLevel(this)!.Launcher.LaunchUriAsync(link.Address))
            await dialogs.AlertAsync(L.T("Mb_OpenLinkTitle"), L.T("Mb_OpenLinkFailed", address));
    }

    private void DrawLink(DrawingContext context, int offset)
    {
        if (_link is null) return;

        var thickness = Math.Max(1, Math.Round(TerminalFontSize / 14));
        foreach (var rect in CellRects(_link.Range, offset, true))
            context.FillRectangle(_renderer.Brush(0x4FA8EE), new Rect(rect.X, rect.Bottom - thickness, rect.Width, thickness));
    }
}
