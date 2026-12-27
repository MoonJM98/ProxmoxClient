using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>CPU · 메모리 · 네트워크 · 디스크 그래프를 폭이 되는 만큼 나란히 둔다. 한 장에서 가리킨 때는 나머지에도 보인다.</summary>
public sealed class UsageGraphs : Panel
{
    public static readonly StyledProperty<UsageHistory?> HistoryProperty =
        AvaloniaProperty.Register<UsageGraphs, UsageHistory?>(nameof(History));

    private const double Gap = 16;
    private static readonly Color[] LineColors = [Color.FromRgb(0x4F, 0x8C, 0xFF), Color.FromRgb(0xF0, 0x9A, 0x3E)];
    private static readonly Color LimitColor = Color.FromRgb(0x8A, 0x8A, 0x8A);

    static UsageGraphs()
    {
        HistoryProperty.Changed.AddClassHandler<UsageGraphs>((graphs, _) => graphs.Show());
    }

    public UsageHistory? History
    {
        get => GetValue(HistoryProperty);
        set => SetValue(HistoryProperty, value);
    }

    public UsageGraphs()
    {
        TextScale.Watch(this, _ => InvalidateMeasure());
    }

    /// <summary>한 장이 이보다 좁아지면 옆에 두는 수를 줄인다.</summary>
    public double MinGraphWidth { get; set; } = 340;

    public double MinGraphHeight { get; set; } = 160;

    private double _kept; // 비우기 전의 높이 — 새 값을 읽는 동안 아래 내용이 오르내리지 않게 자리를 지킨다

    private void Show()
    {
        if (History is null) _kept = DesiredSize.Height;
        var graphs = History?.Graphs ?? [];
        while (Children.Count > graphs.Count) Children.RemoveAt(Children.Count - 1);
        while (Children.Count < graphs.Count) Children.Add(NewGraph());
        foreach (var (child, graph) in Children.Zip(graphs))
        {
            var line = (GraphLine)child;
            line.Title = graph.Title;
            line.XLabels = History!.TimeLabels;
            line.Timestamps = History.Times;
            line.Series = graph.Lines.Select((l, i) => new GraphSeries(l.Name, l.Values, l.IsLimit ? LimitColor : LineColors[i], graph.Unit)).ToList();
        }
    }

    private GraphLine NewGraph()
    {
        var graph = new GraphLine();
        graph.PropertyChanged += (_, e) =>
        {
            if (e.Property != GraphLine.HoverProperty) return;

            foreach (var other in Children.OfType<GraphLine>()) other.Hover = graph.Hover;
        };
        return graph;
    }

    /// <summary>한 줄에 다 놓이면 한 줄, 아니면 두 장씩, 좁으면 한 장씩.</summary>
    private int ColumnsIn(double width)
    {
        var fit = (int)((width + Gap) / (Least(MinGraphWidth) + Gap));
        return Math.Max(1, fit >= Children.Count ? Children.Count : Math.Min(fit, 2));
    }

    /// <summary>축의 글자 사이에 여유가 있어 글자가 조금 커진 것은 그대로 두고 받는다.</summary>
    private static double Least(double size) => Math.Max(size, TextScale.Of(size * 0.8));

    private int RowsOf(int columns) => (Children.Count + columns - 1) / columns;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return new Size(0, History is null ? _kept : 0);

        var columns = ColumnsIn(availableSize.Width);
        var height = Least(MinGraphHeight);
        foreach (var child in Children) child.Measure(new Size((availableSize.Width - Gap * (columns - 1)) / columns, height));
        return new Size(0, RowsOf(columns) * (height + Gap) - Gap);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0) return finalSize;

        var columns = ColumnsIn(finalSize.Width);
        var width = (finalSize.Width - Gap * (columns - 1)) / columns;
        var height = (finalSize.Height + Gap) / RowsOf(columns) - Gap;
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(new Rect(i % columns * (width + Gap), i / columns * (height + Gap), width, height));
        return finalSize;
    }
}
