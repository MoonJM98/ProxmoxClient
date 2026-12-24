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

    /// <summary>이보다 좁으면 정보 옆에 그래프를 놓을 자리가 없다.</summary>
    private const double MinGraphBodyWidth = 460;

    public GuestDetailPane()
    {
        InitializeComponent();
        Header.SizeChanged += (_, _) => FitHeader();
        Actions.SizeChanged += (_, _) => FitHeader();
        Body.SizeChanged += (_, e) => FitGraph(e.NewSize);
        GraphArea.SizeChanged += (_, e) => GraphTitle.IsVisible = e.NewSize.Width >= TextScale.Of(250);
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

    /// <summary>그래프가 빠지면 정보가 폭을 다 쓴다.</summary>
    private void FitGraph(Size size)
    {
        GraphArea.IsVisible = size.Height >= TextScale.Of(MinGraphHeight) && size.Width >= TextScale.Of(MinGraphBodyWidth);
        Body.ColumnDefinitions[1].Width = GraphArea.IsVisible ? GridLength.Star : GridLength.Auto;
    }
}
