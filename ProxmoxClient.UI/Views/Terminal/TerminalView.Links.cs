using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>링크 — 마우스로 가리키면 밑줄, Ctrl(맥 ⌘)을 누르고 있으면 손 모양이 되고 누르면 열린다.</summary>
public sealed partial class TerminalView
{
    private static readonly Cursor TextCursor = new(StandardCursorType.Ibeam);
    private static readonly Cursor LinkCursor = new(StandardCursorType.Hand);
    private static readonly Cursor PlainCursor = new(StandardCursorType.Arrow);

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
        var overBar = _pointer is { } p && ScrollThumb is { } thumb && p.X >= thumb.Left;
        var link = _pointer is { } at && !overBar ? LinkAt(at) : null;
        _surface.Cursor = link is not null && _modifiers == LinkModifier ? LinkCursor : overBar || ProgramHasMouse(_modifiers) ? PlainCursor : TextCursor;
        if (link == _link && overBar == _overBar) return;

        _overBar = overBar;
        _link = link;
        ToolTip.SetTip(_surface, link is null ? null : link.IsHidden ? $"{link.Address.AbsoluteUri}\n{L.T("Term_LinkTip")}" : L.T("Term_LinkTip"));
        _surface.InvalidateVisual();
    }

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
        foreach (var rect in CellRects(_link.Range, offset))
            context.FillRectangle(_renderer.Brush(0x4FA8EE), new Rect(rect.X, rect.Bottom - thickness, rect.Width, thickness));
    }
}
