using System.Globalization;
using System.Text;
using Cell = (long Row, int Col);
using CellRange = ((long Row, int Col) Start, (long Row, int Col) End);

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>
///     화면에서 글 꺼내기. 위치는 절대 줄 번호와 칸이고 범위는 끝 칸을 포함한다. 화면 폭에서 저절로 접힌 줄은 이어진 한 줄로 본다.
///     부르는 쪽이 <see cref="Gate" /> 를 잡는다.
/// </summary>
public sealed partial class TerminalBuffer
{
    /// <summary>접힌 줄을 이은 한 줄. <paramref name="Cells" /> 는 글자(UTF-16)마다 놓인 칸과 폭이다.</summary>
    public sealed record JoinedLine(string Text, List<(long Row, int Col, int Width)> Cells)
    {
        public long LastRow => Cells[^1].Row;

        /// <summary>그 칸에 놓인 글자의 위치(없으면 -1).</summary>
        public int IndexOf(Cell cell)
        {
            return Cells.FindIndex(c => c.Row == cell.Row && cell.Col >= c.Col && cell.Col < c.Col + c.Width);
        }

        public CellRange RangeOf(int start, int length)
        {
            var (first, last) = (Cells[start], Cells[start + length - 1]);
            return ((first.Row, first.Col), (last.Row, last.Col + last.Width - 1));
        }
    }

    /// <summary>
    ///     그 줄이 든 이어진 한 줄 — 위아래로 <paramref name="reach" /> 줄까지만 잇는다. <paramref name="edges" /> 면 프로그램이 스스로
    ///     화면 끝에서 끊은 줄(tmux·전체 화면 프로그램)도 빈칸 없이 맞닿아 있으면 잇는다.
    /// </summary>
    public JoinedLine Join(long row, int reach = int.MaxValue, bool edges = false)
    {
        var first = row;
        while (first > row - reach && Continues(first - 1, edges)) first--;

        var text = new StringBuilder();
        var cells = new List<(long, int, int)>();
        for (var r = first; GetAbsoluteLine(r) is { } line; r++)
        {
            var used = UsedColumns(r);
            for (var col = 0; col < used; col++)
            {
                var cell = line.Cells[col];
                if (cell.Width == 0) continue;

                var glyph = cell.Rune == 0 ? " " : char.ConvertFromUtf32(cell.Rune);
                // 자모를 풀어 쓴 글(macOS 의 파일 이름)도 찾을 수 있게 모아 쓴 꼴로
                if (line.GetExtra(col) is { } extra) glyph = (glyph + extra).Normalize();
                text.Append(glyph);
                while (cells.Count < text.Length) cells.Add((r, col, cell.Width));
            }

            if (r >= row + (long)reach || !Continues(r, edges)) break;
        }

        return new JoinedLine(text.ToString(), cells);
    }

    /// <summary>그 줄이 다음 줄로 이어지는가. 대체 화면(vim·less)의 첫 줄은 지난 출력에 이어진 글이 아니다.</summary>
    internal bool Continues(long row, bool edges = false)
    {
        if (IsAlternateScreen && row < AbsoluteRow(0, 0)) return false;
        if (GetAbsoluteLine(row) is not { } line || GetAbsoluteLine(row + 1) is not { } next) return false;

        return line.ContinuesTo(next) || edges && line.Cells[^1].Rune is not (0 or ' ') && next.Cells[0].Rune is not (0 or ' ');
    }

    /// <summary>그 줄에서 글로 볼 칸 수 — 넓은 글자가 들어가지 않아 다음 줄로 넘기며 비운 마지막 칸은 뺀다.</summary>
    internal int UsedColumns(long row)
    {
        var cells = GetAbsoluteLine(row)!.Cells;
        return Continues(row) && IsPad(cells[^1]) && GetAbsoluteLine(row + 1)!.Cells[0].Width == 2 ? cells.Length - 1 : cells.Length;
    }

