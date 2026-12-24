using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>값 앞의 아이콘, 값 아래에 덧붙는 글(재시작 후 적용될 값), 사라질 값의 취소선 — PC 표와 휴대폰 카드가 같이 쓴다.</summary>
public sealed partial class TableTab
{
    private const double IconWidth = 26; // 아이콘 + 사이

    private static string NoteOf(TableRow row, TableColumn column) =>
        column.NoteKey is { } key ? row.Source.GetValueOrDefault(key, string.Empty) : string.Empty;

    private static Control NotedCell(TableRow? row, TableColumn column)
    {
        if (row is null) return new TextBlock();

        var value = new TextBlock { Text = row[column.Key], Margin = default };
        if (column.IsStruck?.Invoke(row.Source) == true) value.TextDecorations = TextDecorations.Strikethrough;
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 5), Children = { value } };
        if (NoteOf(row, column) is { Length: > 0 } note) lines.Children.Add(NoteLine(note));

        var cell = new DockPanel { Margin = CellMargin };
        if (RowIcon(row, column) is { } icon) cell.Children.Add(icon);
        cell.Children.Add(lines);
        return cell;
    }

    private static TextBlock NoteLine(string text)
    {
        return new TextBlock { Text = text, Foreground = Brush("BrushWarn"), [!TextBlock.FontSizeProperty] = TextScale.Font(13), Margin = new(0, 2, 0, 0) };
    }

    private static Avalonia.Controls.Shapes.Path? RowIcon(TableRow row, TableColumn column)
    {
        return column.Icon is { } icon
            ? new Avalonia.Controls.Shapes.Path
            {
                Classes = { "icon" }, Data = Icon(icon(row.Source)), [!WidthProperty] = TextScale.Size(16), [!HeightProperty] = TextScale.Size(16), Opacity = 0.7,
                Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
            }
            : null;
    }
}
