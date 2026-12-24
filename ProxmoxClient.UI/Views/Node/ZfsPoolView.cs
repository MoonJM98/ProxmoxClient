using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>
///     ZFS 풀 하나 — 상태·마지막 점검·권장 조치와, 디스크마다의 오류 수. 문제 있는 줄은 위험색이다.
///     점검이나 디스크 교체가 얼마나 됐는지 볼 수 있게 보이는 동안 새로 읽는다.
/// </summary>
public sealed class ZfsPoolView : UserControl
{
    private const double Indent = 18;

    private readonly ZfsPoolSpec _spec;
    private readonly PeriodicRefresher _refresher;
    private readonly ProgressBar _loading = new() { IsIndeterminate = true };
    private readonly TextBlock _error = new()
        { TextWrapping = TextWrapping.Wrap, Foreground = StatusChip.BrushOf(StatusLevel.Error), IsVisible = false };
    private readonly Border _state = new() { Classes = { "card" }, IsVisible = false };
    private readonly Border _devices = new() { Classes = { "card" }, IsVisible = false };
    private string? _shown;

    public ZfsPoolView(ZfsPoolSpec spec)
    {
        _spec = spec;
        _refresher = new PeriodicRefresher(TimeSpan.FromSeconds(10), LoadAsync);
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = PlatformInfo.IsDesktop ? new Thickness(20, 16) : new Thickness(12), Spacing = 12,
                Children = { _loading, _error, _state, _devices }
            }
        };
        AttachedToVisualTree += (_, _) =>
        {
            _refresher.Start();
            _ = _refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher.Stop();
    }

    private async Task LoadAsync()
    {
        try
        {
            var pool = await _spec.LoadPool();
            _error.IsVisible = false;
            var text = ZfsPoolSpec.Text(pool);
            if (text != _shown) Show(pool); // 그대로면 고르던 글자와 보던 자리를 둔다
            _shown = text;
        }
        catch (Exception ex)
        {
            _error.Text = ErrorText.Describe(ex); // 앞에서 읽은 것은 남겨 둔다
            _error.IsVisible = true;
        }

        _loading.IsVisible = false;
    }

    private void Show(ZfsPool pool)
    {
        _state.Child = State(pool);
        _devices.Child = Devices(pool.Devices);
        _state.IsVisible = _devices.IsVisible = true;
    }

    private static Grid State(ZfsPool pool)
    {
        // 서버의 말도 함께 — 찾아보기 쉽게
        var state = StatusChip.Create($"{ZfsPoolSpec.StateName(pool.State)} ({pool.State})", StatusChip.LevelOf(pool.State), full: true);
        return NodeUi.Facts([("Table_State", state), ..ZfsPoolSpec.Lines(pool).Select(line => (line.LabelKey, (Control)Value(line)))]);

        SelectableTextBlock Value((string LabelKey, string Value) line)
        {
            var text = new SelectableTextBlock { Text = line.Value, TextWrapping = TextWrapping.Wrap };
            if (line.LabelKey == "Nd_ZfsDataErrors" && pool.HasDataErrors) text.Foreground = StatusChip.BrushOf(StatusLevel.Error);
            return text;
        }
    }

    /// <summary>PC 는 오류 수를 열로 나누고, 휴대폰은 이름 아래 한 줄로 적는다.</summary>
    private static Grid Devices(IReadOnlyList<ZfsDevice> devices)
    {
        var wide = PlatformInfo.IsDesktop;
        var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse(wide ? "*,Auto,Auto,Auto,Auto" : "*,Auto"), ColumnSpacing = wide ? 28 : 12 };
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        string[] headers = wide ? ["Table_Device", "Table_State", "Nd_ZfsRead", "Nd_ZfsWrite", "Nd_ZfsChecksum"] : ["Nd_ZfsDevice"];
        for (var i = 0; i < headers.Length; i++)
            Place(grid, new TextBlock { Text = L.T(headers[i]), Classes = { "FormSection" }, TextAlignment = i > 1 ? TextAlignment.Right : default }, 0, i);

        foreach (var device in devices)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var line = new Border { BorderBrush = RowDetailSheet.Brush("BrushBorder"), BorderThickness = new Thickness(0, 1, 0, 0) };
            Grid.SetColumnSpan(line, grid.ColumnDefinitions.Count);
            Place(grid, line, row, 0);

            var name = new StackPanel { Margin = new Thickness(device.Depth * Indent, 0, 0, 6), Children = { Text(device.Name) } };
            var note = string.Join(" · ", new[] { wide ? "" : ZfsPoolSpec.Counts(device), device.Message }.Where(part => part.Length > 0));
            if (note.Length > 0) name.Children.Add(Text(note, top: 2, color: "BrushDim"));
            Place(grid, name, row, 0);
            Place(grid, Text(ZfsPoolSpec.StateName(device.State)), row, 1);
            for (var i = 0; wide && i < device.Errors.Count; i++)
            {
                var count = Text($"{device.Errors[i]}");
                count.TextAlignment = TextAlignment.Right;
                Place(grid, count, row, i + 2);
            }

            SelectableTextBlock Text(string text, double top = 6, string color = "BrushText")
            {
                return new SelectableTextBlock
                {
                    Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0),
                    Foreground = device.HasProblem ? StatusChip.BrushOf(StatusLevel.Error) : RowDetailSheet.Brush(color)
                };
            }
        }

        return grid;
    }

    private static void Place(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }
}