    /// <summary>
    ///     두 위치 사이 글자(끝 포함). 자동 줄바꿈으로 이어진 줄은 붙이고, 줄 끝 공백은 지운다.
    /// </summary>
    public string GetText(long startRow, int startCol, long endRow, int endCol)
    {
        if (startRow > endRow || startRow == endRow && startCol > endCol)
            (startRow, startCol, endRow, endCol) = (endRow, endCol, startRow, startCol);

        var sb = new StringBuilder();
        lock (Gate)
        {
            for (var r = startRow; r <= endRow; r++)
            {
                if (GetAbsoluteLine(r) is not { } line) continue;

                var from = r == startRow ? startCol : 0;
                var to = Math.Min(r == endRow ? endCol : line.Cells.Length - 1, UsedColumns(r) - 1);
                var text = new StringBuilder();
                for (var c = Math.Max(0, from); c <= to; c++)
                {
                    var cell = line.Cells[c];
                    if (cell.Width == 0) continue;

                    text.Append(cell.Rune == 0 ? " " : char.ConvertFromUtf32(cell.Rune));
                    // 붙은 글자는 받은 그대로(정규화하지 않는다 — 파일 이름 등을 원래 코드 포인트로 붙여 넣게)
                    if (line.GetExtra(c) is { } extra) text.Append(extra);
                }

                var s = text.ToString();
                var more = r != endRow && Continues(r);
                sb.Append(more ? s : s.TrimEnd(' '));
                if (r != endRow && !more) sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    /// <summary>고른 부분들의 글 — 네모로 골랐으면 줄마다 한 부분이다.</summary>
    public string GetText(IEnumerable<CellRange> parts)
    {
        lock (Gate)
            return string.Join('\n', parts.Select(p => GetText(p.Start.Row, p.Start.Col, p.End.Row, p.End.Col)));
    }

    /// <summary>지난 출력부터 모두 — 대체 화면(vim·tmux)을 보는 중이면 그 뒤에 가려진 화면도 넣는다.</summary>
    public string GetAllText()
    {
        lock (Gate)
        {
            var text = GetText([Everything()]);
            if (IsAlternateScreen)
            {
                IsAlternateScreen = false; // 가려진 화면을 읽는 동안만
                text = GetText([Everything()]) + "\n" + text;
                IsAlternateScreen = true;
            }

            return text.TrimEnd('\n');
        }
    }

    // ------------------------------------------------------------ 고르는 단위

    /// <summary>
    ///     그 칸의 단어 — 주소 위면 주소 전체, 단어가 아닌 기호면 그 글자 하나, 빈칸이면 null.
    /// </summary>
    public CellRange? WordAt(Cell at)
    {
        if (AddressAt(at) is { } address) return address.Range;

        var line = Join(at.Row);
        var index = line.IndexOf(at);
        if (index < 0 || line.Text[index] == ' ') return null;

        var (first, last) = (index, index);
        if (IsWord(line.Text[index]))
        {
            while (first > 0 && IsWord(line.Text[first - 1])) first--;
            while (last + 1 < line.Text.Length && IsWord(line.Text[last + 1])) last++;
            // 낱말 뒤의 문장 부호 하나는 뺀다("/etc/hosts." · grep 의 "파일:줄:")
            if (last > index && line.Text[last] is '.' or ':' && char.IsLetterOrDigit(line.Text[last - 1])) last--;
        }

        return line.RangeOf(first, last - first + 1);
    }

    /// <summary>단어를 이루는 글자 — 경로·주소에 쓰는 기호는 넣고, 따옴표·괄호·표의 선·프롬프트 장식은 뺀다.</summary>
    private static bool IsWord(char c)
    {
        if (c < 0x80) return char.IsLetterOrDigit(c) || "-_./~:@%+=".Contains(c);

        return !char.IsWhiteSpace(c) && !char.IsPunctuation(c) && c is not (>= '─' and <= '▟') &&
               char.GetUnicodeCategory(c) != UnicodeCategory.PrivateUse;
    }

    /// <summary>그 줄이 든 이어진 한 줄 전체.</summary>
    public CellRange LineAt(long row)
    {
        var (first, last) = (row, row);
        while (Continues(first - 1)) first--;
        while (Continues(last)) last++;
        return ((first, 0), (last, Columns - 1));
    }

    /// <summary>두 칸을 모서리로 하는 네모 — 줄마다 한 부분.</summary>
    public IEnumerable<CellRange> Block(Cell a, Cell b)
    {
        var (left, right) = (Math.Min(a.Col, b.Col), Math.Max(a.Col, b.Col));
        for (var row = Math.Min(a.Row, b.Row); row <= Math.Max(a.Row, b.Row); row++) yield return Whole(((row, left), (row, right)));
    }

    /// <summary>모두 고를 때 — 지난 출력부터 글이 있는 마지막 줄까지. 대체 화면(vim·less)은 보이는 화면만.</summary>
    public CellRange Everything()
    {
        var first = IsAlternateScreen ? AbsoluteRow(0, 0) : DroppedLines;
        var last = AbsoluteRow(Rows - 1, 0);
        while (last > first && GetAbsoluteLine(last)!.IsBlank) last--;
        return ((first, 0), (last, Columns - 1));
    }

    /// <summary>끝에 반쪽만 걸친 넓은 글자를 온전히 넣는다.</summary>
    public CellRange Whole(CellRange range)
    {
        var (start, end) = range;
        if (GetAbsoluteLine(start.Row) is { } first && start.Col > 0 && start.Col < first.Cells.Length && first.Cells[start.Col].Width == 0)
            start.Col--;
        if (GetAbsoluteLine(end.Row) is { } last && end.Col + 1 < last.Cells.Length && last.Cells[end.Col].Width == 2)
            end.Col++;
        return (start, end);
    }
}
