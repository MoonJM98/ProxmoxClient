using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>클러스터 합계와 지금 볼 문제.</summary>
public partial class ClusterSummary : UserControl
{
    public ClusterSummary()
    {
        InitializeComponent();
        Figures.SizeChanged += (_, _) => FitTotals();
        Counts.SizeChanged += (_, _) => FitTotals();
    }

    /// <summary>좁은 화면(세로로 편 폴더블)에서 합계가 잘리지 않게 아래 줄로 내린다.</summary>
    private void FitTotals()
    {
        foreach (var tile in Totals.Children) tile.Measure(Size.Infinity);
        var needed = Totals.Children.Count * Totals.Children.Max(tile => tile.DesiredSize.Width);
        var below = Figures.Bounds.Width < Counts.DesiredSize.Width + needed;
        Grid.SetRow(Totals, below ? 1 : 0);
        Grid.SetColumn(Totals, below ? 0 : 1);
        Grid.SetColumnSpan(Totals, below ? 2 : 1);
        Totals.Margin = new Thickness(0, below ? 10 : 0, 0, 0);
        Totals.InvalidateMeasure(); // 위에서 폭을 정하지 않고 쟀다
    }
}
