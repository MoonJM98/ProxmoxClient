using System.Text;
using System.Text.RegularExpressions;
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

    /// <summary>고르는 동안 미뤄 두는 출력의 한도(글자) — 넘으면 한꺼번에 그리고 다시 멈춘다.</summary>
    private const int MaxHeld = 4_000_000;

    private SelectUnit _unit;

    /// <summary>처음 고른 글자·단어·줄 — 끌어 넓혀도 늘 들어간다.</summary>
    private CellRange? _from;

    /// <summary>지금 끌고 온 곳의 글자·단어·줄.</summary>
    private CellRange _to;

    private bool _selecting; // 마우스로 고르는 중
    private bool _following; // 누르기 전에 맨 아래를 보고 있었다
    private Point _dragPos;
    private bool _edgeScrolling;

    /// <summary>
    ///     고른 순간의 글 — 같은 자리에 다시 그리는 프로그램(top)이 그 위에 덮어써도 고른 그대로 복사한다. 줄 끝은
    ///     <see cref="TerminalBuffer.BreakAt" /> 의 글자다.
    /// </summary>
    private string _picked = string.Empty;

    /// <summary>고르는 동안 미뤄 둔 출력 — 미루지 않을 때는 null. <see cref="TerminalBuffer.Gate" /> 안에서 쓴다.</summary>
    private StringBuilder? _held;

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

    /// <summary>고른 글. 고른 줄이 지난 출력에서도 버려졌으면 없는 것이다 — 보이지 않는 글이 Ctrl+C 를 막지 않게.</summary>
    public string GetSelectedText()
    {
        if (!HasSelection || Selected.End.Row < Buffer.DroppedLines) return string.Empty;

        var text = _picked.Replace(TerminalBuffer.SpaceBreak, '\n').Replace(TerminalBuffer.EdgeBreak, '\n');
        return _unit == SelectUnit.Block ? text : Unindent(text, Selected.Start.Col);
    }

    /// <summary>고른 글 — 프로그램이 화면 폭에 맞춰 나눈 것으로 보이는 줄은 잇는다.</summary>
    private string GetJoinedText()
    {
        return Unindent(EdgeBreaks().Replace(SpaceBreaks().Replace(_picked, " "), ""), Selected.Start.Col);
    }

    [GeneratedRegex(@"\v[ ▎]*")]
    private static partial Regex SpaceBreaks();

    [GeneratedRegex(@"\f[ ▎]*")]
    private static partial Regex EdgeBreaks();

    private void Select(CellRange from, CellRange to)
    {
        (_from, _to) = (from, to);
        HasSelection = true;
        _picked = ReadSelected();
        Refresh();
    }

    private string ReadSelected()
    {
        if (SelectedLink is { IsHidden: false } link && link.Range == Selected) return link.Address.OriginalString; // tmux 가 끊은 자리에도 줄바꿈 없이

        return Buffer.GetText(SelectedParts, true);
    }

    /// <summary>들여 쓴 글을 첫 글자부터 골랐으면 나머지 줄도 그만큼 당긴다 — 답변 속 코드를 그대로 붙여 넣을 수 있게.</summary>
    public static string Unindent(string text, int indent)
    {
        var lines = text.Split('\n');
        var margin = new string(' ', indent);
        if (lines.Skip(1).Any(line => line.Length > 0 && !line.StartsWith(margin, StringComparison.Ordinal))) return text;

        return string.Join('\n', lines.Select((line, i) => i == 0 || line.Length == 0 ? line : line[indent..]));
    }

    /// <summary>줄바꿈이 든 글을 골랐다.</summary>
    private bool HasSeveralLines => HasSelection && _picked.AsSpan().ContainsAny('\n', TerminalBuffer.SpaceBreak, TerminalBuffer.EdgeBreak);

    /// <summary>[줄 이어서 복사]가 뜻이 있다 — 프로그램이 화면 폭에 맞춰 나눈 것으로 보이는 줄이 있다.</summary>
    public bool HasBrokenLines => HasSelection && !AsksOriginal && _picked.AsSpan().ContainsAny(TerminalBuffer.SpaceBreak, TerminalBuffer.EdgeBreak);

    /// <summary>Claude Code 의 화면에서 여러 줄을 골랐다 — 원문을 받아 올 수 있다.</summary>
    private bool AsksOriginal => Buffer.IsClaudeCode && Tracking != MouseTracking.None && _unit != SelectUnit.Block && HasSeveralLines;

    /// <summary>고른 것이 링크 하나이거나 그 일부면 그 링크.</summary>
    private TerminalBuffer.Link? SelectedLink
    {
        get
        {
            if (!HasSelection) return null;

            lock (Buffer.Gate)
                return Buffer.LinkAt(Selected.Start) is { } link && Selected.End.CompareTo(link.Range.End) <= 0 ? link : null;
        }
    }

    /// <summary>지난 출력까지 모두.</summary>
    public string GetAllText() => Buffer.GetAllText();

    /// <summary>
    ///     고른 글을 복사한다. <paramref name="joined" /> 면 화면 폭에 맞춰 나뉜 것으로 보이는 줄을 잇는다. 고른 것이 없거나 클립보드를 쓸 수
    ///     없으면(이미 알렸다) false.
    /// </summary>
    public async Task<bool> CopyAsync(bool joined = false)
    {
        var text = GetSelectedText();
        if (text.Length == 0) ClearSelection(); // 빈칸뿐이다
        if (text.Length == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;

        if (AsksOriginal)
        {
            (text, var range) = (GetJoinedText(), Selected);
            ClearSelection(); // 미뤄 둔 출력을 먼저 그려야 답이 온다
            text = await AskOriginalAsync(range, text) ?? text;
            return await ClipboardHelper.UseAsync(() => clipboard.SetTextAsync(text));
        }

        if (joined) text = GetJoinedText();
        if (!await ClipboardHelper.UseAsync(() => clipboard.SetTextAsync(text))) return false;

        ClearSelection();
        return true;
    }

    /// <summary>
    ///     Claude Code 는 제 화면에서 끈 글을 원문대로(진짜 엔터만 넣어) 복사해 준다(OSC 52) — 고른 곳을 대신 끌어 그 글을 받는다. 답이 없거나
    ///     고른 글과 다르면 null.
    /// </summary>
    private async Task<string?> AskOriginalAsync(CellRange range, string text)
    {
        const int patience = 1000; // ms — 보통은 한 번 오가는 시간이면 온다
        var asked = _asked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var top = Buffer.AbsoluteRow(0, 0);
        ReportMouse(0, (range.Start.Col, (int)(range.Start.Row - top)), false, KeyModifiers.None);
        ReportMouse(32, (range.End.Col, (int)(range.End.Row - top)), false, KeyModifiers.None);
        ReportMouse(0, (range.End.Col, (int)(range.End.Row - top)), true, KeyModifiers.None);
        if (await Task.WhenAny(asked.Task, Task.Delay(patience)) != asked.Task) (_lateAt, _late) = (Environment.TickCount64, Letters(text));
        _asked = null;
        return asked.Task.IsCompletedSuccessfully && Letters(await asked.Task) == Letters(text) ? await asked.Task : null;
    }

    /// <summary>글자만 — 들여쓰기·목록 표시·표의 선은 다를 수 있다.</summary>
    private static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit));

    /// <summary>원문을 물어 두었다.</summary>
    private volatile TaskCompletionSource<string>? _asked;

    /// <summary>제때 오지 않은 원문(글자만) — 30초 안에 늦게 오면 버린다. 그사이 복사한 다른 글을 덮지 않게.</summary>
    private volatile string? _late;

    private long _lateAt;

    /// <summary>원격 프로그램이 이 기기의 클립보드에 넣으라고 보낸 글(tmux·vim 의 복사). 수신 스레드에서 불린다.</summary>
    public event Action<string>? RemoteCopied;

    private void OnRemoteCopy(string text)
    {
        if (_asked?.TrySetResult(text) == true) return;
        if (_late is { } late && late == Letters(text) && Environment.TickCount64 - _lateAt < 30_000) _late = null;
        else RemoteCopied?.Invoke(text);
    }

    public void SelectAll()
    {
        _unit = SelectUnit.Cell;
        _touchHandles |= PlatformInfo.IsTouch;
        _menuAt = null;
        CellRange all;
        lock (Buffer.Gate) all = Buffer.Everything();
        Select(all, all);
    }

    /// <summary>
    ///     가운데 단추 — 고른 글을, 없으면 클립보드를 붙여넣는다. 이어서 또 누를 수 있게 고른 것은 남긴다. 전체 화면 프로그램(nano)에서는 고른 동안
    ///     화면이 멈춰 붙은 글이 보이지 않으므로 푼다.
    /// </summary>
    private async Task PasteSelectionAsync()
    {
        var text = GetSelectedText();
        if (text.Length == 0)
        {
            await PasteOrTellAsync();
            return;
        }

        var (from, to) = (_from!.Value, _to);
        await PasteAsync(text);
        if (!Buffer.IsAlternateScreen) Select(from, to);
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
        bool any;
        lock (Buffer.Gate)
        {
            _from = _to = UnitAt(cell);
            any = _unit == SelectUnit.Word ? Buffer.WordAt(cell) is not null : _unit == SelectUnit.Line;
        }

        if (any)
        {
            Select(_to, _to);
            return;
        }

        HasSelection = false;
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
        CellRange to;
        lock (Buffer.Gate) to = UnitAt(cell);
        Select(_from!.Value, to);
    }

    // ------------------------------------------------------------ 멈춰 두기

    private bool Picking => HasSelection || _selecting || _touches.Count == 1 && !_touchMoved;

    /// <summary>
    ///     전체 화면 프로그램(Claude Code·htop)은 글을 제자리에 다시 그려, 고르는 동안 글이 달아난다 — 그동안 받은 출력은 미뤄 두었다가
    ///     다 고르면 그린다. 지난 출력이 쌓이는 화면은 줄을 따라가면 되므로 미루지 않는다.
    /// </summary>
    private void HoldWhilePicking()
    {
        string? reply;
        lock (Buffer.Gate)
        {
            if (Picking && Buffer.IsAlternateScreen)
            {
                _held ??= new StringBuilder();
                return;
            }

            if (_held is null) return;

            reply = LetGo();
        }

        if (reply is not null) Input?.Invoke(reply);
        QueueRedraw();
    }

    /// <summary>미뤄 둔 출력을 화면에 넣는다. <see cref="TerminalBuffer.Gate" /> 안에서 부른다.</summary>
    private string? LetGo()
    {
        var held = _held!.ToString();
        _held = null;
        return Buffer.Feed(held);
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
        DrawEnters(context, offset);
    }

    /// <summary>고른 줄 가운데 엔터로 끝난 곳에 ↵ — 표시가 없으면 화면 폭 때문에 나뉜 줄이다.</summary>
    private void DrawEnters(DrawingContext context, int offset)
    {
        if (_unit == SelectUnit.Block) return;

        var ((first, _), (last, _)) = Selected;
        var (w, h) = (_renderer.CellWidth, _renderer.CellHeight);
        var pen = new Pen(_renderer.Brush(0xFFFFFF, 0xD0), Math.Max(1, TerminalFontSize / 12));
        var top = Buffer.AbsoluteRow(0, offset);
        for (var row = Math.Max(first, top); row < Math.Min(last, top + Buffer.Rows); row++)
        {
            if (Buffer.BreakAt(row) != '\n') continue;

            var used = Array.FindLastIndex(Buffer.GetAbsoluteLine(row)!.Cells, cell => !cell.IsEmpty) + 1;
            var x = Math.Min(Pad.Left + (used + 0.3) * w, _surface.Bounds.Width - w);
            var y = Pad.Top + (row - top + 0.62) * h;
            context.DrawLine(pen, new Point(x + 0.9 * w, y - 0.32 * h), new Point(x + 0.9 * w, y));
            context.DrawLine(pen, new Point(x + 0.9 * w, y), new Point(x, y));
            context.DrawLine(pen, new Point(x, y), new Point(x + 0.35 * w, y - 0.16 * h));
            context.DrawLine(pen, new Point(x, y), new Point(x + 0.35 * w, y + 0.16 * h));
        }
    }

    /// <summary>범위의 칸을 칠한다 — 보이는 줄만.</summary>
    private void FillCells(DrawingContext context, CellRange range, int offset, IBrush brush)
    {
        foreach (var rect in CellRects(range, offset)) context.FillRectangle(brush, rect);
    }

    /// <summary>범위가 화면에서 차지하는 자리 — 줄마다 하나, 보이는 줄만. <paramref name="textOnly" /> 면 이어지는 줄의 들여 쓴 칸은 뺀다.</summary>
    private IEnumerable<Rect> CellRects(CellRange range, int offset, bool textOnly = false)
    {
        var r = _renderer;
        var (start, end) = range;
        var top = Buffer.AbsoluteRow(0, offset);
        for (var row = Math.Max(start.Row, top); row <= Math.Min(end.Row, top + Buffer.Rows - 1); row++)
        {
            var x0 = Math.Round(Pad.Left + (row == start.Row ? start.Col : textOnly ? Buffer.StartAfter(row - 1) : 0) * r.CellWidth);
            var x1 = Math.Round(Pad.Left + ((row == end.Row ? end.Col : Buffer.Columns - 1) + 1) * r.CellWidth);
            yield return new Rect(x0, Pad.Top + (row - top) * r.CellHeight, x1 - x0, r.CellHeight);
        }
    }
}
