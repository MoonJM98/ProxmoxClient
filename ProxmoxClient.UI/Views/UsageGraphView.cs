using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Guest.Tabs;

namespace ProxmoxClient.UI.Views;

/// <summary>휴대폰의 사용량 그래프 화면(게스트·노드 공용) — 고른 기간의 CPU·메모리·네트워크·디스크 IO.</summary>
public sealed class UsageGraphView : UserControl
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30); // 서버는 1분에 한 점씩 남긴다

    private static readonly (string Id, string LabelKey)[] Timeframes =
    [
        ("hour", "MainWindow_24"), ("day", "MainWindow_25"), ("week", "MainWindow_26"), ("month", "MainWindow_27"),
        ("year", "MainWindow_28")
    ];

    private readonly Func<string, Task<IReadOnlyList<RrdSample>>> _load;
    private readonly GraphLine _graph = new() { Height = 300 };
    private readonly TextBlock _message = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
    private string _timeframe = Timeframes[0].Id;
    private PeriodicRefresher? _refresher; // 화면이 보이는 동안만 있다

    /// <param name="load">기간(hour·day·week·month·year)의 표본을 읽는다.</param>
    public UsageGraphView(Func<string, Task<IReadOnlyList<RrdSample>>> load)
    {
        _load = load;
        var chips = new WrapPanel();
        foreach (var (id, labelKey) in Timeframes)
        {
            var chip = new RadioButton { Content = L.T(labelKey), GroupName = "timeframe", Classes = { "chip" }, IsChecked = id == _timeframe };
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked != true) return;

                _timeframe = id;
                _ = _refresher?.RefreshNowAsync();
            };
            chips.Children.Add(chip);
        }

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16, 8, 16, 24), Spacing = 8,
                Children = { chips, new Border { Classes = { "card" }, Child = _graph }, _message }
            }
        };
        AttachedToVisualTree += (_, _) =>
        {
            _refresher = new PeriodicRefresher(RefreshInterval, LoadAsync);
            _refresher.Start();
            _ = _refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher?.Dispose();
    }

    private async Task LoadAsync()
    {
        try
        {
            var timeframe = _timeframe;
            var samples = await _load(timeframe);
            if (timeframe != _timeframe) return; // 그사이 다른 기간을 골랐다 — 곧 새 값이 온다

            var chart = GuestRrdChart.Build(timeframe, samples);
            _graph.Series = chart.Series;
            _graph.XLabels = chart.XLabels;
            _graph.Timestamps = chart.Times;
            _message.Text = chart.Series.Any(s => s.HasData) ? string.Empty : L.T("StorageGraph_NoData");
        }
        catch (Exception ex)
        {
            _message.Text = ErrorText.Describe(ex); // 마지막 그래프는 두고 다음 주기에 다시 읽는다
        }
    }
}
