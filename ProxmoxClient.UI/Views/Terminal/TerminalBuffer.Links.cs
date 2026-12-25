using System.Text;
using System.Text.RegularExpressions;
using Cell = (long Row, int Col);
using CellRange = ((long Row, int Col) Start, (long Row, int Col) End);

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>링크 — 글로 적힌 주소와 프로그램이 글에 걸어 둔 주소(OSC 8). http·https 만 다룬다.</summary>
public sealed partial class TerminalBuffer
{
    /// <summary>화면의 링크. <paramref name="IsHidden" /> 이면 보이는 글이 주소와 달라서 열기 전에 주소를 보여야 한다.</summary>
    public sealed record Link(Uri Address, CellRange Range, bool IsHidden);

    /// <summary>주소 하나가 이만큼 위아래 줄까지 접혀 있어도 알아본다.</summary>
    private const int LinkReach = 20;

    private const int MaxLinks = 10000;

    /// <summary>OSC 8 로 받은 주소 — 칸에는 여기의 번호만 둔다(0 은 링크 아님).</summary>
    private readonly List<string> _links = [string.Empty];

    private readonly Dictionary<string, ushort> _linkNumbers = [];
    private ushort _link;

    /// <summary>
    ///     OSC 8 ; 매개 변수 ; 주소 — 이 뒤에 쓰는 글자에 주소를 건다. 주소가 비었으면 끝. 영문이 아닌 글자가 든 주소는 규격에 어긋나고
    ///     다른 주소처럼 보이게 꾸밀 수 있어 받지 않는다.
    /// </summary>
    private void SetLink(string value)
    {
        var address = value[(value.IndexOf(';') + 1)..];
        if (_linkNumbers.TryGetValue(address, out _link) || !Ascii.IsValid(address) || WebAddress(address) is null) return;

        if (_links.Count > MaxLinks) ForgetLinks();
        _link = (ushort)_links.Count;
        _links.Add(address);
        _linkNumbers[address] = _link;
    }

    /// <summary>표가 가득 찼다 — 지난 링크는 보통 글로 되돌리고 새로 센다.</summary>
    private void ForgetLinks()
    {
        foreach (var line in _scrollback.Concat(_main).Concat(_alt))
            for (var i = 0; i < line.Cells.Length; i++)
                line.Cells[i].Link = 0;
        _links.RemoveRange(1, _links.Count - 1);
        _linkNumbers.Clear();
    }

    /// <summary>그 칸의 링크(없으면 null). <see cref="Gate" /> 안에서 부른다.</summary>
    public Link? LinkAt(Cell at)
    {
        if (GetAbsoluteLine(at.Row) is not { } line || at.Col >= line.Cells.Length) return null;

        if (line.Cells[at.Col].Link is > 0 and var number)
        {
            var range = SameLink(at, number);
            return new Link(new Uri(_links[number]), range, GetText([range]).Replace("\n", string.Empty) != _links[number]);
        }

        return AddressAt(at) is { } address ? new Link(new Uri(address.Text), address.Range, false) : null;
    }

    /// <summary>그 칸에 글로 적힌 주소(없으면 null). 전체 화면 프로그램(tmux)은 화면 끝에서 스스로 줄을 끊으므로 맞닿은 줄까지 본다.</summary>
    private (string Text, CellRange Range)? AddressAt(Cell at)
    {
        var line = Join(at.Row, LinkReach, IsAlternateScreen);
        var index = line.IndexOf(at);
        foreach (var (start, length) in Addresses(line.Text))
            if (index >= start && index < start + length)
                return (line.Text.Substring(start, length), line.RangeOf(start, length));

        return null;
    }

    /// <summary>같은 링크가 걸린 채 이어진 칸들.</summary>
    private CellRange SameLink(Cell at, ushort number)
    {
        bool Same(Cell cell) => GetAbsoluteLine(cell.Row) is { } line && line.Cells[cell.Col].Link == number;
        Cell Before(Cell cell) => cell.Col > 0 ? (cell.Row, cell.Col - 1) : (cell.Row - 1, Columns - 1);
        Cell After(Cell cell) => cell.Col < Columns - 1 ? (cell.Row, cell.Col + 1) : (cell.Row + 1, 0);

        var (start, end) = (at, at);
        while (Same(Before(start))) start = Before(start);
        while (Same(After(end))) end = After(end);
        return (start, end);
    }

    /// <summary>글 속의 주소들.</summary>
    private static IEnumerable<(int Start, int Length)> Addresses(string text)
    {
        foreach (Match match in AddressPattern().Matches(text))
        {
            var length = AddressLength(match.Value);
            if (WebAddress(match.Value[..length]) is not null) yield return (match.Index, length);
        }
    }

    /// <summary>끝의 문장 부호와 짝이 없는 닫는 괄호(주소를 감싼 것)를 뺀 길이.</summary>
    private static int AddressLength(string address)
    {
        var round = address.Count(c => c == '(') - address.Count(c => c == ')');
        var square = address.Count(c => c == '[') - address.Count(c => c == ']');
        for (var length = address.Length; length > 0; length--)
        {
            var last = address[length - 1];
            if (last == ')' && round < 0) round++;
            else if (last == ']' && square < 0) square++;
            else if (!".,;:!?*".Contains(last)) return length;
        }

        return 0;
    }

    private static Uri? WebAddress(string text)
    {
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;
    }

    // 주소에 쓰는 영문 글자만 — "https://…에서" 처럼 조사가 바로 붙는다
    [GeneratedRegex(@"[Hh][Tt][Tt][Pp][Ss]?://[A-Za-z0-9\-._~:/?#\[\]@!$&()*+,;=%]+")]
    private static partial Regex AddressPattern();
}
