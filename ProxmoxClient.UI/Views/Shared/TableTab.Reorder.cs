using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     마우스로 줄을 끌어 옮기기 — 놓을 자리에 선을 긋고, 놓으면 한 번 묻고 옮긴다.
///     손가락으로 끌면 목록이 밀리므로 그때는 작업 단추로 옮긴다.
/// </summary>
public sealed partial class TableTab
{
    /// <summary>이만큼 움직여야 끄는 것으로 본다 — 누르다 흔들린 것과 가른다.</summary>
    private const double DragDistance = 6;

    private readonly Border _dropLine = new()
    {
        Height = 2, Background = Brush("BrushAccent"), VerticalAlignment = VerticalAlignment.Top, IsVisible = false, IsHitTestVisible = false
    };
    private (TableRow Row, double Y, IPointer Pointer)? _pressed;

    /// <summary>놓을 자리(이 번호 줄 앞) — 끌고 있지 않거나 놓아도 그대로인 자리면 null.</summary>
    private int? _dropAt;

    /// <summary>끈 행과 놓은 자리 바로 뒤의 행(맨 끝이면 null)으로 할 작업.</summary>
    public Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>?, TableAction>? Reorder { get; init; }

    private void AddDragging(DataGrid grid)
    {
        grid.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (Reorder is not null && !_running && e.Pointer.Type == PointerType.Mouse && e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed &&
                RowAt(e.Source) is { } row)
                _pressed = (row, e.GetPosition(grid).Y, e.Pointer);
        }, RoutingStrategies.Tunnel);
        grid.AddHandler(PointerMovedEvent, Drag, RoutingStrategies.Tunnel);
        grid.AddHandler(PointerReleasedEvent, Drop, RoutingStrategies.Tunnel);
        grid.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || Cursor is null) return;

            e.Handled = true;
            StopDragging();
        }, RoutingStrategies.Tunnel);
        grid.PointerCaptureLost += (_, _) => StopDragging();
    }

    private void Drag(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed) return;

        if (Cursor is null)
        {
            if (Math.Abs(e.GetPosition(_grid).Y - pressed.Y) < DragDistance) return;

            if (!_view!.Cast<TableRow>().SequenceEqual(_rows))
            {
                StopDragging();
                ShowResult(L.T("Sec_ReorderBlocked"), StatusLevel.Warning);
                return;
            }

            Cursor = new Cursor(StandardCursorType.DragMove);
            pressed.Pointer.Capture(_grid);
        }

        e.Handled = true;
        ShowDropPlace(pressed.Row, e);
    }

    /// <summary>마우스가 줄의 위쪽 반에 있으면 그 줄 앞, 아래쪽 반이면 뒤. 표의 위아래 끝에서는 다음 줄이 보이게 민다.</summary>
    private void ShowDropPlace(TableRow dragged, PointerEventArgs e)
    {
        var grid = _grid!;
        var area = grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().First();
        var y = Math.Clamp(e.GetPosition(area).Y, 1, area.Bounds.Height - 2);
        var place = _rows.Count;
        var line = 0d;
        if ((area.InputHitTest(new Point(8, y)) as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true) is { DataContext: TableRow under } row)
        {
            var below = area.TranslatePoint(new Point(0, y), row)!.Value.Y > row.Bounds.Height / 2;
            place = _rows.IndexOf(under) + (below ? 1 : 0);
            line = row.TranslatePoint(new Point(0, below ? row.Bounds.Height : 0), grid)!.Value.Y;
            var next = y <= 1 ? place - 1 : y >= area.Bounds.Height - 2 ? place : -1;
            if (next >= 0 && next < _rows.Count) grid.ScrollIntoView(_rows[next], null);
        }
        else
        {
            var last = grid.GetVisualDescendants().OfType<DataGridRow>().First(r => r.DataContext == _rows[^1]);
            line = last.TranslatePoint(new Point(0, last.Bounds.Height), grid)!.Value.Y;
        }

        var from = _rows.IndexOf(dragged);
        _dropAt = place == from || place == from + 1 ? null : place;
        _dropLine.IsVisible = _dropAt is not null;
        _dropLine.Margin = new Thickness(1, line - 1, 1, 0);
    }

    private async void Drop(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressed is not { } pressed) return;

        var place = _dropAt;
        StopDragging();
        if (place is not { } at) return;

        e.Handled = true;
        await RunActionAsync(Reorder!(pressed.Row.Source, at < _rows.Count ? _rows[at].Source : null), pressed.Row);
    }

    private void StopDragging()
    {
        if (_pressed is not { } pressed) return;

        _pressed = null;
        _dropAt = null;
        _dropLine.IsVisible = false;
        if (Cursor is null) return;

        Cursor = null;
        pressed.Pointer.Capture(null);
    }
}
