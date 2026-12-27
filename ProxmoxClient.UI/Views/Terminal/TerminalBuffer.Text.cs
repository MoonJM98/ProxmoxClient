using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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

    /// <summary>어떤 줄까지 이어진 것으로 보는가 — 뒤로 갈수록 너그럽다.</summary>
    public enum Joining
    {
        /// <summary>화면 폭에서 저절로 접힌 줄.</summary>
        Wrapped,

        /// <summary>프로그램이 긴 낱말을 스스로 끊어 쓴 줄도(<see cref="BreakColumn" />).</summary>
        Words,

        /// <summary>빈칸 없이 화면 끝에 맞닿기만 해도 — tmux 는 낱말 길이와 상관없이 끊는다.</summary>
        Edges
    }

    /// <summary>그 줄이 든 이어진 한 줄 — 위아래로 <paramref name="reach" /> 줄까지만 잇는다.</summary>
    public JoinedLine Join(long row, int reach = int.MaxValue, Joining joining = Joining.Wrapped)
    {
        var first = row;
        while (first > row - reach && Continues(first - 1, joining)) first--;

        var text = new StringBuilder();
        var cells = new List<(long, int, int)>();
        for (var r = first; GetAbsoluteLine(r) is { } line; r++)
        {
            var used = UsedColumns(r);
            for (var col = r == first ? 0 : StartAfter(r - 1); col < used; col++)
            {
                var cell = line.Cells[col];
                if (cell.Width == 0) continue;

                var glyph = cell.Rune == 0 ? " " : char.ConvertFromUtf32(cell.Rune);
                // 자모를 풀어 쓴 글(macOS 의 파일 이름)도 찾을 수 있게 모아 쓴 꼴로
                if (line.GetExtra(col) is { } extra) glyph = (glyph + extra).Normalize();
                text.Append(glyph);
                while (cells.Count < text.Length) cells.Add((r, col, cell.Width));
            }

            if (r >= row + (long)reach || !Continues(r, joining)) break;
        }

        return new JoinedLine(text.ToString(), cells);
    }

    /// <summary>그 줄이 다음 줄로 이어지는가. 대체 화면(vim·less)의 첫 줄은 지난 출력에 이어진 글이 아니다.</summary>
    internal bool Continues(long row, Joining joining = Joining.Wrapped)
    {
        if (IsAlternateScreen && row < AbsoluteRow(0, 0)) return false;
        if (GetAbsoluteLine(row) is not { } line || GetAbsoluteLine(row + 1) is not { } next) return false;

        return line.ContinuesTo(next) || joining >= Joining.Words && BreakColumn(row) >= 0 ||
               joining == Joining.Edges && !line.Cells[^1].IsEmpty && !next.Cells[0].IsEmpty;
    }

    /// <summary>끊긴 낱말로 보는 가장 짧은 앞부분 — 짧으면 줄 끝에 우연히 닿은 것일 수 있다.</summary>
    private const int MinBroken = 20;

    /// <summary>
    ///     프로그램이 긴 낱말을 화면 끝에서 스스로 끊었으면 다음 줄에서 이어지는 칸, 아니면 -1. Claude Code 는 긴 주소·경로를 이렇게 끊고
    ///     다음 줄을 들여 쓴다. 끊었다는 표시가 없으므로 같은 링크가 걸렸거나 한 줄에 다 들어가지 않는 낱말일 때만 그렇게 본다.
    /// </summary>
    private int BreakColumn(long row)
    {
        var line = GetAbsoluteLine(row)!;
        var (last, next) = (line.Cells[^1], GetAbsoluteLine(row + 1)!.Cells);
        if (last.IsEmpty) return -1;
        if (last.Link != 0)
        {
            var first = Array.FindIndex(next, 0, Columns / 2, cell => !cell.IsEmpty && cell.Rune != '▎'); // 인용문의 세로줄은 건너뛴다
            return first >= 0 && next[first].Link == last.Link ? first : -1;
        }

        var indent = Array.FindIndex(next, 0, Columns / 2, cell => !cell.IsEmpty);
        if (indent < 0 || next[indent].Link != 0 || Continues(row - 1)) return -1; // 앞줄이 저절로 접혔으면 스스로 끊는 프로그램이 아니다
        if (indent == 0 && line.Ended && !IsAlternateScreen && !FocusReporting) return -1; // 보통 셸의 진짜 엔터 — 폭에 딱 맞는 인증서·base64

        var below = Join(row + 1, 0).Text.Trim(' ');
        var (head, tail) = (Join(row, 0).Text.Split(' ')[^1], below.Split(' ')[0]);
        if (head.Length + tail.Length <= Columns - indent || head.Length < MinBroken && !(head + tail).Contains("://")) return -1;

        // 표·구분선, 그리고 새로 시작한 줄(찾은 파일 목록은 줄마다 같은 폴더로 시작한다)은 이어진 글이 아니다
        return head.Any(char.IsLetterOrDigit) && InWord(head[^1]) && InWord(tail[0]) && Root(head) != Root(tail) && !NewStart().IsMatch(below)
            ? indent
            : -1;

        static bool InWord(char c) => char.IsAscii(c) || IsWord(c);
        static string Root(string path) => path.IndexOf('/', 1) is > 0 and var end ? path[..end] : path;
    }

    /// <summary>앞줄에 이어진 것이 아니라 새로 시작한 줄 — 주소, 프롬프트, 옵션.</summary>
    [GeneratedRegex(@"^(https?://|\[?[\w.-]+@[\w.-]+[: ]|--?[A-Za-z][A-Za-z0-9-]*( |$)|[$#%>❯]( |$))")]
    private static partial Regex NewStart();

    /// <summary>그 줄에 이어진 글이 다음 줄에서 시작하는 칸 — 프로그램이 끊은 줄은 들여 쓴 칸을 건너뛴다.</summary>
    internal int StartAfter(long row)
    {
        return Continues(row) ? 0 : Math.Max(0, BreakColumn(row));
    }

    /// <summary>그 줄에서 글로 볼 칸 수 — 넓은 글자가 들어가지 않아 다음 줄로 넘기며 비운 마지막 칸은 뺀다.</summary>
    internal int UsedColumns(long row)
    {
        var cells = GetAbsoluteLine(row)!.Cells;
        return Continues(row) && IsPad(cells[^1]) && GetAbsoluteLine(row + 1)!.Cells[0].Width == 2 ? cells.Length - 1 : cells.Length;
    }

    /// <summary>문단을 화면 폭에 맞춰 나누며 낱말 사이의 빈칸이 줄바꿈이 된 곳(으로 보이는 곳).</summary>
    public const char SpaceBreak = '\v';

    /// <summary>프로그램이 화면 끝에서 글자를 끊은 곳(으로 보이는 곳).</summary>
    public const char EdgeBreak = '\f';

    /// <summary>
    ///     그 줄 끝에 있던 것 — 진짜 엔터면 '\n', 이어진 줄이면 '\0'. 보통 셸의 줄 끝은 정확히 알지만, 화면을 스스로 그리는
    ///     프로그램(Claude Code·man·vim)은 폭에 맞춰 나눈 줄도 엔터와 똑같이 보낸다 — 그런 줄은 짐작해 <see cref="SpaceBreak" /> 나
    ///     <see cref="EdgeBreak" />.
    /// </summary>
    internal char BreakAt(long row)
    {
        if (Continues(row, Joining.Words)) return '\0';
        if (!IsAlternateScreen && !FocusReporting || !NextWordOverflows(row)) return '\n';

        return IsAlternateScreen && Continues(row, Joining.Edges) ? EdgeBreak : SpaceBreak;
    }

    /// <summary>다음 줄의 첫 낱말이 이 줄에 들어가지 않는가. 목록·표·프롬프트와 더 들여 쓴 줄은 새로 시작한 줄이다.</summary>
    private bool NextWordOverflows(long row)
    {
        const int slack = 2; // 끝 한두 칸을 비워 두는 프로그램도 있다(man)
        if (FirstWord(row) is not { } first || FirstWord(row + 1) is not { } next) return false;

        var cells = GetAbsoluteLine(row)!.Cells;
        var last = Array.FindLastIndex(cells, cell => !cell.IsEmpty);
        if (IsFrame(cells[last].Rune) || IsFrame(next.Text[0]) || NewItem().IsMatch(next.Text) || next.Text == first.Text) return false;

        var start = NewItem().IsMatch(first.Text) ? FirstWord(row, first.End)?.Start : first.Start; // 목록 표시 뒤의 글
        return next.Start <= start && last + 2 + next.End - next.Start > Columns - slack;

        static bool IsFrame(int rune) => rune is >= '─' and <= '▟';
    }

    /// <summary>그 줄의 <paramref name="from" /> 칸부터 첫 낱말과 자리(<c>End</c> 는 바로 뒤 칸). 인용문의 세로줄은 건너뛴다. 없으면 null.</summary>
    private (string Text, int Start, int End)? FirstWord(long row, int from = 0)
    {
        if (GetAbsoluteLine(row) is not { Cells: var cells } || from >= cells.Length) return null;

        var start = Array.FindIndex(cells, from, cell => !cell.IsEmpty && cell.Rune != '▎');
        if (start < 0) return null;

        var end = Array.FindIndex(cells, start, cell => cell.IsEmpty);
        if (end < 0) end = cells.Length;
        return (GetText(row, start, row, end - 1), start, end);
    }

    /// <summary>목록의 새 항목, 프롬프트, 셸의 주석.</summary>
    [GeneratedRegex(@"^([-*+•●⏺○◦·]|\d{1,3}[.)]|[$#%>❯]|[\w.-]+@[\w.-]+:.*)$")]
    private static partial Regex NewItem();

    /// <summary>
    ///     두 위치 사이 글자(끝 포함). 저절로 접힌 줄과 프로그램이 끊은 긴 낱말은 붙이고, 줄 끝 공백은 지운다.
    ///     <paramref name="guessed" /> 면 프로그램이 나눈 것으로 보이는 줄 끝은 '\n' 대신 <see cref="BreakAt" /> 의 글자로 둔다.
    /// </summary>
    public string GetText(long startRow, int startCol, long endRow, int endCol, bool guessed = false)
    {
        if (startRow > endRow || startRow == endRow && startCol > endCol)
            (startRow, startCol, endRow, endCol) = (endRow, endCol, startRow, startCol);

        var sb = new StringBuilder();
        lock (Gate)
        {
            var from = startCol;
            for (var r = startRow; r <= endRow; r++)
            {
                if (GetAbsoluteLine(r) is not { } line)
                {
                    from = 0;
                    continue;
                }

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
                var more = r != endRow && Continues(r, Joining.Words);
                sb.Append(more ? s : s.TrimEnd(' '));
                if (r != endRow && !more) sb.Append(guessed ? BreakAt(r) : '\n');
                from = more ? StartAfter(r) : 0;
            }
        }

        return sb.ToString();
    }

    /// <summary>고른 부분들의 글 — 네모로 골랐으면 줄마다 한 부분이다.</summary>
    public string GetText(IEnumerable<CellRange> parts, bool guessed = false)
    {
        lock (Gate)
            return string.Join('\n', parts.Select(p => GetText(p.Start.Row, p.Start.Col, p.End.Row, p.End.Col, guessed)));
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

    /// <summary>커서 줄에서 명령을 실행한다고 적어 둔다(Enter 를 보낼 때).</summary>
    public void MarkCommand()
    {
        lock (Gate) Screen[_y].IsCommand = true;
    }

    /// <summary>
    ///     마지막으로 실행한 명령과 그 결과. 아직 돌고 있으면 나온 데까지이고, 결과가 없는 명령(cd)은 건너뛴다. 없으면 null.
    /// </summary>
    public (string Command, string Output)? LastOutput()
    {
        lock (Gate)
        {
            if (IsAlternateScreen) return null;

            var end = TerminalAssist.CommandFrom(TerminalAssist.TypedLine(this)) is null
                ? AbsoluteRow(Rows, 0) // 프롬프트가 아직 없다
                : TerminalAssist.CursorLine(this).Row;
            for (var row = end - 1; row >= DroppedLines; row--)
            {
                if (!GetAbsoluteLine(row)!.IsCommand) continue;

                var ((start, _), (last, _)) = LineAt(row);
                var output = last + 1 < end ? GetText(last + 1, 0, end - 1, Columns - 1).Trim('\n') : "";
                if (output.Length > 0) return (TerminalAssist.CommandFrom(GetText(start, 0, last, Columns - 1)) ?? "", output);

                row = end = start;
            }

            return null;
        }
    }

    // ------------------------------------------------------------ 고르는 단위

    /// <summary>
    ///     그 칸의 단어 — 주소 위면 주소 전체, 단어가 아닌 기호면 그 글자 하나, 빈칸이면 null.
    /// </summary>
    public CellRange? WordAt(Cell at)
    {
        if (AddressAt(at) is { } address) return address.Range;

        var line = Join(at.Row, joining: Joining.Words);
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
