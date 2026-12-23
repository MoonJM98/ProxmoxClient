using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>메인 화면의 표가 함께 쓰는 동작.</summary>
internal static class Tables
{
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
    ///     줄의 순서가 어긋났으면 다시 그린다 — 표는 줄의 값이 바뀌거나 원본에서 줄이 옮겨져도 그대로 둔다.
    ///     고른 줄과 스크롤은 표가 지킨다.
    /// </summary>
    public static void Resort(DataGrid grid)
    {
        var view = grid.CollectionView;
        var rows = view.SourceCollection.Cast<object>();
        IOrderedEnumerable<object>? sorted = null;
        foreach (var sort in view.SortDescriptions) rows = sorted = sorted is null ? sort.OrderBy(rows) : sort.ThenBy(sorted);
        if (!rows.SequenceEqual(view.Cast<object>())) view.Refresh();
    }

    /// <summary>표가 정한 폭보다 좁으면 그 열을 뺀다 — 옆으로 밀어야 나머지가 보이는 것보다 낫다.</summary>
    public static void HideWhenNarrow(DataGrid grid, params (string SortPath, double MinWidth)[] columns)
    {
        grid.SizeChanged += (_, e) =>
        {
            foreach (var (path, minWidth) in columns)
                grid.Columns.First(c => c.SortMemberPath == path).IsVisible = e.NewSize.Width >= minWidth;
            // 열이 다시 나타나면 표는 나머지 열을 줄이기 전의 폭으로 가로 스크롤 막대를 띄운다 — 줄인 뒤 한 번 더 재게 한다
            Dispatcher.UIThread.Post(grid.InvalidateMeasure, DispatcherPriority.Background);
        };
    }
}
