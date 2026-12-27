using System.Text;
using ProxmoxClient.UI.Views.Shared;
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
    ///     다른 주소처럼 보이게 꾸밀 수 있어 받지 않는다. 매개 변수(id)까지 같아야 같은 링크다.
    /// </summary>
    private void SetLink(string value)
    {
        var address = value[(value.IndexOf(';') + 1)..];
        if (_linkNumbers.TryGetValue(value, out _link) || !Ascii.IsValid(address) || WebLink.Parse(address) is null) return;

        if (_links.Count > MaxLinks) ForgetLinks();
        _link = (ushort)_links.Count;
        _links.Add(address);
        _linkNumbers[value] = _link;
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
            return new Link(new Uri(_links[number]), range, GetText([range]) != _links[number]);
        }

        return AddressAt(at) is { } address ? new Link(new Uri(address.Text), address.Range, false) : null;
    }

    /// <summary>보이는 출력의 링크 — 새것부터, 같은 주소는 한 번만. <see cref="Gate" /> 안에서 부른다.</summary>
    public List<Link> Links()
    {
        var (links, seen) = (new List<Link>(), new HashSet<string>());
        var ((first, _), (row, _)) = Everything();
        for (; row >= first; row--)
        {
            if (Continues(row - 1, AddressJoining)) continue; // 이어진 줄은 그 첫 줄에서 한 번에 본다

            var line = Join(row, joining: AddressJoining);
            var written = WebLink.Find(line.Text).Where(x => NumberAt(line, x.Start) == 0).Select(x => (x.Start, Address: line.Text.Substring(x.Start, x.Length)));
            var linked = Enumerable.Range(0, line.Cells.Count).Where(i => NumberAt(line, i) != 0 && NumberAt(line, i) != NumberAt(line, i - 1))
                .Select(i => (Start: i, Address: _links[NumberAt(line, i)]));
            foreach (var (start, address) in written.Concat(linked).OrderByDescending(x => x.Start))
                if (seen.Add(address) && LinkAt((line.Cells[start].Row, line.Cells[start].Col)) is { } link)
                    links.Add(link);
        }

        return links;
    }

    /// <summary>이은 줄의 글자에 걸린 링크의 번호(없으면 0).</summary>
    private ushort NumberAt(JoinedLine line, int index)
    {
        return index < 0 || index >= line.Cells.Count ? (ushort)0 : GetAbsoluteLine(line.Cells[index].Row)!.Cells[line.Cells[index].Col].Link;
    }

    /// <summary>글로 적힌 주소를 찾을 때 — 전체 화면 프로그램(tmux)은 화면 끝에서 스스로 줄을 끊으므로 맞닿은 줄까지 본다.</summary>
    private Joining AddressJoining => IsAlternateScreen ? Joining.Edges : Joining.Words;

    /// <summary>그 칸에 글로 적힌 주소(없으면 null).</summary>
    private (string Text, CellRange Range)? AddressAt(Cell at)
    {
        var line = Join(at.Row, LinkReach, AddressJoining);
        var index = line.IndexOf(at);
        foreach (var (start, length) in WebLink.Find(line.Text))
            if (index >= start && index < start + length)
                return (line.Text.Substring(start, length), line.RangeOf(start, length));

        return null;
    }

    /// <summary>같은 링크가 걸린 채 이어진 칸들 — 프로그램이 끊어 들여 쓴 다음 줄까지.</summary>
    private CellRange SameLink(Cell at, ushort number)
    {
        var line = Join(at.Row, LinkReach, Joining.Words);
        var (first, last) = (line.IndexOf(at), line.IndexOf(at));
        if (first < 0) return (at, at); // 줄을 이으며 건너뛴 칸(들여쓰기)

        while (NumberAt(line, first - 1) == number) first--;
        while (NumberAt(line, last + 1) == number) last++;
        return line.RangeOf(first, last - first + 1);
    }
}
