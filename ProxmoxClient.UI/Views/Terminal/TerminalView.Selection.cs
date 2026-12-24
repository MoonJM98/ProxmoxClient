using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using ProxmoxClient.UI.Platform;
using Cell = (long Row, int Col);
using CellRange = ((long Row, int Col) Start, (long Row, int Col) End);

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     글 고르기 — 끌면 글자, 두 번 눌러 끌면 단어, 세 번 눌러 끌면 줄, Alt 를 누르고 끌면 네모. 화면 밖으로 끌면 저절로 스크롤한다.
/// </summary>
public sealed partial class TerminalView
{
    private enum SelectUnit
    {
        Cell,
        Word,
        Line,
        Block
    }

    /// <summary>눌렀다 떼는 사이의 흔들림은 고르기로 보지 않는다(px).</summary>
    private const double DragStart = 4;

    private const int EdgeScrollMs = 50;

    private SelectUnit _unit;

    /// <summary>처음 고른 글자·단어·줄 — 끌어 넓혀도 늘 들어간다.</summary>
    private CellRange? _from;

    /// <summary>지금 끌고 온 곳의 글자·단어·줄.</summary>
    private CellRange _to;

    private bool _selecting; // 마우스로 고르는 중
    private bool _following; // 누르기 전에 맨 아래를 보고 있었다
    private Point _dragPos;
    private bool _edgeScrolling;

    /// <summary>선택이 생기거나 없어졌다.</summary>
    public event Action<bool>? SelectionChanged;

    public bool HasSelection
    {
        get;
        private set
        {
            if (field == value) return;

            field = value;
            SelectionChanged?.Invoke(value);
        }
    }

    /// <summary>고른 범위 — 처음 고른 것과 끌고 온 곳을 모두 품는다.</summary>
    private CellRange Selected
    {
        get
        {
            var (from, to) = (_from!.Value, _to);
            lock (Buffer.Gate)
                return Buffer.Whole((from.Start.CompareTo(to.Start) < 0 ? from.Start : to.Start,
                    from.End.CompareTo(to.End) > 0 ? from.End : to.End));
        }
    }

    /// <summary>고른 부분 — 네모로 골랐으면 줄마다 하나.</summary>
    private IEnumerable<CellRange> SelectedParts => _unit == SelectUnit.Block ? Buffer.Block(_from!.Value.Start, _to.Start) : [Selected];

    public string GetSelectedText()
    {
        return HasSelection ? Buffer.GetText(SelectedParts) : string.Empty;
    }

    /// <summary>지난 출력까지 모두.</summary>
    public string GetAllText() => Buffer.GetAllText();

