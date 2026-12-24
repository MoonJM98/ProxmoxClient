using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>
///     시간에 따른 값 그래프 한 장 — 제목·범례·격자, 결측 구간은 선을 끊는다. 마우스를 올리거나(데스크톱) 누르면(모바일)
///     그 시점의 값을 보여 준다.
/// </summary>
public sealed class GraphLine : Control
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<GraphLine, string?>(nameof(Title));

    public static readonly StyledProperty<IReadOnlyList<GraphSeries>?> SeriesProperty =
        AvaloniaProperty.Register<GraphLine, IReadOnlyList<GraphSeries>?>(nameof(Series));

    public static readonly StyledProperty<IReadOnlyList<string>?> XLabelsProperty =
        AvaloniaProperty.Register<GraphLine, IReadOnlyList<string>?>(nameof(XLabels));

    public static readonly StyledProperty<IReadOnlyList<DateTime?>?> TimestampsProperty =
        AvaloniaProperty.Register<GraphLine, IReadOnlyList<DateTime?>?>(nameof(Timestamps));

    public static readonly StyledProperty<int?> HoverProperty = AvaloniaProperty.Register<GraphLine, int?>(nameof(Hover));

    private const double FontSize = 11;
    private const double MinAxisWidth = 58; // 위아래로 놓인 그래프의 시간축이 맞게
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#9E9E9E"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#338A8A8A")), 1);
    private static readonly IPen AxisPen = new Pen(new SolidColorBrush(Color.Parse("#668A8A8A")), 1);
    private Rect _plot;

    static GraphLine()
    {
        AffectsRender<GraphLine>(TitleProperty, SeriesProperty, XLabelsProperty, TimestampsProperty, HoverProperty);
    }

    public GraphLine()
    {
        ClipToBounds = true;
        TextScale.Watch(this, _ => InvalidateVisual());
    }

    /// <summary>왼쪽 위 제목 — 있으면 선이 하나일 때 범례를 따로 두지 않는다.</summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>단위가 같은 선들.</summary>
    public IReadOnlyList<GraphSeries>? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public IReadOnlyList<string>? XLabels
    {
        get => GetValue(XLabelsProperty);
        set => SetValue(XLabelsProperty, value);
    }

    public IReadOnlyList<DateTime?>? Timestamps
    {
        get => GetValue(TimestampsProperty);
        set => SetValue(TimestampsProperty, value);
    }

    /// <summary>가리킨 표본 — 옆 그래프도 같은 때를 보이도록 밖에서도 정한다.</summary>
    public int? Hover
    {
        get => GetValue(HoverProperty);
        set => SetValue(HoverProperty, value);
    }

    /// <summary>눈금의 끝을 정해 둘 때(사용률 100% 등) — 없으면 값에 맞춘다.</summary>
    public double? Max { get; init; }

    public override void Render(DrawingContext dc)
    {
        var bounds = Bounds;
        dc.FillRectangle(Brushes.Transparent, new Rect(bounds.Size));
        var series = (Series ?? []).Where(s => s.HasData).ToList();
        if (series.Count == 0 || bounds.Width < 80 || bounds.Height < 60) return;

        var unit = series[0].Unit;
        var (step, divisions) = Scale(Max ?? series.SelectMany(s => s.Values).Max() ?? 0, unit);
        var ticks = Enumerable.Range(0, divisions + 1).Select(i => Text(FormatValue(step * i, unit))).ToList();
        var axisWidth = Math.Max(TextScale.Of(MinAxisWidth), ticks.Max(t => t.Width) + 6);
        var top = TextScale.Of(24) + 4; // 제목·범례
        _plot = new Rect(axisWidth, top, Math.Max(10, bounds.Width - axisWidth - 8),
            Math.Max(10, bounds.Height - top - TextScale.Of(18) - 2)); // 아래는 시간

        DrawHeader(dc, series);
        for (var i = 0; i <= divisions; i++)
        {
            var y = _plot.Bottom - _plot.Height * i / divisions;
            dc.DrawLine(i == 0 ? AxisPen : GridPen, new Point(_plot.Left, y), new Point(_plot.Right, y));
            dc.DrawText(ticks[i], new Point(_plot.Left - ticks[i].Width - 6, y - ticks[i].Height / 2));
        }

        // 가로축 이름(처음·끝·가운데) — 좁으면 앞의 것과 겹치는 것은 뺀다
        if (XLabels is { Count: > 0 } labels)
        {
            var drawn = new List<Rect>();
            foreach (var index in new[] { 0, labels.Count - 1, labels.Count / 2 }.Distinct())
            {
                var t = Text(labels[index]);
                var px = Math.Max(_plot.Left, Math.Min(PointX(index, labels.Count) - t.Width / 2, _plot.Right - t.Width));
                var box = new Rect(px, _plot.Bottom + 4, t.Width, t.Height);
                if (drawn.Any(other => other.Inflate(12).Intersects(box))) continue;

                dc.DrawText(t, box.Position);
                drawn.Add(box);
            }
        }

        foreach (var s in series) DrawSeries(dc, s, step * divisions);

        if (Hover is { } hover) DrawHover(dc, series, hover, step * divisions);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        HoverAt(e.GetPosition(this));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        HoverAt(e.GetPosition(this));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Hover = null;
    }

    private void HoverAt(Point point)
    {
        var count = Series?.FirstOrDefault()?.Values.Count ?? 0;
        Hover = count < 2 || !_plot.Contains(point)
            ? null
            : (int)Math.Round((point.X - _plot.Left) / _plot.Width * (count - 1));
    }

    private void DrawHeader(DrawingContext dc, IReadOnlyList<GraphSeries> series)
    {
        var x = 0.0;
        if (Title is { Length: > 0 } title)
        {
            var name = Text(title, TextElement.GetForeground(this), 12, FontWeight.SemiBold);
            dc.DrawText(name, new Point(0, 2));
            if (series.Count == 1) return;

            x = name.Width + 16;
        }

        foreach (var s in series)
        {
            var name = Text(s.Name);
            dc.FillRectangle(new SolidColorBrush(s.Color), new Rect(x, 3 + Math.Round((name.Height - 10) / 2), 10, 10), 2);
            dc.DrawText(name, new Point(x + 14, 3));
            x += 14 + name.Width + 12;
        }
    }

    private void DrawHover(DrawingContext dc, IReadOnlyList<GraphSeries> series, int index, double max)
    {
        var count = series[0].Values.Count;
        if (index < 0 || index >= count) return;

        var px = PointX(index, count);
        dc.DrawLine(AxisPen, new Point(px, _plot.Top), new Point(px, _plot.Bottom));
        var lines = new List<string>();
        if (Timestamps is { } stamps && index < stamps.Count && stamps[index] is { } time) lines.Add(TimeFormatter.Minutes(time));
        foreach (var s in series)
            if (index < s.Values.Count && s.Values[index] is { } v)
            {
                lines.Add($"{s.Name}: {FormatValue(v, s.Unit)}");
                dc.DrawEllipse(new SolidColorBrush(s.Color), null, new Point(px, PointY(v, max)), 3, 3);
            }

        var text = Text(string.Join("\n", lines), Brushes.White);
        var width = text.Width + 12;
        var left = px + 8 + width <= _plot.Right ? px + 8 : Math.Max(0, px - 8 - width);
        var box = new Rect(left, _plot.Top + 4, width, text.Height + 8);
        dc.FillRectangle(new SolidColorBrush(Color.Parse("#E6303030")), box, 6);
        dc.DrawText(text, new Point(box.X + 6, box.Y + 4));
    }

    private void DrawSeries(DrawingContext dc, GraphSeries series, double max)
    {
        var count = series.Values.Count;
        if (count < 2) return;

        var pen = new Pen(new SolidColorBrush(series.Color), 1.6, lineJoin: PenLineJoin.Round);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            var open = false;
            for (var i = 0; i < count; i++)
            {
                if (series.Values[i] is not { } value)
                {
                    if (open) context.EndFigure(false);
                    open = false;
                    continue;
                }

                var point = new Point(PointX(i, count), PointY(value, max));
                if (!open)
                {
                    context.BeginFigure(point, false);
                    open = true;
                }
                else
                {
                    context.LineTo(point);
                }
            }

            if (open) context.EndFigure(false);
        }

        dc.DrawGeometry(null, pen, geometry);
    }

    private double PointX(int index, int count)
    {
        return _plot.Left + _plot.Width * index / Math.Max(1, count - 1);
    }

    private double PointY(double value, double max)
    {
        return _plot.Bottom - _plot.Height * Math.Clamp(value / max, 0, 1);
    }

    /// <summary>눈금 간격과 칸 수 — 0 부터 값이 다 들어오는 보기 좋은 수까지. 거의 쉬는 게스트의 잔물결이 커 보이지 않게 간격에 아래 끝을 둔다.</summary>
    private static (double Step, int Divisions) Scale(double max, GraphValueUnit unit)
    {
        double step;
        if (unit == GraphValueUnit.Percent)
        {
            var rough = Math.Max(1, max / 4);
            var ten = Math.Pow(10, Math.Floor(Math.Log10(rough)));
            step = ten * new[] { 1, 2, 2.5, 5 }.FirstOrDefault(n => n * ten >= rough, 10);
        }
        else
        {
            step = Math.Pow(2, Math.Ceiling(Math.Log2(Math.Max(256, max / 4)))); // 1024 로 나눠 보이므로 2의 거듭제곱이 떨어진다
        }

        return (step, Math.Max(2, (int)Math.Ceiling(max / step)));
    }

    private static string FormatValue(double value, GraphValueUnit unit)
    {
        return unit switch
        {
            GraphValueUnit.Percent => value.ToString("0.#", CultureInfo.CurrentCulture) + "%",
            GraphValueUnit.Bytes => ByteFormatter.Format(value),
            _ => ByteFormatter.Format(value) + "/s"
        };
    }

    private static FormattedText Text(string text, IBrush? brush = null, double size = FontSize, FontWeight weight = FontWeight.Normal)
    {
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, weight: weight),
            TextScale.FontOf(size), brush ?? TextBrush);
    }
}
