using Avalonia.Controls;
using ProxmoxClient.UI.Views.Guest;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>고른 게스트의 상세.</summary>
public partial class GuestDetailPane : UserControl
{
    /// <summary>이보다 낮으면 그래프의 축 글자가 서로 겹친다.</summary>
    private const double MinGraphHeight = 120;

    public GuestDetailPane()
    {
        InitializeComponent();
        Body.SizeChanged += (_, e) => GraphArea.IsVisible = e.NewSize.Height >= MinGraphHeight;
        DataContextChanged += (_, _) =>
            ConsoleSplit.Flyout = DataContext is MainViewModel vm ? new ConsoleMenu(vm.Session, () => vm.SelectedGuest) : null;
    }
}
