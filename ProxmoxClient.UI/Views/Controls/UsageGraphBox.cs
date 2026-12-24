using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Controls;

/// <summary>기간 · 평균/최대 칩과 사용량 그래프(게스트·노드·저장소 공용) — 화면이 보이는 동안 주기적으로 다시 읽는다.</summary>
public sealed class UsageGraphBox : UserControl
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30); // 서버는 1분에 한 점씩 남긴다

    private readonly Func<string, string, Task<UsageHistory>> _load;
    private readonly PeriodicRefresher _refresher;
    private readonly UsageGraphs _graphs = new();
    private readonly TextBlock _message = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
    private string _timeframe = "hour";
    private string _cf = "AVERAGE";

    /// <param name="load">기간(hour·day·week·month·year)과 셈(AVERAGE·MAX)의 기록을 읽는다.</param>
    public UsageGraphBox(Func<string, string, Task<UsageHistory>> load)
    {
        _load = load;
        _refresher = new PeriodicRefresher(RefreshInterval, LoadAsync);
        var chips = new WrapPanel
        {
            ItemSpacing = 16,
            Children =
            {
                Chips(id => _timeframe = id, ("hour", "MainWindow_24"), ("day", "MainWindow_25"), ("week", "MainWindow_26"),
                    ("month", "MainWindow_27"), ("year", "MainWindow_28")),
                Chips(id => _cf = id, ("AVERAGE", "St_Average"), ("MAX", "St_Maximum"))
            }
        };

        Content = new StackPanel { Spacing = 8, Children = { chips, _message, _graphs } };
        AttachedToVisualTree += (_, _) =>
        {
            _refresher.Start();
            _ = _refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher.Stop();
    }

    public double GraphHeight
    {
        init => _graphs.MinGraphHeight = value;
    }

    private WrapPanel Chips(Action<string> pick, params (string Id, string LabelKey)[] choices)
    {
        var chips = new WrapPanel();
        foreach (var (id, labelKey) in choices)
        {
            var chip = new RadioButton { Content = L.T(labelKey), Classes = { "chip" }, IsChecked = id == choices[0].Id };
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked != true) return;

                pick(id);
                _ = _refresher.RefreshNowAsync();
            };
            chips.Children.Add(chip);
        }

        return chips;
    }

    private async Task LoadAsync()
    {
        try
        {
            var (timeframe, cf) = (_timeframe, _cf);
            var history = await _load(timeframe, cf);
            if ((timeframe, cf) != (_timeframe, _cf)) return; // 그사이 다른 것을 골랐다 — 곧 새 값이 온다

            _graphs.History = history;
            _message.Show(history.Graphs.Count > 0 ? string.Empty : L.T("StorageGraph_NoData"));
        }
        catch (Exception ex)
        {
            _message.Show(ErrorText.Describe(ex), StatusLevel.Error); // 마지막 그래프는 두고 다음 주기에 다시 읽는다
        }

        _message.IsVisible = _message.Text?.Length > 0;
    }
}