    /// <summary>고른 글을 복사한다. 고른 것이 없거나 클립보드를 쓸 수 없으면(이미 알렸다) false.</summary>
    public async Task<bool> CopyAsync()
    {
        var text = GetSelectedText();
        if (text.Length == 0) ClearSelection(); // 빈칸뿐이거나 지난 출력에서 버려졌다
        if (text.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        if (!await ClipboardHelper.UseAsync(() => clipboard.SetTextAsync(text))) return false;

        ClearSelection();
        return true;
    }

    public void SelectAll()
    {
        _unit = SelectUnit.Cell;
        _touchHandles |= PlatformInfo.IsTouch;
        _menuAt = null;
        lock (Buffer.Gate) _to = Buffer.Everything();
        _from = _to;
        HasSelection = true;
        Refresh();
    }

    /// <summary>가운데 단추 — 고른 글을, 없으면 클립보드를 붙여넣는다. 이어서 또 누를 수 있게 고른 것은 남긴다.</summary>
    private async Task PasteSelectionAsync()
    {
        var text = GetSelectedText();
        if (text.Length == 0)
        {
            await PasteOrTellAsync();
            return;
        }

        var (from, to) = (_from, _to);
        await PasteAsync(text);
        (_from, _to) = (from, to);
        HasSelection = true;
        Refresh();
    }

    public void ClearSelection()
    {
        _from = null;
        _selecting = false;
        _touchSelecting = false;
        _touchHandles = false;
        _menuAt = null;
        HasSelection = false;
        Refresh();
    }

    private Cell CellAt(Point p)
    {
        var (col, row) = ScreenCellAt(p);
        lock (Buffer.Gate) return (Buffer.AbsoluteRow(row, ScrollOffset), col);
    }

    private (int Col, int Row) ScreenCellAt(Point p)
    {
        return ((int)Math.Clamp((p.X - Pad.Left) / _renderer.CellWidth, 0, Buffer.Columns - 1),
            (int)Math.Clamp((p.Y - Pad.Top) / _renderer.CellHeight, 0, Buffer.Rows - 1));
    }

    /// <summary>왼쪽 단추를 눌렀다 — 누른 횟수가 고르는 단위다. <paramref name="extend" /> 면 고른 것을 여기까지 넓힌다.</summary>
    private void StartSelection(Point pos, int clicks, bool extend, bool block)
    {
        _selecting = true;
        _following = ScrollOffset == 0;
        _touchHandles = false;
        _menuAt = null;
        _dragPos = pos;
        var cell = CellAt(pos);
        if (extend && _from is not null)
        {
            ExtendTo(cell);
            return;
        }

        _unit = clicks switch { 1 => block ? SelectUnit.Block : SelectUnit.Cell, 2 => SelectUnit.Word, _ => SelectUnit.Line };
        lock (Buffer.Gate)
        {
            _from = _to = UnitAt(cell);
            HasSelection = _unit == SelectUnit.Word ? Buffer.WordAt(cell) is not null : _unit == SelectUnit.Line;
        }

        Refresh();
    }

    /// <summary>그 칸에서 한 번에 고를 것. <see cref="TerminalBuffer.Gate" /> 안에서 부른다.</summary>
    private CellRange UnitAt(Cell cell)
    {
        return _unit switch
        {
            SelectUnit.Word => Buffer.WordAt(cell) ?? (cell, cell),
            SelectUnit.Line => Buffer.LineAt(cell.Row),
            _ => (cell, cell)
        };
    }

    private void ExtendTo(Cell cell)
    {
        lock (Buffer.Gate) _to = UnitAt(cell);
        HasSelection = true;
        Refresh();
    }

    /// <summary>고르는 끝을 옮긴다. 화면 위·아래로 벗어나 있는 동안은 그쪽으로 계속 스크롤한다.</summary>
    private async void DragSelection(Point pos)
    {
        _dragPos = pos;
        ExtendTo(CellAt(pos));
        if (_edgeScrolling) return;

        _edgeScrolling = true;
        while ((_selecting || _touchSelecting) && LinesOutside() is var lines and not 0)
        {
            ScrollBy(lines);
            ExtendTo(CellAt(_dragPos));
            await Task.Delay(EdgeScrollMs);
        }

        _edgeScrolling = false;
    }

    /// <summary>한 번에 스크롤할 줄 수(위가 +) — 멀리 벗어날수록 빠르게, 화면 안이면 0.</summary>
    private int LinesOutside()
    {
        var above = -_dragPos.Y;
        var below = _dragPos.Y - Bounds.Height;
        var lines = 1 + (int)Math.Min(4, Math.Max(above, below) / _renderer.CellHeight);
        return above > 0 ? lines : below > 0 ? -lines : 0;
    }

    private void DrawSelection(DrawingContext context, int offset)
    {
        if (!HasSelection) return;

        foreach (var part in SelectedParts) FillCells(context, part, offset, _renderer.Brush(0x3B78FF, 0x70));
    }

    /// <summary>범위의 칸을 칠한다 — 보이는 줄만.</summary>
    private void FillCells(DrawingContext context, CellRange range, int offset, IBrush brush)
    {
        foreach (var rect in CellRects(range, offset)) context.FillRectangle(brush, rect);
    }

    /// <summary>범위가 화면에서 차지하는 자리 — 줄마다 하나, 보이는 줄만.</summary>
    private IEnumerable<Rect> CellRects(CellRange range, int offset)
    {
        var r = _renderer;
        var (start, end) = range;
        var top = Buffer.AbsoluteRow(0, offset);
        for (var row = Math.Max(start.Row, top); row <= Math.Min(end.Row, top + Buffer.Rows - 1); row++)
        {
            var x0 = Math.Round(Pad.Left + (row == start.Row ? start.Col : 0) * r.CellWidth);
            var x1 = Math.Round(Pad.Left + ((row == end.Row ? end.Col : Buffer.Columns - 1) + 1) * r.CellWidth);
            yield return new Rect(x0, Pad.Top + (row - top) * r.CellHeight, x1 - x0, r.CellHeight);
        }
    }
}
