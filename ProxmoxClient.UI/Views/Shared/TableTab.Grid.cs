using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Main;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>PC·태블릿의 표 — 정렬, 열 폭, 상태 색, 잘린 값 툴팁, 오른쪽 클릭 메뉴.</summary>
public sealed partial class TableTab
{
    private const double MaxStatusWidth = 210; // 실패 까닭은 길다 — 전체는 툴팁으로
    private const double MinFillColumnWidth = 200;
    private const double SqueezedColumnWidth = 120;
    private const double MinColumnWidth = 40; // 손으로 줄일 수 있는 데까지
    private const double ResizeEdge = 5; // DataGrid 가 열 경계로 보는 머리글 양 끝
    private static readonly Thickness CellMargin = new(2, 0); // 칸 여백 6 과 더해 머리글 글자와 왼쪽을 맞춘다
    private const double CellPadding = 20; // 칸 여백 + 구분선
    private const double TagPadding = 14; // 태그 알약의 좌우 여백
    private const double DotWidth = 15; // 상태 열의 점 + 사이
    private const double BarWidth = 64; // 사용률 열의 막대 + 사이
    private const double LineHeight = 16;
    private const double HeaderPadding = 38; // 머리글 여백(8+8) + 정렬 화살표 + 구분선

    private readonly DataGrid? _grid;
    private readonly DataGridCollectionView? _view;

    /// <summary>내용에 맞춘 열 폭 — 이것과 다르면 사용자가 끌어 바꾼 열이다.</summary>
    private double[] _fitted = [];

    /// <summary>상태(실패 까닭까지 적는다)를 다 보이는 데 드는 폭 — 좁은 표는 이보다 좁힌다.</summary>
    private double _statusWidth;

