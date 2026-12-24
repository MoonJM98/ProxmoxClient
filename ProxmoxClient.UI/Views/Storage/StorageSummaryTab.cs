using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.UI.Views.Storage;

/// <summary>저장소 [요약] — 얼마나 찼는지와 상태, 기간마다의 용량 그래프를 한 화면에.</summary>
public sealed class StorageSummaryTab : UserControl
{
    private readonly ProxmoxApiClient _api;
    private readonly string _node;
    private readonly string _storage;
    private readonly PeriodicRefresher _status;
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Conv.ErrorBrush, IsVisible = false };
    private readonly Border _overview = new() { Classes = { "card" }, IsVisible = false };
    private readonly Border _graphCard = new() { Classes = { "card" }, IsVisible = false };

    public StorageSummaryTab(ProxmoxApiClient api, string node, string storage)
    {
        _api = api;
        _node = node;
        _storage = storage;
        _status = new PeriodicRefresher(TimeSpan.FromSeconds(10), LoadStatusAsync);
        AttachedToVisualTree += (_, _) =>
        {
            _status.Start();
            _ = _status.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) => _status.Stop();

        var card = StatCard.Create("MainWindow_29");
        card.Children.Add(new UsageGraphBox(async (timeframe, cf) => new UsageHistory(timeframe, await _api.Storage.RrdDataAsync(_node, _storage, timeframe, cf)))
        {
            GraphHeight = 260
        });
        _graphCard.Child = card;
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Classes = { "body" }, Margin = PlatformInfo.IsDesktop ? new Thickness(20, 16) : new Thickness(12), Spacing = 12,
                Children = { _error, new TilePanel { MinTileWidth = PlatformInfo.IsDesktop ? 380 : 340, Children = { _overview, _graphCard } } }
            }
        };
    }

    public Task ReloadAsync() => _status.RefreshNowAsync();

    private async Task LoadStatusAsync()
    {
        try
        {
            Show(await _api.Storage.StatusAsync(_node, _storage));
            _error.IsVisible = false;
        }
        catch (Exception ex)
        {
            _error.Text = ErrorText.Describe(ex); // 앞에서 읽은 값은 남겨 둔다
            _error.IsVisible = true;
        }
    }

    private void Show(Row status)
    {
        var isActive = IsOn(status, "active");
        var state = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                StatCard.Dot(isActive ? StatusLevel.Good : StatusLevel.Error),
                new TextBlock
                {
                    Text = $"{L.T(IsOn(status, "enabled") ? "St_StorageOn" : "St_StorageOff")} · {L.T(isActive ? "St_StorageConnected" : "St_StorageOffline")}"
                }
            }
        };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { state } };
        var card = StatCard.Create();
        card.Children.Add(header);
        var total = (long)(Number(status, "total") ?? 0);
        if (total > 0)
        {
            var used = (long)(Number(status, "used") ?? 0);
            var percent = Format.Ratio(used, total);
            header.Children.Add(new TextBlock { Text = Format.Percent(percent), Classes = { "headline" } });
            Grid.SetColumn(state, 1);
            state.HorizontalAlignment = HorizontalAlignment.Right;
            card.Children.Add(StatCard.Bar(percent));
            card.Children.Add(StatCard.Line(L.T("St_Used"), Format.UsedOf(used, total)));
            card.Children.Add(StatCard.Line(L.T("NodeDisks_Free"), TableFormats.Bytes(Text(status, "avail"))));
            card.Children.Add(new Border { Height = 4 });
        }

        card.Children.Add(StatCard.Line(L.T("Table_Type"), TableFormats.StorageType(Text(status, "type"))));
        card.Children.Add(StatCard.Line(L.T("Table_Content"), TableFormats.StorageContent(Text(status, "content"))));
        card.Children.Add(StatCard.Line(L.T("Table_Shared"), L.T(IsOn(status, "shared") ? "GuestOptions_Yes" : "GuestOptions_No")));
        _overview.Child = card;
        _overview.IsVisible = true;
        _graphCard.IsVisible = total > 0 || !isActive; // ESXi 처럼 연결돼 있어도 용량을 모르는 저장소는 그릴 것이 없다
    }

    private static string Text(Row row, string key) => row.GetValueOrDefault(key) ?? string.Empty;

    private static bool IsOn(Row row, string key) => Text(row, key) is "1" or "true";

    private static double? Number(Row row, string key)
    {
        return double.TryParse(Text(row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
