using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>메인 화면의 표가 함께 쓰는 동작.</summary>
internal static class Tables
{
    private const double ChromeWidth = 18; // 테두리와 세로 스크롤 막대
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

    /// <summary>자리가 모자라면 <paramref name="extras" /> 를 뺀다 — <see cref="FitColumns" />.</summary>
    public static void HideWhenNarrow(DataGrid grid, params string[][] extras)
    {
        KeepFitted(grid, () => FitColumns(grid, extras));
    }

    /// <summary>표의 크기가 바뀌거나 열 경계를 끌어 놓으면 <paramref name="fit" /> 을 부른다.</summary>
    public static void KeepFitted(DataGrid grid, Action fit)
    {
        double[]? pressed = null; // 머리글을 누른 때의 폭
        grid.SizeChanged += (_, _) => fit();
        grid.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            pressed = (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(true) is null ? null : Widths(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.AddHandler(InputElement.PointerReleasedEvent, (_, _) =>
        {
            if (pressed is null || Widths().SequenceEqual(pressed)) return;

            // 최소 폭에 걸린 열이 있으면 표의 비율이 보이는 폭과 다르다 — 놓은 그대로를 비율로 삼아야 창 크기를 바꿔도 지켜진다
            foreach (var column in grid.Columns.Where(c => c.Width.IsStar))
                column.Width = new DataGridLength(column.ActualWidth, DataGridLengthUnitType.Star, column.ActualWidth, column.ActualWidth);
            fit();
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        double[] Widths() => grid.Columns.Select(c => c.ActualWidth).ToArray();
    }

    /// <summary>
    ///     다 들어가지 않으면 <paramref name="extras" />(정렬 이름)의 뒤쪽 열부터 뺀다 — 옆으로 밀어야 나머지가 보이는 것보다 낫다.
    ///     한 묶음은 함께 빠진다. 비율 열은 MinWidth, 나머지는 정한 폭(끌어서 바꿨으면 그 폭)만큼 자리를 쓴다.
    /// </summary>
    public static void FitColumns(DataGrid grid, params string[][] extras)
    {
        var sets = extras.Select(paths => grid.Columns.Where(c => paths.Contains(c.SortMemberPath)).ToList()).ToList();
        var room = grid.Bounds.Width - ChromeWidth - (grid.CollectionView?.IsGrouping == true ? GroupIndent : 0)
                   - grid.Columns.Except(sets.SelectMany(set => set)).Where(c => c.IsVisible).Sum(SpaceOf);
        foreach (var set in sets)
        {
            room -= set.Sum(SpaceOf);
            foreach (var column in set) column.IsVisible = room >= 0;
        }

        // 표는 자리를 내느라 줄인 정해진 폭의 열을 되돌리지 않고, 열이 다시 나타나면 가로 스크롤 막대를 남긴다 — 배치가 끝난 뒤 바로잡는다
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var column in grid.Columns.Where(c => c.Width.IsAbsolute && c.Width.DisplayValue < c.Width.DesiredValue))
                column.Width = new DataGridLength(column.Width.DesiredValue);
            grid.InvalidateMeasure();
        }, DispatcherPriority.Background);

        static double SpaceOf(DataGridColumn column) => column.Width.IsStar ? column.MinWidth : column.Width.DesiredValue;
    }
}
