using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Media;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>데이터센터 [요약] — 카드는 폭에 맞춰 나란히(PC·태블릿) 또는 아래로(휴대폰) 놓인다.</summary>
public partial class ClusterSummaryView : UserControl, IShortcutTarget
{
    public static readonly IValueConverter LevelBrush = new FuncValueConverter<StatusLevel, IBrush>(Conv.LevelBrush);

    public ClusterSummaryView()
    {
        InitializeComponent();
    }

    public ClusterSummaryView(ClusterSummaryViewModel model) : this()
    {
        DataContext = model;
        Body.Margin = PlatformInfo.IsDesktop ? new Thickness(20, 16) : new Thickness(12);
        AttachedToVisualTree += (_, _) => model.Start();
        DetachedFromVisualTree += (_, _) => model.Stop();
    }

    bool IShortcutTarget.OnShortcut(KeyEventArgs e)
    {
        if (e.Key != Key.F5) return false;

        _ = ((ClusterSummaryViewModel)DataContext!).RefreshAsync();
        return true;
    }
}
