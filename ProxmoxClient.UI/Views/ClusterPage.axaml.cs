using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views;

public partial class ClusterPage : TabbedPage
{
    public ClusterPage()
    {
        InitializeComponent();
        Navigating += OnNavigating;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ClusterViewModel vm) vm.PropertyChanged += (_, e) => StartAtTop(e.PropertyName);
        };
        LowScreen.Watch(this, low =>
        {
            var (from, to) = low ? (GuestTopPlace, GuestTopInList) : (GuestTopInList, GuestTopPlace);
            from.Child = null;
            to.Child = GuestTop;
            GuestTop.Classes.Set("low", low);
        });
        PlaceStateChips();
        SearchRow.SizeChanged += (_, _) => PlaceStateChips();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SafeAreaPaddingProperty) Classes.Set("inset", SafeAreaPadding.Left + SafeAreaPadding.Right > 0);
    }

    /// <summary>찾는 말·거르기·정렬·묶기를 바꾸면 목록을 맨 위부터 보인다 — 보던 자리에 머물면 맨 앞에 온 줄을 못 보고 지나친다.</summary>
    private void StartAtTop(string? changed)
    {
        switch (changed)
        {
            case nameof(ClusterViewModel.SearchText) or nameof(ClusterViewModel.Filter) or nameof(ClusterViewModel.Options) or nameof(ClusterViewModel.Grouping):
                GuestScroll.Offset = default;
                break;
            case nameof(ClusterViewModel.TaskFilter):
                TaskScroll.Offset = default;
                break;
        }
    }

    /// <summary>폭이 되면 거르기 칩을 찾기 칸 옆에 둔다 — 눕힌 화면은 낮아서 한 줄이 아쉽다.</summary>
    private void PlaceStateChips()
    {
        var beside = SearchRow.Bounds.Width >= TextScale.Of(480);
        Grid.SetRow(StateChips, beside ? 0 : 1);
        Grid.SetColumn(StateChips, beside ? 3 : 0);
        Grid.SetColumnSpan(StateChips, beside ? 1 : 4);
        StateChips.Margin = beside ? new Thickness(8, 0, -8, 0) : new Thickness(0, 4, 0, 0);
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
