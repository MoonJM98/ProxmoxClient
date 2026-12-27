using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views;

/// <summary>모바일 페이지와 데스크톱 상세 창이 함께 쓰는 화면.</summary>
public partial class GuestDetailView : UserControl
{
    public GuestDetailView()
    {
        InitializeComponent();
        PlaceActions();
        Head.SizeChanged += (_, _) => PlaceActions();
    }

    /// <summary>폭이 되면 전원·콘솔 단추를 요약 카드 옆에 둔다 — 눕힌 화면은 낮아서 카드 아래에 두면 밀어야 보인다.</summary>
    private void PlaceActions()
    {
        var beside = Head.Bounds.Width >= TextScale.Of(560) && Actions.Children.Any(child => child.IsVisible);
        Grid.SetRow(Actions, beside ? 0 : 1);
        Grid.SetColumn(Actions, beside ? 1 : 0);
        Grid.SetColumnSpan(Actions, beside ? 1 : 2);
        Actions.Width = beside ? TextScale.Of(260) : double.NaN;
        Actions.Margin = beside ? new Thickness(12, -12, 0, 0) : default; // 맨 위 단추도 카드와의 간격 12 를 달고 있다
    }
}
