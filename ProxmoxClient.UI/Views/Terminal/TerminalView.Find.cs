using System.Text;
using Avalonia.Media;

namespace ProxmoxClient.UI.Views.Terminal;

/// <summary>출력에서 찾기 — 지난 출력까지 찾고, 보이는 곳은 모두 칠한다(지금 고른 곳은 진하게).</summary>
public sealed partial class TerminalView
{
    /// <summary>위쪽 몇 줄은 찾기 막대에 가린다 — 고른 곳이 그 아래에 오게 스크롤한다.</summary>
    private const int CoveredRows = 3;

    private string _find = string.Empty;

    /// <summary>지금 고른 곳의 첫 칸.</summary>
    private (long Row, int Col)? _found;

    /// <summary>찾는 글을 바꾼다(대소문자 구별 없음) — 보이는 화면의 맨 아래부터 위로 찾는다. 빈 글이면 그만 찾는다.</summary>
    /// <returns>고른 곳이 위에서 몇 번째인지(없으면 0)와 모두 몇 곳인지.</returns>
    public (int Index, int Count) Find(string text)
    {
        _find = text.Normalize(); // 자모를 풀어 쓴 글(macOS 에서 복사한 파일 이름)도 같게
        _found = null;
        return FindNext(true);
    }

    /// <summary>다음 곳으로 — <paramref name="older" /> 면 위(지난 출력), 아니면 아래. 끝에 닿으면 반대쪽 끝으로.</summary>
    public (int Index, int Count) FindNext(bool older)
    {
        int index;
        List<((long Row, int Col) Start, (long Row, int Col) End)> all;
        lock (Buffer.Gate)
        {
            // 대체 화면(vim·less)에서는 스크롤백을 볼 수 없다
            all = FindIn(Buffer.IsAlternateScreen ? Buffer.AbsoluteRow(0, 0) : Buffer.DroppedLines, long.MaxValue);
            var from = _found ?? (Buffer.AbsoluteRow(Buffer.Rows, ScrollOffset), 0);
            index = older ? all.FindLastIndex(m => m.Start.CompareTo(from) < 0) : all.FindIndex(m => m.Start.CompareTo(from) > 0);
            if (index < 0) index = older ? all.Count - 1 : 0;
            _found = all.Count > 0 ? all[index].Start : null;
        }

        if (_found is { } found) ShowRow(found.Row);
        _surface.InvalidateVisual();
        return all.Count > 0 ? (index + 1, all.Count) : (0, 0);
    }

    private void ShowRow(long absolute)
    {
        var row = absolute - Buffer.AbsoluteRow(0, ScrollOffset);
        if (row < CoveredRows || row >= Buffer.Rows) ScrollBy((int)(Buffer.Rows / 2 - row));
    }

    /// <summary>줄 범위에서 찾은 곳 — 위에서 아래로. 자동 줄바꿈으로 이어진 줄은 한 줄로 본다. <c>Gate</c> 안에서 부른다.</summary>
    private List<((long Row, int Col) Start, (long Row, int Col) End)> FindIn(long first, long last)
    {
        var matches = new List<((long, int), (long, int))>();
        if (_find.Length == 0) return matches;

        while (Buffer.GetAbsoluteLine(first - 1) is { Wrapped: true }) first--;
        var text = new StringBuilder();
        var cells = new List<(long Row, int Col, int Width)>(); // 글자마다 놓인 칸
        for (var row = first; Buffer.GetAbsoluteLine(row) is { } line; row++)
        {
            for (var col = 0; col < line.Cells.Length; col++)
            {
                var cell = line.Cells[col];
                if (cell.Width == 0) continue;

                var glyph = cell.Rune == 0 ? " " : char.ConvertFromUtf32(cell.Rune);
                if (line.GetExtra(col) is { } extra) glyph = (glyph + extra).Normalize();
                text.Append(glyph);
                while (cells.Count < text.Length) cells.Add((row, col, cell.Width));
            }

            if (line.Wrapped && Buffer.GetAbsoluteLine(row + 1) is not null) continue;

            var joined = text.ToString();
            for (var at = 0; (at = joined.IndexOf(_find, at, StringComparison.OrdinalIgnoreCase)) >= 0; at += _find.Length)
            {
                var (start, end) = (cells[at], cells[at + _find.Length - 1]);
                matches.Add(((start.Row, start.Col), (end.Row, end.Col + end.Width - 1)));
            }

            if (row >= last) break;

            text.Clear();
            cells.Clear();
        }

        return matches;
    }

    private void DrawFound(DrawingContext context, int offset)
    {
        if (_find.Length == 0) return;

        var top = Buffer.AbsoluteRow(0, offset);
        foreach (var (start, end) in FindIn(top, top + Buffer.Rows - 1))
            FillCells(context, start, end, offset, start == _found ? _renderer.Brush(0xFF8C1A, 0xB0) : _renderer.Brush(0xFFD24A, 0x55));
    }
}
