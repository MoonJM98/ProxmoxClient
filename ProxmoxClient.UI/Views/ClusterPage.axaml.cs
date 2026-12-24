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

    /// <summary>뒤로 가기(← · 밀기 · 기기 단추)는 곧 로그아웃이다 — 화면을 빼지 않고 로그아웃 확인으로 넘긴다.</summary>
    private Task OnNavigating(NavigatingFromEventArgs e)
    {
        if (e.NavigationType == NavigationType.Pop && DataContext is ClusterViewModel vm)
        {
            e.Cancel = true;
            vm.LogoutCommand.Execute(null);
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
