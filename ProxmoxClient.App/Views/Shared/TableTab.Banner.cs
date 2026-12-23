using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ProxmoxClient.App.Localization;

namespace ProxmoxClient.App.Views.Shared;

/// <summary>표 위 한 줄 알림과 그 작업(예: 백업하지 않는 게스트) — 목록을 읽을 때마다 다시 본다.</summary>
public partial class TableTab
{
    public Func<Task<TableBanner?>>? Banner { get; init; }

    private async Task ShowBannerAsync()
    {
        TableBanner? banner = null;
        try
        {
            if (Banner is not null) banner = await Banner();
        }
        catch (Exception ex)
        {
            App.Log($"[표] 안내를 읽지 못함: {ex.Message}"); // 목록은 그대로 쓸 수 있다
        }

        BannerPanel.Visibility = banner is null ? Visibility.Collapsed : Visibility.Visible;
        BannerPanel.Children.Clear();
        if (banner is null) return;

        BannerPanel.Children.Add(new TextBlock
        {
            Text = banner.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 4), Foreground = (Brush)FindResource(banner.IsError ? "BrushErr" : "BrushWarn")
        });
        foreach (var action in banner.Actions.Where(a => a.Requires is not { IsAvailable: false }))
        {
            var button = new Button { Content = Loc.T(action.LabelKey), Margin = new Thickness(0, 0, 8, 4), Padding = new Thickness(12, 6, 12, 6) };
            button.Click += async (_, _) => await RunActionAsync(action);
            BannerPanel.Children.Add(button);
        }
    }
}