    private DataGrid CreateGrid()
    {
        var grid = new DataGrid
        {
            CanUserSortColumns = true, CanUserResizeColumns = true, [!FontSizeProperty] = TextScale.Font(13), ItemsSource = _view,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Brush("BrushBorder")
        };
        grid.Styles.Add(new Style(x => x.OfType<DataGridCell>().Descendant().OfType<TextBlock>())
        {
            Setters =
            {
                new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis),
                new Setter(MarginProperty, CellMargin)
            }
        });
        if (_columns.Any(c => c.NoteKey is not null)) grid.RowHeight = double.NaN; // 덧붙는 글이 있는 행만 두 줄 높이로
        for (var i = 0; i < _columns.Count; i++) grid.Columns.Add(CreateColumn(_columns[i], i == _statusColumn));
        grid.LoadingRow += (_, e) =>
        {
            e.Row.Classes.Set("off", e.Row.DataContext is TableRow row && IsOff(row));
            FitHeight(e.Row);
        };
        TextScale.Watch(grid, ratio =>
        {
            foreach (var row in grid.GetVisualDescendants().OfType<DataGridRow>()) FitHeight(row);
            FitColumns(ratio);
        });
        grid.SizeChanged += (_, e) =>
        {
            if (PlatformInfo.IsTouch && e.WidthChanged) FitNewWidth();
            else FitFillColumns();
        };
        grid.SelectionChanged += (_, _) =>
        {
            if (!_arranging) UpdateActionState();
        };
        grid.DoubleTapped += (_, e) =>
        {
            if (RowAt(e.Source) is { } row) Activate(row);
        };
        grid.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || Selected is not { } row || !CanActivate(row)) return;

            e.Handled = true; // 표는 Enter 로 다음 줄로 간다
            Activate(row);
        }, RoutingStrategies.Tunnel);
        // 두 줄짜리 행이 있으면 DataGrid 가 높이를 잘못 어림해, 화살표로 간 맨 끝 줄이 화면 밖에 남는다
        grid.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
                Dispatcher.UIThread.Post(() => grid.ScrollIntoView(grid.SelectedItem, null));
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        LetColumnsShrink(grid);
        grid.PointerMoved += ShowCutText;
        grid.ContextRequested += ShowCellMenu;
        Tables.CopyOnKey(grid, row => RowText((TableRow)row));
        AddDragging(grid);
        return grid;
    }

    /// <summary>두 줄로 나눈 값(IPv4·IPv6 주소)이 있으면 한 줄만큼 높게.</summary>
    private void FitHeight(DataGridRow row)
    {
        var isTall = row.DataContext is TableRow data && _columns.Any(column => data[column.Key].TrimEnd().Contains('\n'));
        row.Height = isTall ? _grid!.RowHeight + TextScale.Of(LineHeight) : double.NaN;
    }

    /// <summary>
    ///     머리글 경계를 끄는 대로 열 폭과 최소 폭을 함께 바꾼다 — 맞춘 폭이 곧 최소 폭이라(<see cref="FitColumns" />) 그대로 두면 좁아지지 않고,
    ///     옆으로 넘치는 표에서는 DataGrid 가 폭을 바꾸지 않는다.
    /// </summary>
    private static void LetColumnsShrink(DataGrid grid)
    {
        (DataGridColumn Column, double Width, double From)? drag = null;
        grid.AddHandler(PointerPressedEvent, (_, e) =>
        {
            drag = null;
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is not { } header) return;

            var shown = grid.Columns.Where(c => c.IsVisible).ToList();
            var at = shown.FindIndex(c => Equals(c.Header, header.Content));
            var x = e.GetPosition(header).X;
            if (x <= ResizeEdge) at--; // 머리글의 왼쪽 끝은 앞 열의 경계다
            else if (x < header.Bounds.Width - ResizeEdge) return;

            if (at >= 0 && shown[at].Width.IsAbsolute) drag = (shown[at], shown[at].ActualWidth, e.GetPosition(grid).X);
        }, RoutingStrategies.Tunnel);
        grid.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (drag is not { } from || !e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed) return;

            var width = Math.Max(MinColumnWidth, from.Width + e.GetPosition(grid).X - from.From);
            from.Column.MinWidth = width;
            from.Column.Width = new DataGridLength(width);
        }, RoutingStrategies.Tunnel);
    }

    private static TableRow? RowAt(object? source)
    {
        return (source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext as TableRow;
    }

    private DataGridColumn CreateColumn(TableColumn column, bool isStatus)
    {
        var fill = column.Width <= 0;
        var text = new Binding($"[{column.Key}]") { Mode = BindingMode.OneWay };
        Func<TableRow?, Control>? cell = TableFormats.IsCheck(column.Format) ? row => CheckCell(row, column)
            : isStatus ? StatusCell
            : IsUsage(column) ? row => UsageCell(row, column)
            : column.Icon is not null || column.NoteKey is not null ? row => NotedCell(row, column)
            : column.Colored || column.IsProblem || column.Blank is not null ? row => MeaningCell(row, column)
            : IsTags(column) ? row => new TagList { Tags = GuestTags.Split(row is null ? "" : RawOf(row, column)), Margin = CellMargin }
            : null;
        DataGridColumn created = cell is null
            ? new DataGridTextColumn { Binding = text }
            : new DataGridTemplateColumn
            {
                ClipboardContentBinding = text, CellTemplate = new FuncDataTemplate<TableRow>((row, _) => cell(row))
            };
        created.Header = L.T(column.HeaderKey);
        created.IsVisible = IsShown(column, []); // 읽기 전에도 쓰지 않을 열을 보이지 않는다
        created.Width = fill ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(column.Width);
        created.CustomSortComparer = new RowComparer(column, _owners);
        created.CanUserSort = true; // 정하지 않으면 그려서 보이는 열(상태·체크·막대)은 눌러도 정렬되지 않는다
        return created;
    }

    private Control CheckCell(TableRow? row, TableColumn column)
    {
        var on = row?[column.Key] == TableFormats.CheckValue;
        if (row is not null && column.Press?.FirstOrDefault(a => Allows(a, row)) is { } press) return PressCell(row, column, on, press);

        var mark = new TextBlock { Text = on ? "✓" : "–", Classes = { "dim" }, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        if (on && row is not null && !IsOff(row)) mark.Foreground = Brush("BrushOk");
        return mark;
    }

    /// <summary>누르면 바뀌는 체크 칸 — 표시는 서버가 바꾼 뒤 다시 읽을 때 바뀐다.</summary>
    private CheckBox PressCell(TableRow row, TableColumn column, bool on, TableAction press)
    {
        var box = new CheckBox { IsChecked = on, MinHeight = 0, Margin = CellMargin, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, L.T(column.HeaderKey));
        ToolTip.SetTip(box, L.T(press.LabelKey));
        box.Click += async (_, _) =>
        {
            box.IsChecked = on;
            _grid!.SelectedItem = row;
            await RunActionAsync(press, row);
        };
        return box;
    }

    /// <summary>뜻을 색으로도 보이는 값, 비었으면 그 뜻을 흐리게.</summary>
    private TextBlock MeaningCell(TableRow? row, TableColumn column)
    {
        if (row is null) return new TextBlock();

        var cell = new TextBlock { Text = TextOf(row, column), VerticalAlignment = VerticalAlignment.Center };
        if (row[column.Key].Length == 0)
        {
            cell.Classes.Add("subtle");
        }
        else if (!IsOff(row) && LevelOf(row, column) is not StatusLevel.Neutral and var level)
        {
            cell.Foreground = StatusChip.BrushOf(level);
        }

        return cell;
    }

    private static StatusLevel LevelOf(TableRow row, TableColumn column) =>
        column.IsProblem ? StatusLevel.Error : column.Colored ? StatusChip.LevelOf(row[column.Key]) : StatusLevel.Neutral;

    /// <summary>칸의 글 — 비었으면 그 뜻.</summary>
    private static string TextOf(TableRow row, TableColumn column) =>
        row[column.Key] is { Length: > 0 } text ? text : column.Blank?.Invoke(row.Source) ?? string.Empty;

    private static bool IsUsage(TableColumn column) => column.Format == TableFormats.Percent;

    private static bool IsTags(TableColumn column) => column.Format == GuestTags.Text;

    /// <summary>사용률 — 막대와 숫자(값이 없으면 빈칸).</summary>
    private static Control UsageCell(TableRow? row, TableColumn column)
    {
        if (row is null || !double.TryParse(RawOf(row, column), NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio))
            return new TextBlock();

        var bar = new ProgressBar
        {
            Classes = { "usage", "level" }, Value = ratio * 100, Width = BarWidth - 8, Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(bar, Dock.Left);
        return new DockPanel
        {
            Margin = CellMargin,
            Children = { bar, new TextBlock { Text = row[column.Key], VerticalAlignment = VerticalAlignment.Center, Margin = default } }
        };
    }

    /// <summary>꺼 둔 항목(사용하지 않는 백업 작업·사용자 등)과 지울 예정인 SDN 항목 — 흐리게 보인다.</summary>
    private bool IsOff(TableRow row)
    {
        if (_statusColumn < 0) return false;

        var status = _columns[_statusColumn];
        return TableFormats.IsCheck(status.Format) ? row[status.Key] != TableFormats.CheckValue : RawOf(row, status) is "deleted" or "disabled";
    }

    /// <summary>색 점과 이름 — 문제(경고·오류)는 글자도 그 색으로.</summary>
    private Control StatusCell(TableRow? row)
    {
        if (row is null || StatusOf(row) is not { } status) return new TextBlock();

        var brush = StatusChip.BrushOf(status.Level);
        var dot = new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 8, Height = 8, Fill = brush, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, DotWidth - 8, 0)
        };
        DockPanel.SetDock(dot, Dock.Left);
        var name = new TextBlock { Text = status.Text, VerticalAlignment = VerticalAlignment.Center, Margin = default };
        if (status.Level is StatusLevel.Warning or StatusLevel.Error) name.Foreground = brush;
        return new DockPanel { Margin = CellMargin, Children = { dot, name } };
    }

    /// <summary>
    ///     열 폭을 내용에 맞춘다(지정 폭 이상 · MaxWidth 이하, 좁은 표는 내용만큼만) — 새로 읽을 때는 넓히기만 하고, 사용자가 바꾼 열은 두고, 채움 열은 뺀다.
    ///     글자 크기가 바뀌었으면(<paramref name="ratio" />) 처음부터 다시 맞추고, 사용자가 바꾼 열은 그 비율로 바꾼다.
    /// </summary>
    private void FitColumns(double ratio = 1)
    {
        if (_grid is null || !_grid.IsAttachedToVisualTree()) return; // 떨어져 있는 동안 읽은 줄은 다시 붙을 때 맞춘다

        if (_fitted.Length == 0) _fitted = new double[_columns.Count];
        // 표가 실제로 쓰는 글꼴(앱 글꼴 Pretendard)로 잰다 — 기본 글꼴로 재면 한글 머리글이 몇 px 모자라 잘렸다
        var face = new Typeface(_grid.FontFamily);
        var headerFace = new Typeface(_grid.FontFamily, FontStyle.Normal, FontWeight.SemiBold);
        for (var i = 0; i < _columns.Count; i++)
        {
            var column = _columns[i];
            var shown = _grid.Columns[i];
            if (column.Width <= 0) continue;

            if (IsResized(i))
            {
                if (ratio == 1) continue;

                _fitted[i] *= ratio;
                shown.MinWidth *= ratio;
                shown.Width = new DataGridLength(shown.Width.Value * ratio);
                continue;
            }

            // 체크 열은 머리글만큼이면 된다. 글자가 커져도 지정 폭은 그대로 — 모자란 열만 내용이 넓힌다
            var least = TableFormats.IsCheck(column.Format) || IsNarrow ? 0 : Math.Min(column.Width, TextScale.Of(column.Width));
            if (ratio == 1) least = Math.Max(least, _fitted[i]);
            // 머리글은 여백 + 정렬 화살표 자리 + 열 나눔 손잡이까지 — 칸보다 더 넉넉해야 한글 머리글이 잘리지 않는다
            var widest = TextWidth(L.T(column.HeaderKey), headerFace) + HeaderPadding;
            var isStatus = i == _statusColumn && !TableFormats.IsCheck(column.Format);
            var padding = CellPadding + (isStatus ? DotWidth : IsUsage(column) ? BarWidth : column.Icon is not null ? TextScale.Of(IconWidth) : 0);
            foreach (var row in _rows)
                widest = Math.Max(widest, TextWidth(isStatus ? StatusOf(row)?.Text ?? "" : TextOf(row, column), face) + padding
                    + (IsTags(column) ? TagPadding * GuestTags.Split(RawOf(row, column)).Length : 0));
            var width = Math.Clamp(Math.Ceiling(widest), least, Math.Max(least, TextScale.Of(LimitOf(i))));
            if (i == _statusColumn && IsNarrow) _statusWidth = width; // 다른 열을 정한 뒤 남는 자리에 맞춘다
            else SetWidth(i, width);
        }

        FitFillColumns();
        Dispatcher.UIThread.Post(_grid.InvalidateMeasure); // 다시 재지 않으면 바꾸기 전의 폭으로 옆으로 밀리는 막대가 남는다
    }

    /// <summary>태블릿을 돌리거나 폴더블을 폈다 — 좁은 표와 넓은 표는 열 폭이 달라 처음부터 다시 맞춘다.</summary>
    private void FitNewWidth()
    {
        for (var i = 0; i < _fitted.Length; i++)
            if (!IsResized(i)) _fitted[i] = 0;
        FitColumns();
    }

    private void SetWidth(int column, double width)
    {
        _fitted[column] = width;
        _grid!.Columns[column].MinWidth = width; // 없으면 좁은 창에서 옆으로 밀리지 않고 열이 눌려 글자가 안 보인다
        _grid.Columns[column].Width = new DataGridLength(width);
    }

    private bool IsResized(int column) => _fitted[column] > 0 && Math.Abs(_grid!.Columns[column].Width.Value - _fitted[column]) > 0.5;

    private double LimitOf(int column) =>
        column == _statusColumn && !TableFormats.IsCheck(_columns[column].Format) ? MaxStatusWidth : _columns[column].MaxWidth;

    /// <summary>
    ///     조금 모자라면 글자와 함께 넓힌 긴 값의 열을 원래 한도로, 그다음 채움 열을 좁혀 모든 열을 보인다 —
    ///     그래도 모자라 옆으로 밀어야 하면 채움 열까지만이라도 처음에 보이게 하고, 그것도 안 되면 읽을 만한 폭을 둔다.
    /// </summary>
    private void FitFillColumns()
    {
        ShowColumns();
        var shown = _grid!.Columns.Where(c => c.IsVisible).ToList();
        var fills = shown.Where(c => c.Width.IsStar).ToList();
        double Room(int columns) => (InnerWidth - shown.Take(columns).Except(fills).Sum(c => c.Width.Value)) / fills.Count;

        for (var i = 0; i < _fitted.Length && Room(shown.Count) < SqueezedColumnWidth; i++)
            if (_fitted[i] > LimitOf(i) && !IsResized(i)) SetWidth(i, LimitOf(i));

        var room = Room(shown.Count);
        if (room < SqueezedColumnWidth) room = Room(shown.FindLastIndex(c => c.Width.IsStar));
        foreach (var column in fills)
            column.MinWidth = room < SqueezedColumnWidth ? MinFillColumnWidth : Math.Min(room, MinFillColumnWidth);

        // 옆으로 밀어도 누구의 값인지 보이게 이름까지는 붙들어 둔다 — 좁은 표에서는 다른 열을 볼 자리가 없어진다
        var named = _grid.Columns.Take(_titleColumn + 1).Where(shown.Contains).Sum(c => c.Width.IsStar ? c.MinWidth : c.Width.Value);
        _grid.FrozenColumnCount = named * 2 < _grid.Bounds.Width ? _titleColumn + 1 : 0;
    }

    /// <summary>열이 쓸 수 있는 폭 — 손가락 화면의 스크롤 막대는 표 위에 얹히므로 테두리만 뺀다.</summary>
    private double InnerWidth => _grid!.Bounds.Width - (PlatformInfo.IsTouch ? 2 : Tables.ChromeWidth);

    /// <summary>손가락으로 쓰는 좁은 표(세워 든 태블릿·펼친 폴더블).</summary>
    private bool IsNarrow => PlatformInfo.IsTouch && _grid!.Bounds.Width < NavWindow.NarrowWidth - 2 * PageMargin.Side;

    /// <summary>
    ///     값이 있는 열을 보인다. 좁은 표는 옆으로 밀지 않아도 되게 덜 급한 열을 오른쪽부터 뺀다 — 휴대폰에서 상세에만 두는 열, 그다음 요약.
    ///     뺀 값은 메뉴의 [자세히]에 있다.
    /// </summary>
    private void ShowColumns()
    {
        var shown = Enumerable.Range(0, _columns.Count).Where(i => IsShown(_columns[i], _rows)).ToList();
        var dropped = new List<int>();
        if (IsNarrow)
        {
            foreach (var i in shown.Where(i => i != _titleColumn && i != _statusColumn && !_columns[i].IsProblem && _columns[i].Mobile != MobileColumn.Chip)
                         .OrderBy(_summaryColumns.Contains).ThenByDescending(i => i))
            {
                if (Room(_summaryColumns.Contains(i)) >= 0) break;

                dropped.Add(i);
            }

            if (_statusColumn >= 0 && _columns[_statusColumn].Width > 0 && !IsResized(_statusColumn))
                SetWidth(_statusColumn, Math.Min(_statusWidth, SpaceOf(_statusColumn, true) + Math.Max(0, Room(true))));
        }

        for (var i = 0; i < _columns.Count; i++) _grid!.Columns[i].IsVisible = shown.Contains(i) && !dropped.Contains(i);
        _dropped.Text = L.T("Tables_DroppedColumns", string.Join(", ", dropped.Order().Select(i => L.T(_columns[i].HeaderKey))));
        _dropped.IsVisible = dropped.Count > 0 && _rows.Count > 0;

        // 까닭까지 적은 긴 상태는 요약 열을 빼기 전에 지정 폭까지 줄인다(shortStatus)
        double Room(bool shortStatus) => InnerWidth - shown.Except(dropped).Sum(i => SpaceOf(i, shortStatus));

        double SpaceOf(int i, bool shortStatus) => _columns[i].Width <= 0 ? SqueezedColumnWidth
            : i != _statusColumn || IsResized(i) ? _grid!.Columns[i].Width.Value
            : shortStatus ? Math.Min(_statusWidth, TextScale.Of(_columns[i].Width)) : _statusWidth;
    }

    private static double TextWidth(string text, Typeface face)
    {
        return text.Length == 0
            ? 0
            : new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, TextScale.Of(13), Brushes.Black)
                .WidthIncludingTrailingWhitespace;
    }

    /// <summary>말줄임되거나 줄여 적은 칸에 마우스가 닿으면 전체 값을 툴팁으로 보인다.</summary>
    private void ShowCutText(object? sender, PointerEventArgs e)
    {
        if (e.Source is not TextBlock cell) return;

        var full = RowAt(cell) is { } row && ColumnAt(cell) is { } column && !TableFormats.IsCheck(column.Format)
            ? FullText(row, column)
            : cell.Text;
        var isCut = OneLine(full) != OneLine(cell.Text) || cell.TextLayout.TextLines.Any(line => line.HasCollapsed);
        ToolTip.SetTip(cell, isCut ? full : null);
    }

    private TableColumn? ColumnAt(object? source)
    {
        return source is Control control && DataGridColumn.GetColumnContainingElement(control) is { } column
            ? _columns[_grid!.Columns.IndexOf(column)]
            : null;
    }

    /// <summary>오른쪽 클릭(태블릿은 길게 누르기) — 이 행에 할 작업과 [값 복사][줄 복사], 값이 웹 주소면 [주소 열기].</summary>
    private void ShowCellMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (RowAt(e.Source) is not { } row) return;

        e.Handled = true;
        _grid!.SelectedItem = row;
        var menu = new MenuFlyout();
        if (CanOpen(row)) menu.Items.Add(Item("TableTab_Open", "IconExternal", () => Open(row)));

        AddItems(menu, _rowActions.Where(a => Applies(a, row)));
        UpdateItems(menu);
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());

        if (PlatformInfo.IsTouch) menu.Items.Add(Item("Dialog_Details", "IconInfo", () => _ = ShowDetailAsync(row))); // 잘린 글을 올려 볼 마우스가 없다
        if (ColumnAt(e.Source) is { } column) menu.Items.Add(CopyItem("Tables_CopyValue", FullText(row, column)));
        menu.Items.Add(CopyItem("Tables_CopyRow", RowText(row)));
        if (CopyPart is { } part && part.Of(row.Source) is { Length: > 0 } text) menu.Items.Add(CopyItem(part.LabelKey, text));
        if (ColumnAt(e.Source) is { } at && WebLink.Parse(FullText(row, at)) is { } address)
            menu.Items.Add(Item("Tables_OpenAddress", "IconExternal", () => _ = WebLink.OpenAsync(address)));
        menu.ShowAt(_grid, showAtPointer: true);
    }

    /// <summary>줄의 모든 칸을 탭으로 — 여러 줄인 값(주소 여럿)도 한 줄로 이어야 표에 붙여 넣을 때 줄이 갈리지 않는다.</summary>
    private string RowText(TableRow row) =>
        string.Join('\t', _columns.Where(c => IsShown(c, _rows)).Select(c => OneLine(FullText(row, c))));

    private static string OneLine(string? text) => text?.Replace("\n", ", ") ?? string.Empty;

    internal static MenuItem CopyItem(string labelKey, string text)
    {
        var item = Item(labelKey, "IconCopy", () => _ = ClipboardHelper.SetTextAsync(text));
        item.IsEnabled = text.Length > 0;
        return item;
    }

    internal static MenuItem Item(string labelKey, string iconKey, Action run)
    {
        var item = new MenuItem { Header = L.T(labelKey), Icon = MenuIcon(iconKey) };
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>
    ///     보이는 글이 아니라 서버 값으로 견준다 — "488 MiB"·"3.2 GiB", 날짜, 비율이 크기 순이 되게.
    ///     숫자가 아닌 값(빈칸)은 숫자 앞에, 글 속 숫자는 자릿수를 맞춰(pve2 → pve10) 견준다.
    ///     딸린 행은 제 행의 값으로 견준다 — 같으면 원래 순서가 남아 제 행 바로 아래에 붙어 다닌다.
    /// </summary>
    private sealed partial class RowComparer(TableColumn column, IReadOnlyDictionary<TableRow, TableRow> owners) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var (a, b) = (OwnerOf((TableRow)x!), OwnerOf((TableRow)y!));
            if (!TableFormats.IsCheck(column.Format))
            {
                var (first, second) = (Number(a), Number(b));
                if (first is not null || second is not null) return Nullable.Compare(first, second);
            }

            return string.Compare(Padded(a[column.Key]), Padded(b[column.Key]), StringComparison.CurrentCultureIgnoreCase);
        }

        private TableRow OwnerOf(TableRow row) => owners.GetValueOrDefault(row, row);

        private double? Number(TableRow row)
        {
            return double.TryParse(RawOf(row, column), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? number
                : null;
        }

        private static string Padded(string text)
        {
            return Digits().Replace(text, digits => digits.Value.PadLeft(12, '0'));
        }

        [GeneratedRegex(@"\d+")]
        private static partial Regex Digits();
    }
}
