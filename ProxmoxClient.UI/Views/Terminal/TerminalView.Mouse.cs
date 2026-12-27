using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     마우스 — 고르기·붙여넣기·링크·스크롤 막대. 프로그램이 마우스를 받겠다고 하면(tmux·mc·htop) 누르기·끌기·휠을 그대로 보내고,
///     Shift 를 누르고 있으면 여기서 쓴다. 손가락은 TerminalView.Touch.cs.
/// </summary>
public sealed partial class TerminalView
{
    // 누른 단추(비트 0 왼쪽 1 가운데 2 오른쪽), 마지막으로 보고한 칸, 휠 나머지(터치패드의 잘게 나뉜 휠)
    private int _mouseButtons;
    private (int Col, int Row) _lastMouseCell = (-1, -1);
    private double _wheelX;
    private double _wheelY;
    private double _wheelLines;
    private Point _pressPos;
    private bool _dragTold;

    /// <summary>오른쪽 단추로 메뉴를 연다 — 아니면 고른 글이 있을 때 복사, 없을 때 붙여넣기.</summary>
    public bool RightClickOpensMenu { get; set; }

    /// <summary>오른쪽 단추·메뉴 키로 여는 메뉴 — 그 자리의 링크(없으면 null)를 받아 만든다.</summary>
    public Func<TerminalBuffer.Link?, MenuFlyout>? Menu { get; set; }

    /// <summary>프로그램이 마우스를 받는 화면에서 글을 고르려는 듯 끌었다.</summary>
    public event Action? DragTaken;

    /// <summary>연결돼 있다 — 끊기면 마우스를 받을 프로그램이 없으니 남은 글을 고를 수 있다.</summary>
    public bool IsLive { get; set; }

    private MouseTracking Tracking => IsLive ? Buffer.MouseTracking : MouseTracking.None;

    private bool ProgramHasMouse(KeyModifiers modifiers)
    {
        return Tracking != MouseTracking.None && !modifiers.HasFlag(KeyModifiers.Shift);
    }

    private void ReportMouse(int button, (int Col, int Row) cell, bool released, KeyModifiers modifiers)
    {
        if (Tracking == MouseTracking.None) return; // 누른 사이 프로그램이 끝났다 — 셸에 글자로 찍힌다

        Input?.Invoke(TerminalKeys.Mouse(button, cell.Col, cell.Row, released, Buffer.SgrMouse, modifiers));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (e.Pointer.Type == PointerType.Touch)
        {
            PressTouch(e.Pointer, point.Position);
            e.Handled = true;
            return;
        }

        HideLinkBar();
        FocusInput();
        e.Handled = PressMouse(e.Pointer, point.Position, point.Properties.PointerUpdateKind, e.ClickCount, e.KeyModifiers);
    }

