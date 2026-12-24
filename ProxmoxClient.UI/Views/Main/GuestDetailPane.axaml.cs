using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>고른 게스트의 상세.</summary>
public partial class GuestDetailPane : UserControl
{
    /// <summary>이보다 낮으면 그래프의 축 글자가 서로 겹친다.</summary>
    private const double MinGraphHeight = 120;

    /// <summary>머리글에 이름과 상태가 들어가는 폭.</summary>
    private const double NameWidth = 230;

    public GuestDetailPane()
    {
        InitializeComponent();
        Header.SizeChanged += (_, _) => FitHeader();
        Actions.SizeChanged += (_, _) => FitHeader();
        Body.SizeChanged += (_, e) => GraphArea.IsVisible = e.NewSize.Height >= MinGraphHeight;
        DataContextChanged += (_, _) =>
            ConsoleSplit.Flyout = DataContext is MainViewModel vm ? new ConsoleMenu(vm.Session, () => vm.SelectedGuest) : null;
    }

    /// <summary>좁은 화면(세로로 편 폴더블)에서 단추가 이름을 가리지 않게 아래 줄로 내린다.</summary>
    private void FitHeader()
    {
        var below = Header.Bounds.Width < TextScale.Of(NameWidth) + Actions.DesiredSize.Width + Toggles.DesiredSize.Width;
        Grid.SetRow(Actions, below ? 1 : 0);
        Grid.SetColumn(Actions, below ? 0 : 2);
        Grid.SetColumnSpan(Actions, below ? 4 : 1);
        Actions.Margin = new Thickness(0, below ? 10 : 0, 0, 0);
    }
}
