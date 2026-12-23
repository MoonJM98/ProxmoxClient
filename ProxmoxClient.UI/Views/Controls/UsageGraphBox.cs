using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>기간 칩과 사용량 그래프(게스트·노드 공용) — 화면이 보이는 동안 주기적으로 다시 읽는다.</summary>
public sealed class UsageGraphBox : UserControl
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30); // 서버는 1분에 한 점씩 남긴다

    private static readonly (string Id, string LabelKey)[] Timeframes =
    [
        ("hour", "MainWindow_24"), ("day", "MainWindow_25"), ("week", "MainWindow_26"), ("month", "MainWindow_27"),
        ("year", "MainWindow_28")
    ];

    private readonly Func<string, Task<IReadOnlyList<RrdSample>>> _load;
    private readonly UsageGraphs _graphs = new();
    private readonly TextBlock _message = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
    private string _timeframe = Timeframes[0].Id;

    /// <param name="load">기간(hour·day·week·month·year)의 표본을 읽는다.</param>
    public UsageGraphBox(Func<string, Task<IReadOnlyList<RrdSample>>> load)
    {
        _load = load;
        var refresher = new PeriodicRefresher(RefreshInterval, LoadAsync);
        var chips = new WrapPanel();
        foreach (var (id, labelKey) in Timeframes)
        {
            var chip = new RadioButton { Content = L.T(labelKey), Classes = { "chip" }, IsChecked = id == _timeframe };
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked != true) return;

                _timeframe = id;
                _ = refresher.RefreshNowAsync();
            };
            chips.Children.Add(chip);
        }

        Content = new StackPanel { Spacing = 8, Children = { chips, _message, _graphs } };
        AttachedToVisualTree += (_, _) =>
        {
            refresher.Start();
            _ = refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) => refresher.Stop();
    }

    private async Task LoadAsync()
    {
        try
        {
            var timeframe = _timeframe;
            var samples = await _load(timeframe);
            if (timeframe != _timeframe) return; // 그사이 다른 기간을 골랐다 — 곧 새 값이 온다

            _graphs.History = new UsageHistory(timeframe, samples);
            _message.Text = _graphs.History.Graphs.Count > 0 ? string.Empty : L.T("StorageGraph_NoData");
        }
        catch (Exception ex)
        {
            _message.Text = ErrorText.Describe(ex); // 마지막 그래프는 두고 다음 주기에 다시 읽는다
        }

        _message.IsVisible = _message.Text.Length > 0;
    }
}
