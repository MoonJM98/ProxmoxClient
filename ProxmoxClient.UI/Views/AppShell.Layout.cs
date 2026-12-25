using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views;

/// <summary>
///     접고 펴거나 창을 나눠 화면 크기가 달라지거나 글자를 키우면 휴대폰·태블릿 배치를 바꾼다. 이미 만든 화면은 바뀌지 않으므로 첫 화면과
///     서버 홈을 새로 만들어 끼우고, 다른 화면이나 시트가 열려 있으면 그대로 두었다가 홈으로 돌아올 때 바꾼다.
/// </summary>
public partial class AppShell
{
    private const int SettleMs = 300;

    /// <summary>화면 크기에 맞는 배치 — 바꿀 수 있을 때까지 <see cref="PlatformInfo.FormFactor" /> 와 다르다.</summary>
    private FormFactor _fitting = PlatformInfo.FormFactor;

    private int _changes;

    /// <summary>크기가 달라져도 배치를 바꾸지 않는다 — 배치와 창 크기를 따로 고르는 검사 도구가 쓴다.</summary>
    public bool KeepsLayout { get; init; }

    private bool FollowsLayout => PlatformInfo.IsTouch && !KeepsLayout;

    private bool IsWaiting => FollowsLayout && _fitting != PlatformInfo.FormFactor;

    private bool IsAtHome => _navigation.CurrentPage?.DataContext is IServerHome or ProfilesViewModel { IsSigningIn: false, HasTyped: false }
                             && AppServices.Dialogs is { IsDialogOpen: false, IsSheetOpen: false, IsBusyVisible: false };

    /// <summary>크기가 잇달아 바뀌는 동안은 기다렸다가, 멈춘 뒤 한 번만 본다.</summary>
    private async void FitLayout()
    {
        if (!FollowsLayout) return;

        var change = ++_changes;
        await Task.Delay(SettleMs);
        if (change != _changes || _topLevel is null) return;

        MeasureLayout(_topLevel);
        SwitchLayout();
    }

    private void MeasureLayout(TopLevel top)
    {
        var window = top.ClientSize;
        _fitting = PlatformInfo.LayoutFor(PlatformInfo.ShortSide ?? Math.Min(window.Width, window.Height), TextScale.Current);
        // 홈으로 돌아올 때 앞 배치의 홈이 미끄러져 들어온 뒤에 바뀌지 않게
        if (IsWaiting) _navigation.PageTransition = null;
        else _navigation.ClearValue(NavigationPage.PageTransitionProperty);
    }

    /// <summary>설정에서 글자 크기를 저장하지 않고 나가면 홈으로 돌아오기 전에 되돌아오므로 기다리지 않고 잰다.</summary>
    private void OnTextScaled()
    {
        if (!FollowsLayout) return;

        MeasureLayout(_topLevel!);
        FitLayout();
    }

    /// <summary>첫 화면부터 맞는 배치로 연다.</summary>
    private void StartLayout(TopLevel top)
    {
        if (!FollowsLayout) return;

        MeasureLayout(top);
        ApplyLayout();
    }

    private void ApplyLayout()
    {
        PlatformInfo.FormFactor = _fitting;
        ((App)Application.Current!).ApplyLayout();
        _navigation.ClearValue(NavigationPage.PageTransitionProperty);
    }

    private async void SwitchLayout()
    {
        if (!IsWaiting || _navigation.IsNavigating || !IsAtHome) return;

        ApplyLayout();
        var first = PageFactory.Create(new ProfilesViewModel());
        if (_navigation.CurrentPage!.DataContext is IServerHome home)
        {
            var old = _navigation.NavigationStack[0];
            _navigation.InsertPage(first, old);
            _navigation.RemovePage(old);
            await _navigation.ReplaceAsync(PageFactory.CreateHome(home.HandOff()), null);
        }
        else
        {
            await _navigation.ReplaceAsync(first, null);
        }

        Overlay.OnLayoutChanged();
    }

    /// <summary>다른 화면에서 홈으로 돌아왔다.</summary>
    private void OnNavigationChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == NavigationPage.IsNavigatingProperty) SwitchLayout();
    }

    /// <summary>시트나 대화상자가 닫혔다 — 고른 것이 다른 화면을 열 수 있으므로 잠깐 기다렸다 본다.</summary>
    private void OnDialogsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsWaiting) FitLayout();
    }
}