    /// <returns>쓰지 않는 단추면 false.</returns>
    private bool PressMouse(IPointer pointer, Point pos, PointerUpdateKind kind, int clicks, KeyModifiers modifiers)
    {
        _pressPos = pos;
        if (kind == PointerUpdateKind.LeftButtonPressed)
        {
            pointer.Capture(this);
            if (GrabScrollBar(pos, false)) return true;

            _pressedLink = modifiers == LinkModifier ? LinkAt(pos) : null;
            if (_pressedLink is not null) return true;
        }

        var copies = kind == PointerUpdateKind.RightButtonPressed && HasSelection && !RightClickOpensMenu;
        if (ProgramHasMouse(modifiers) && !copies)
        {
            var button = kind switch
            {
                PointerUpdateKind.LeftButtonPressed => 0, PointerUpdateKind.MiddleButtonPressed => 1,
                PointerUpdateKind.RightButtonPressed => 2, _ => -1
            };
            if (button < 0) return false;

            pointer.Capture(this);
            _mouseButtons |= 1 << button;
            _lastMouseCell = ScreenCellAt(pos);
            ReportMouse(button, _lastMouseCell, false, modifiers);
            return true;
        }

        switch (kind)
        {
            case PointerUpdateKind.LeftButtonPressed:
                // 프로그램이 마우스를 받는 화면에서 Shift 는 '고르기'라는 뜻이다 — 이어서 넓히지 않고 새로 고른다
                StartSelection(pos, clicks, modifiers.HasFlag(KeyModifiers.Shift) && Tracking == MouseTracking.None,
                    modifiers.HasFlag(KeyModifiers.Alt));
                return true;
            case PointerUpdateKind.MiddleButtonPressed:
                _ = PasteSelectionAsync();
                return true;
            case PointerUpdateKind.RightButtonPressed:
                if (!RightClickOpensMenu) _ = GetSelectedText().Length > 0 ? CopyAsync() : PasteOrTellAsync();
                return true;
            default:
                return false;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        if (e.Pointer.Type == PointerType.Touch)
        {
            if (_touches.ContainsKey(e.Pointer)) MoveTouch(e.Pointer, pos, e.Timestamp);
            return;
        }

        if (_barGrab is not null) DragScrollBar(pos);
        else if (_mouseButtons != 0) ReportDrag(e, pos);
        else if (!_selecting) HoverMouse(pos, e.KeyModifiers);
        else if (HasSelection || Distance(pos, _pressPos) >= DragStart) DragSelection(pos);
    }

    private void HoverMouse(Point pos, KeyModifiers modifiers)
    {
        _pointer = pos;
        _modifiers = modifiers;
        UpdatePointer();
        OfferLink();

        // ?1003 — 단추 없이 움직여도 알린다(35), 칸이 바뀔 때만
        var cell = ScreenCellAt(pos);
        if (Tracking != MouseTracking.Any || !ProgramHasMouse(modifiers) || cell == _lastMouseCell) return;

        _lastMouseCell = cell;
        ReportMouse(35, cell, false, modifiers);
    }

    /// <summary>단추를 누른 채 움직였다 — 프로그램에 알린다.</summary>
    private void ReportDrag(PointerEventArgs e, Point pos)
    {
        var cell = ScreenCellAt(pos);
        // 이미 단추를 누른 채 다른 단추를 누르거나 떼면 Avalonia 는 PointerMoved 로 알린다
        var (changed, released) = e.GetCurrentPoint(this).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => (0, false), PointerUpdateKind.MiddleButtonPressed => (1, false),
            PointerUpdateKind.RightButtonPressed => (2, false), PointerUpdateKind.LeftButtonReleased => (0, true),
            PointerUpdateKind.MiddleButtonReleased => (1, true), PointerUpdateKind.RightButtonReleased => (2, true),
            _ => (-1, false)
        };
        if (changed >= 0)
        {
            if (released) _mouseButtons &= ~(1 << changed);
            else _mouseButtons |= 1 << changed;
            _lastMouseCell = cell;
            ReportMouse(changed, cell, released, e.KeyModifiers);
            if (_mouseButtons == 0) e.Pointer.Capture(null);
            return;
        }

        // Claude Code 는 끈 글을 스스로 복사한다
        if (!_dragTold && !Buffer.IsClaudeCode && (_mouseButtons & 1) != 0 && Distance(pos, _pressPos) > _renderer.CellWidth * 2)
        {
            _dragTold = true;
            DragTaken?.Invoke();
        }

        // 끌기 보고(?1002·?1003) — 칸이 바뀔 때만. 단추가 여럿이면 번호가 낮은 것(xterm)
        if (Tracking is not (MouseTracking.Drag or MouseTracking.Any) || cell == _lastMouseCell) return;

        _lastMouseCell = cell;
        ReportMouse(BitOperations.TrailingZeroCount(_mouseButtons) + 32, cell, false, e.KeyModifiers);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var pos = e.GetPosition(this);
        if (e.Pointer.Type == PointerType.Touch)
        {
            ReleaseTouch(e.Pointer, pos, e.Timestamp);
            return;
        }

        if (_mouseButtons != 0)
        {
            var released = e.InitialPressMouseButton switch
            {
                MouseButton.Left => 0, MouseButton.Middle => 1, MouseButton.Right => 2, _ => -1
            };
            if (released < 0 || (_mouseButtons & (1 << released)) == 0) released = BitOperations.TrailingZeroCount(_mouseButtons);
            _mouseButtons &= ~(1 << released);
            _lastMouseCell = ScreenCellAt(pos);
            ReportMouse(released, _lastMouseCell, true, e.KeyModifiers);
            if (_mouseButtons == 0) e.Pointer.Capture(null);
            return;
        }

        var link = _pressedLink;
        e.Pointer.Capture(null); // 고르기와 스크롤 막대 끌기는 여기서 끝난다(OnPointerCaptureLost)
        // 메뉴는 뗄 때 연다 — 누를 때 열면 떼는 것이 메뉴 항목을 누른 것이 된다
        if (e.InitialPressMouseButton == MouseButton.Right && RightClickOpensMenu) Menu?.Invoke(LinkAt(pos)).ShowAt(this, true);
        if (link is not null && LinkAt(pos) == link) _ = OpenLinkAsync(link);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_mouseButtons == 0) _lastMouseCell = (-1, -1);
        _pointer = null;
        UpdatePointer();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // 놓았거나, 놓았다는 신호 없이 끝났다(시스템 제스처·창 닫힘) — 고른 데까지 남기고 저절로 스크롤하던 것도 멈춘다
        _touches.Remove(e.Pointer);
        _longPress.Stop();
        _pressedLink = null;
        if (_touches.Count > 0) return;

        if (_selecting && !HasSelection && _following) ScrollTo(0); // 그냥 눌렀다 떼었다 — 다시 새 출력을 따라간다
        _selecting = _touchSelecting = false;
        for (; _mouseButtons != 0; _mouseButtons &= _mouseButtons - 1) // 프로그램에는 뗐다고 알려야 끌기가 끝난다
            ReportMouse(BitOperations.TrailingZeroCount(_mouseButtons), _lastMouseCell, true, KeyModifiers.None);
        _barGrab = null;
        if (HasSelection && string.IsNullOrWhiteSpace(GetSelectedText())) ClearSelection(); // 빈 곳은 골라도 보이지 않는다
        Refresh();
    }

    private static double Distance(Point a, Point b)
    {
        return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    }
}
