using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     휴대폰의 목록 — 한눈에 볼 것만 담은 카드(제목 · 상태 칩 · 요약 한 줄)이고, 누르면 아래에서 상세 시트가 올라와
///     모든 열과 이 항목의 작업을 보여 준다. 상태의 이름과 색은 PC 의 표도 같이 쓴다.
/// </summary>
public sealed partial class TableTab
{
    private readonly ObservableCollection<TableRow> _cards = [];
    private readonly int _titleColumn;
    private readonly int _statusColumn;
    private readonly List<int> _summaryColumns;

    private RefreshContainer CreateCards()
    {
        var list = new ListBox { ItemsSource = _cards, ItemTemplate = CardTemplate(), Classes = { "cards" } };
        var held = false; // 길게 누른 손가락을 떼거나 마우스 오른쪽 단추를 눌러도 줄이 골라진다 — 그때는 열지 않는다
        list.AddHandler(PointerPressedEvent, (_, e) => held = e.GetCurrentPoint(null).Properties.IsRightButtonPressed, RoutingStrategies.Tunnel);
        // 카드를 누르면 바로 상세 시트(고른 상태는 남기지 않는다 — 다시 눌러도 열리게)
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not TableRow row) return;

            list.SelectedItem = null;
            if (held) return;

            if (TapOpens && CanActivate(row)) Activate(row);
            else _ = ShowDetailAsync(row);
        };
        // 길게 누르기 → 상세 시트(누르면 바로 여는 목록에서도 작업을 고를 수 있게)
        list.ContextRequested += (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is not TableRow row) return;

            e.Handled = held = true;
            _ = ShowDetailAsync(row);
        };
        var pull = new RefreshContainer { Content = list };
        pull.RefreshRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            await ReloadAsync();
            deferral.Complete();
        };
        return pull;
    }

    /// <summary>제목 열(상태 열이 아닌 첫 열 또는 Title)과 상태 열(status·state 또는 Status·Chip, 없으면 -1).</summary>
    private static (int Title, int Status) PickTitleAndStatus(IReadOnlyList<TableColumn> columns)
    {
        var status = IndexOf(columns, c => c.Mobile == MobileColumn.Status || c.Mobile == MobileColumn.Chip && !PlatformInfo.IsDesktop);
        if (status < 0)
            status = IndexOf(columns, c => c.Mobile == MobileColumn.Auto && c.Key is "status" or "state" or "active-state" or "health");
        var title = IndexOf(columns, c => c.Mobile == MobileColumn.Title);
        if (title < 0) title = IndexOf(columns, (c, i) => i != status && c.Mobile != MobileColumn.Detail);
        return (Math.Max(0, title), status == title ? -1 : status);
    }

    /// <summary>요약 줄 열 — Summary 로 정한 열, 없으면 제목·상태 다음의 글자 열 둘(체크 열은 시트에서만).</summary>
    private static List<int> PickSummary(IReadOnlyList<TableColumn> columns, int title, int status)
    {
        var chosen = Enumerable.Range(0, columns.Count).Where(i => columns[i].Mobile == MobileColumn.Summary).ToList();
        if (chosen.Count > 0) return chosen;

        return Enumerable.Range(0, columns.Count)
            .Where(i => i != title && i != status && columns[i].Mobile == MobileColumn.Auto &&
                        !TableFormats.IsCheck(columns[i].Format))
            .ToList(); // 비어 있지 않은 앞의 둘만 쓴다(행마다 다르다)
    }

    private static int IndexOf(IReadOnlyList<TableColumn> columns, Func<TableColumn, bool> match) =>
        IndexOf(columns, (c, _) => match(c));

    private static int IndexOf(IReadOnlyList<TableColumn> columns, Func<TableColumn, int, bool> match)
    {
        for (var i = 0; i < columns.Count; i++)
            if (match(columns[i], i)) return i;
        return -1;
    }

    /// <summary>상태를 나타내는 열은 서버의 말(HEALTH_WARN·started …) 대신 화면 이름으로 보인다.</summary>
    private static TableColumn WithStateNames(TableColumn column, bool isStatus)
    {
        if (column.Format is not null || !isStatus && !column.Key.EndsWith("state", StringComparison.Ordinal)) return column;

        return column with { Format = StatusChip.NameOf };
    }

    private static string RawOf(TableRow row, TableColumn column)
    {
        return row.Source.TryGetValue(column.Key, out var raw) ? raw : string.Empty;
    }

    /// <summary>상태 이름과 뜻 — 체크 열이면 사용/사용 안 함, 작업(upid 가 있는 행)이면 실패 까닭까지.</summary>
    private (string Text, StatusLevel Level)? StatusOf(TableRow row)
    {
        if (_columns.FirstOrDefault(c => c.IsProblem && row[c.Key].Length > 0) is { } problem) return (L.T(problem.HeaderKey), StatusLevel.Error);
        if (_statusColumn < 0) return null;

        var column = _columns[_statusColumn];
        if (_grid is null && column.MobileText?.Invoke(row.Source) is { Length: > 0 } state)
            return (StatusChip.NameOf(state), StatusChip.LevelOf(state));

        if (column.Mobile == MobileColumn.Chip) return null;

        if (TableFormats.IsCheck(column.Format))
            return row[column.Key] == TableFormats.CheckValue
                ? (L.T("Common_Enabled"), StatusLevel.Good)
                : (L.T("Common_Disabled"), StatusLevel.Neutral);

        var raw = RawOf(row, column);
        if (row.Source.ContainsKey("upid"))
        {
            var level = StatusNames.TaskLevel(raw);
            return (level == StatusLevel.Error ? $"{StatusNames.Task(raw)}: {raw}" : StatusNames.Task(raw), level);
        }

        return raw is "" or "-" ? null : (row[column.Key], StatusChip.LevelOf(raw));
    }

    private string CellText(TableRow row, TableColumn column) =>
        TableFormats.IsCheck(column.Format)
            ? L.T(row[column.Key] == TableFormats.CheckValue ? "GuestOptions_Yes" : "GuestOptions_No")
            : row[column.Key];

    private string CardTextOf(TableRow row, TableColumn column) =>
        column.MobileText is { } text ? text(row.Source) : CellText(row, column);

    /// <summary>PC 표의 사용률 막대가 주황·빨강이 될 만큼 찼는지.</summary>
    private static StatusLevel UsageOf(TableRow row, TableColumn column) =>
        IsUsage(column) && double.TryParse(RawOf(row, column), NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio)
            ? StatusNames.UsageLevel(ratio * 100)
            : StatusLevel.Neutral;

    private static Run UsageRun(string text, StatusLevel level)
    {
        var run = new Run(text);
        if (level != StatusLevel.Neutral) run.Foreground = Conv.LevelBrush(level);
        return run;
    }

    private static string CardNoteOf(TableRow row, TableColumn column) =>
        column.MobileNoteKey is { } key && row.Source.TryGetValue(key, out var brief) ? brief : NoteOf(row, column);

    /// <summary>줄여 적은 값(볼륨 이름 등)은 전체로, 비었으면 그 뜻으로.</summary>
    private string FullText(TableRow row, TableColumn column) =>
        column.Full?.Invoke(row.Source) ?? (column.Format == TableFormats.VolumeName ? RawOf(row, column)
            : TableFormats.IsCheck(column.Format) ? CellText(row, column) : TextOf(row, column));

    private static bool IsShown(TableColumn column, IEnumerable<TableRow> rows) =>
        !column.HideWhenEmpty || rows.Any(row => RawOf(row, column).Length > 0);

    /// <summary>아이콘 · 제목 · 상태 칩 / 요약 한 줄(값만 · 로 이어서) / 덧붙는 글 · 오른쪽 ›.</summary>
    private FuncDataTemplate<TableRow> CardTemplate()
    {
        return new FuncDataTemplate<TableRow>((row, _) =>
        {
            var grid = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto,Auto"), RowDefinitions = RowDefinitions.Parse("Auto,Auto,Auto"),
                Margin = new Thickness(0, 4), MinHeight = 40
            };
            if (row is null) return grid;

            if (RowIcon(row, _columns[_titleColumn]) is { } icon) grid.Children.Add(icon);
            var title = TableFormats.VolumeName(CardTextOf(row, _columns[_titleColumn]));
            var heading = new TextBlock
            {
                Text = title.Length > 0 ? title : "—", FontWeight = FontWeight.SemiBold, [!TextBlock.FontSizeProperty] = TextScale.Font(15),
                TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = 1
            };
            if (LevelOf(row, _columns[_titleColumn]) is not StatusLevel.Neutral and var level) heading.Foreground = StatusChip.BrushOf(level);
            grid.Children.Add(heading);

            if (StatusOf(row) is { } status)
            {
                var chip = StatusChip.Create(status.Text, status.Level);
                chip.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(chip, 2);
                grid.Children.Add(chip);
            }

            // 정한 요약 열은 모두, 자동이면 비어 있지 않은 앞의 둘만
            var explicitSummary = _columns.Any(c => c.Mobile == MobileColumn.Summary);
            var summary = _summaryColumns.Select(i => (Text: CardTextOf(row, _columns[i]), Level: UsageOf(row, _columns[i])))
                .Where(part => part.Text.Length > 0).Take(explicitSummary ? int.MaxValue : 2).ToList();
            if (summary.Count > 0)
            {
                var line = new TextBlock
                {
                    Text = string.Join(" · ", summary.Select(part => part.Text)), Foreground = Brush("BrushDim"), [!TextBlock.FontSizeProperty] = TextScale.Font(13),
                    TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0)
                };
                if (summary.Exists(part => part.Level != StatusLevel.Neutral))
                    line.Inlines!.AddRange(summary.SelectMany((part, i) => new[] { new Run(i > 0 ? " · " : ""), UsageRun(part.Text, part.Level) }));
                if (_summaryColumns.Exists(i => _columns[i].IsStruck?.Invoke(row.Source) == true))
                    line.TextDecorations = TextDecorations.Strikethrough;
                Grid.SetRow(line, 1);
                Grid.SetColumn(line, 1);
                Grid.SetColumnSpan(line, 2);
                grid.Children.Add(line);
            }
            else
            {
                grid.RowDefinitions = RowDefinitions.Parse("*"); // 제목뿐이면 가운데에
            }

            if (_summaryColumns.Select(i => CardNoteOf(row, _columns[i])).FirstOrDefault(note => note.Length > 0) is { } added)
            {
                var note = NoteLine(added);
                note.TextWrapping = TextWrapping.Wrap;
                Grid.SetRow(note, 2);
                Grid.SetColumn(note, 1);
                Grid.SetColumnSpan(note, 2);
                grid.Children.Add(note);
            }

            var chevron = new Avalonia.Controls.Shapes.Path
            {
                Classes = { "icon" }, [!WidthProperty] = TextScale.Size(14), [!HeightProperty] = TextScale.Size(14), Data = Icon("IconChevronRight"), Opacity = 0.5,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
            };
            Grid.SetColumn(chevron, 3);
            Grid.SetRowSpan(chevron, 3);
            grid.Children.Add(chevron);
            return grid;
        });
    }

    /// <summary>
    ///     상세 시트 — 모든 열(빈 값은 —)과 표에 없는 서버 필드, 이 항목에 할 수 있는 작업.
    ///     고른 작업은 시트가 닫힌 뒤 그 항목으로 실행한다.
    /// </summary>
    private async Task ShowDetailAsync(TableRow row)
    {
        if (_running) return;

        var fields = _columns.Where(c => IsShown(c, [row]))
            .Select(c => (L.T(c.HeaderKey), $"{FullText(row, c)}\n{NoteOf(row, c)}".TrimEnd())).ToList();
        var shownKeys = _columns.SelectMany(c => new[] { c.Key, c.NoteKey }).ToHashSet(StringComparer.Ordinal);
        // '_' 로 시작하는 것은 화면이 줄을 찾으려고 넣은 값이다
        var extra = row.Source.Where(pair => !shownKeys.Contains(pair.Key) && !pair.Key.StartsWith('_'))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (pair.Key, pair.Value)).ToList();
        var actions = new List<SheetAction>();
        if (CanOpen(row)) actions.Add(new SheetAction(L.T("TableTab_Open"), "IconChevronRight", true, false, null));
        foreach (var action in _rowActions.Where(a => Applies(a, row)))
            actions.Add(new SheetAction(LabelOf(action, row), action.IconKey, false, action.IsDanger, action, Task.FromResult(LackOf([action], row))));
        if (CopyPart is { } part && part.Of(row.Source) is { Length: > 0 } text)
            actions.Add(new SheetAction(L.T(part.LabelKey), "IconCopy", false, false, text));

        var title = _columns[_titleColumn].MobileText?.Invoke(row.Source) ?? FullText(row, _columns[_titleColumn]);
        var status = StatusOf(row);
        var sheet = new RowDetailSheet(title.Length > 0 ? title : "—", status?.Text, status?.Level ?? StatusLevel.Neutral,
            fields, extra, actions);
        await AppServices.Dialogs.ShowSheetAsync(sheet);

        switch (sheet.Chosen)
        {
            case { Tag: TableAction action }:
                await RunActionAsync(action, row);
                break;
            case { Tag: string copied }:
                await ClipboardHelper.SetTextAsync(copied);
                break;
            case { Tag: null }:
                Open(row);
                break;
        }
    }
}
