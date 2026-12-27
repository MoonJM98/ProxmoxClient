using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views;

/// <summary>바텀 시트를 손가락으로 끌어내려 닫기 — 손잡이와 제목(grip 클래스)까지만. 그 아래의 목록은 그대로 밀린다.</summary>
public partial class DialogLayer
{
    private const double DragStart = 8;
    private const double DragToClose = 48;

    private IPointer? _finger; // 제목을 잡은 손가락 — 함께 닿은 다른 손가락은 보지 않는다
    private Point _grabbedAt;
    private bool _dragging;

    private void WatchSheetDrag()
    {
        // 제목 글이 누름을 가져가므로(길게 눌러 복사) 먼저 본다
        SheetCard.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!_dragging) (_finger, _grabbedAt) = (IsOnGrip(e) ? e.Pointer : null, e.GetPosition(this));
        }, RoutingStrategies.Tunnel);
        SheetCard.AddHandler(PointerMovedEvent, OnSheetDragged, RoutingStrategies.Tunnel);
        SheetCard.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer != _finger) return;

            var close = _dragging && e.GetPosition(this).Y - _grabbedAt.Y > DragToClose;
            LetSheetGo();
            if (close) (_sheet as IDismissible)?.Dismiss();
        }, RoutingStrategies.Tunnel);
        SheetCard.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _finger) LetSheetGo();
        };
    }

    private bool IsOnGrip(PointerEventArgs e)
    {
        return _sheet is IBottomSheet && e.Pointer.Type != PointerType.Mouse &&
               _sheet.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Classes.Contains("grip")) is { } grip &&
               e.GetPosition(grip).Y < grip.Bounds.Height;
    }

    private void OnSheetDragged(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _finger) return;

        var moved = e.GetPosition(this) - _grabbedAt;
        if (!_dragging)
        {
            if (moved.Y < DragStart || Math.Abs(moved.X) > moved.Y) return;

            _dragging = true;
            e.Pointer.Capture(SheetCard);
        }

        SheetCard.RenderTransform = new TranslateTransform(0, Math.Max(0, moved.Y));
        e.Handled = true;
    }

    private void LetSheetGo()
    {
        _finger = null;
        _dragging = false;
        SheetCard.RenderTransform = null;
    }
}
