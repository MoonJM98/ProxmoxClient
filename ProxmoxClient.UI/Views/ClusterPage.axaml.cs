using Avalonia.Controls;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views;

public partial class ClusterPage : TabbedPage
{
    public ClusterPage()
    {
        InitializeComponent();
        Navigating += OnNavigating;
        LowScreen.Watch(this, low =>
        {
            var (from, to) = low ? (GuestTopPlace, GuestTopInList) : (GuestTopInList, GuestTopPlace);
            from.Child = null;
            to.Child = GuestTop;
        });
    }

    /// <summary>뒤로 가기(← · 밀기 · 기기 단추)로는 이 화면을 빼지 않는다 — 다른 탭이면 첫 탭(게스트)으로, 첫 탭이면 로그아웃을 묻는다.</summary>
    private Task OnNavigating(NavigatingFromEventArgs e)
    {
        if (e.NavigationType == NavigationType.Pop && DataContext is ClusterViewModel vm)
        {
            e.Cancel = true;
            if (vm.SectionIndex > 0) vm.SectionIndex = 0;
            else vm.LogoutCommand.Execute(null);
        }

        return Task.CompletedTask;
    }

    /// <summary>당겨서 새로 고침.</summary>
    private async void OnRefreshRequested(object? sender, RefreshRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (DataContext is ClusterViewModel vm) await vm.RefreshAsync(true);
        }
        finally
        {
            deferral.Complete();
        }
    }
}
