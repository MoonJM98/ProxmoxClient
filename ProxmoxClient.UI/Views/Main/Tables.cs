using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>메인 화면의 표가 함께 쓰는 동작.</summary>
internal static class Tables
{
    public const double ChromeWidth = 18; // 테두리와 세로 스크롤 막대
    private const double GroupIndent = 20; // 묶은 줄의 들여쓰기

    /// <summary>줄을 더블클릭하거나 Enter 를 누르면 고른 줄로 명령을 실행한다.</summary>
    public static void OpenRows(DataGrid grid, Func<ICommand?> command)
    {
        grid.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>() is not null) Open(e);
        };
        // 표에 맡기면 Enter 가 다음 줄로 넘어간다 — 먼저 받는다
        grid.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None }) Open(e);
        }, RoutingStrategies.Tunnel);

        void Open(RoutedEventArgs e)
        {
            if (grid.SelectedItem is not { } item) return;

            command()?.Execute(item);
            e.Handled = true;
        }
    }

    /// <summary>오른쪽 클릭(태블릿은 길게 누르기)과 Ctrl+C — 관리 창의 표처럼 줄을 열거나 칸의 값과 줄을 복사한다.</summary>
    /// <param name="more">그 줄에서 더 복사할 것.</param>
    public static void OfferMenu(DataGrid grid, Func<object, MenuItem> open, Func<object, MenuItem>? more = null)
    {
        CopyOnKey(grid, row => RowText(grid.Columns, row));
        grid.ContextRequested += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true)?.DataContext is not { } row) return;

            e.Handled = true;
            grid.SelectedItem = row;
            var column = DataGridColumn.GetColumnContainingElement((Control)e.Source);
            ShowMenu(grid, open(row), column is null ? string.Empty : TextOf(column, row), RowText(grid.Columns, row), more?.Invoke(row),
                PlatformInfo.IsTouch ? () => ShowDetails(grid, row) : null);
        };
    }

    /// <summary>누른 자리에 줄의 메뉴를 — 여는 것과 [값 복사][줄 복사].</summary>
    /// <param name="details">줄의 모든 값을 보는 [자세히] — 손가락으로는 잘린 글을 올려서 볼 수 없다.</param>
    public static void ShowMenu(Control list, MenuItem open, string value, string line, MenuItem? more, Action? details = null)
    {
        var menu = new MenuFlyout { Items = { open, new Separator() } };
        if (details is not null) menu.Items.Add(TableTab.Item("Dialog_Details", "IconInfo", details));
        menu.Items.Add(TableTab.CopyItem("Tables_CopyValue", value));
        menu.Items.Add(TableTab.CopyItem("Tables_CopyRow", line));
        if (more is not null) menu.Items.Add(more);
        menu.ShowAt(list, showAtPointer: true);
    }

    /// <summary>줄의 모든 값 — 좁아서 뺀 열과 잘린 글까지.</summary>
    private static void ShowDetails(DataGrid grid, object row)
    {
        var name = grid.Columns.First(c => c.Width.IsStar);
        var values = grid.Columns.Select(c => ((string)c.Header, TextOf(c, row))).ToList();
        _ = AppServices.Dialogs.ShowSheetAsync(new RowDetailSheet(TextOf(name, row), null, StatusLevel.Neutral, values, [], []));
    }

    /// <summary>Ctrl+C — 고른 줄을 [줄 복사]와 같은 글로 넣고 알린다. 표에 맡기면 따옴표가 붙고 복사됐는지 알 수 없다.</summary>
    public static void CopyOnKey(DataGrid grid, Func<object, string> textOf)
    {
        grid.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.C || e.KeyModifiers != AppKeys.Command || grid.SelectedItems.Count == 0) return;

            e.Handled = true;
            _ = ClipboardHelper.SetTextAsync(string.Join('\n', grid.SelectedItems.Cast<object>().Select(textOf)));
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>줄의 칸들을 탭으로 이은 글.</summary>
    public static string RowText(IEnumerable<DataGridColumn> columns, object row) => string.Join('\t', columns.Select(c => TextOf(c, row).ReplaceLineEndings(" ")));

    /// <summary>칸의 글 — 화면 밖의 줄은 그려져 있지 않으므로 열에 정해 둔 값(ClipboardContentBinding)을 읽는다.</summary>
    private static string TextOf(DataGridColumn column, object row)
    {
        var cell = new ContentControl { DataContext = row };
        using var _ = cell.Bind(ContentControl.ContentProperty, column.ClipboardContentBinding);
        return cell.Content?.ToString() ?? string.Empty;
    }

    /// <summary>뷰모델이 줄을 맞출 때마다 표의 순서도 맞춘다.</summary>
    public static void KeepSorted(DataGrid grid)
    {
        MainViewModel? vm = null;
        grid.DataContextChanged += (_, _) =>
        {
            if (vm is not null) vm.RowsArranged -= Resort;
            vm = grid.DataContext as MainViewModel;
            if (vm is not null) vm.RowsArranged += Resort;
        };

        void Resort() => Tables.Resort(grid);
    }

    /// <summary>
    ///     찾는 말·거르기·정렬을 바꾸면 맨 위부터 보인다 — 보던 자리에 머물면 맨 앞에 온 줄을 못 보고 지나친다.
    ///     새로 고침으로 줄이 바뀔 때는 자리를 지킨다.
    /// </summary>
    /// <param name="changes">바뀌면 맨 위로 갈 뷰모델의 값.</param>
    public static void StartAtTop(DataGrid grid, params string[] changes)
    {
        MainViewModel? vm = null;
        grid.DataContextChanged += (_, _) =>
        {
            if (vm is not null) vm.PropertyChanged -= OnChanged;
            vm = grid.DataContext as MainViewModel;
            if (vm is not null) vm.PropertyChanged += OnChanged;
        };
        grid.Sorting += (_, _) => Dispatcher.UIThread.Post(ShowTop); // 알림이 정렬보다 먼저 온다

        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (changes.Contains(e.PropertyName)) ShowTop();
        }

        void ShowTop()
        {
            grid.UpdateLayout(); // 바뀐 줄이 놓인 뒤라야 굴러간다
            Scroll(grid, -1e9);
        }
    }

    /// <summary>표를 그만큼 굴린다 — 표에는 자리를 정하는 속성이 없다.</summary>
    public static void Scroll(DataGrid grid, double by)
    {
        grid.GetVisualDescendants().OfType<DataGridRowsPresenter>().FirstOrDefault()
            ?.RaiseEvent(new ScrollGestureEventArgs(ScrollGestureEventArgs.GetNextFreeId(), new Vector(0, by)));
    }

    /// <summary>
    ///     줄의 순서나 묶음이 어긋났으면 다시 그린다 — 표는 줄의 값이 바뀌거나 원본에서 줄이 옮겨져도 그대로 둔다.
    ///     고른 줄과 스크롤은 표가 지킨다.
    /// </summary>
    public static void Resort(DataGrid grid)
    {
        var view = grid.CollectionView;
        var rows = view.SourceCollection.Cast<object>();
        IOrderedEnumerable<object>? sorted = null;
        foreach (var sort in view.SortDescriptions) rows = sorted = sorted is null ? sort.OrderBy(rows) : sort.ThenBy(sorted);
        if (view is DataGridCollectionView { GroupDescriptions: [var grouping] })
        {
            var groups = rows.ToLookup(row => grouping.GroupKeyFromItem(row, 0, CultureInfo.CurrentCulture));
            if (!grouping.GroupKeys.SelectMany(key => groups[key].Prepend(key)).SequenceEqual(
                    view.Groups.Cast<DataGridCollectionViewGroup>().SelectMany(g => g.Items.Prepend(g.Key))))
                view.Refresh();
        }
        else if (!rows.SequenceEqual(view.Cast<object>()))
        {
            view.Refresh();
        }
    }

    private static void Scale(DataGrid grid, double ratio)
    {
        if (ratio == 1) return; // 같은 폭이라도 다시 정하면 표가 비율 열을 새로 나눈다

        foreach (var column in grid.Columns)
        {
            column.MinWidth *= ratio;
            if (column.Width.IsAbsolute) column.Width = new DataGridLength(column.Width.Value * ratio);
        }
    }

    /// <summary>
    ///     표의 크기나 글자 크기가 바뀌거나 열 경계를 끌어 놓으면 열을 다시 맞춘다. 다 들어가지 않으면 <paramref name="extras" />
    ///     (정렬 이름이나 Tag)를 앞에서부터 들어가는 것만 남긴다 — 옆으로 밀어야 나머지가 보이는 것보다 낫다. 한 묶음은 함께 빠진다.
    ///     비율 열은 MinWidth, 나머지는 정한 폭(끌어서 바꿨으면 그 폭)만큼 자리를 쓴다.
    /// </summary>
    /// <returns>다시 맞추기 — 뺄 수 있는 열이 달라졌을 때 부른다.</returns>
    public static Action KeepFitted(DataGrid grid, Func<string[][]> extras)
    {
        var scale = 1.0; // 열에 곱해 둔 배율
        double[]? pressed = null; // 머리글을 누른 때의 폭
        Dictionary<DataGridColumn, double>? shares = null; // 맞추기 전 비율 열의 비율
        TextScale.Watch(grid, _ => Fit());
        grid.SizeChanged += (_, _) => Fit();
        grid.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            pressed = (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(true) is null ? null : Widths(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.AddHandler(InputElement.PointerReleasedEvent, (_, _) =>
        {
            if (pressed is null || Widths().SequenceEqual(pressed)) return;

            // 최소 폭에 걸린 열이 있으면 표의 비율이 보이는 폭과 다르다 — 놓은 그대로를 비율로 삼아야 창 크기를 바꿔도 지켜진다
            foreach (var column in grid.Columns.Where(c => c.Width.IsStar))
                column.Width = new DataGridLength(column.ActualWidth, DataGridLengthUnitType.Star, column.ActualWidth, column.ActualWidth);
            shares = null;
            Fit();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        return Fit;

        double[] Widths() => grid.Columns.Select(c => c.ActualWidth).ToArray();

        void Fit()
        {
            if (grid.Bounds.Width <= 0) return; // 처음 놓일 때는 크기가 정해진 뒤에

            shares ??= grid.Columns.Where(c => c.Width.IsStar).ToDictionary(c => c, c => c.Width.Value);
            var sets = extras().Select(names => grid.Columns.Where(c => names.Contains(c.SortMemberPath) || names.Contains(c.Tag)).ToList()).ToList();
            var shown = grid.Columns.Except(sets.SelectMany(set => set)).Where(c => c.IsVisible).ToList();
            var room = grid.Bounds.Width - ChromeWidth - (grid.CollectionView?.IsGrouping == true ? GroupIndent : 0);
            var full = 1 + (TextScale.Current - 1) * 0.8; // 막대와 여백은 글자만큼 커지지 않는다
            foreach (var set in sets)
            {
                var fits = ScaleFor([.. shown, .. set]) >= full;
                foreach (var column in set) column.IsVisible = fits;
                if (fits) shown.AddRange(set);
            }

            // 남은 열도 다 들어가지 않으면 여백을 줄여 더 좁힌다
            var needed = ScaleFor(shown);
            var fitting = Math.Clamp(needed, TextScale.Current * 0.8, full);
            Scale(grid, fitting / scale);
            scale = fitting;

            // 표는 자리를 내느라 줄인 정해진 폭의 열을 되돌리지 않고, 열이 다시 나타나면 가로 스크롤 막대를 남긴다 — 배치가 끝난 뒤 바로잡는다
            Dispatcher.UIThread.Post(() =>
            {
                if (needed >= fitting) // 그래도 모자라면 줄인 그대로 둔다
                    foreach (var column in grid.Columns.Where(c => c.Width.IsAbsolute && c.Width.DisplayValue < c.Width.DesiredValue))
                        column.Width = new DataGridLength(column.Width.DesiredValue);
                // 표는 지금 폭에서 더하고 빼며 비율까지 바꾼다 — 단위를 바꿨다 되돌려 처음처럼 다시 나누게 한다
                foreach (var (column, share) in shares ?? [])
                {
                    column.Width = new DataGridLength(column.MinWidth);
                    column.Width = new DataGridLength(share, DataGridLengthUnitType.Star);
                }

                shares = null;
                grid.UpdateLayout();
                grid.InvalidateMeasure();
                // 이미 그린 줄은 옛 폭에 남아 머리글과 어긋난다
                foreach (var cells in grid.GetVisualDescendants().OfType<DataGridCellsPresenter>()) cells.InvalidateMeasure();
            }, DispatcherPriority.Background);

            // 폭에 꼭 맞는 배율
            double ScaleFor(IEnumerable<DataGridColumn> columns) => scale * room / columns.Sum(SpaceOf);
        }

        static double SpaceOf(DataGridColumn column) => column.Width.IsStar ? column.MinWidth : column.Width.DesiredValue;
    }
}
