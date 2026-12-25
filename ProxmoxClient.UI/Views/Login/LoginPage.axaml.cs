using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Login;

/// <summary>
///     데스크톱 로그인 화면(WPF LoginWindow). 창 머리글 대신 브랜드 머리글을 쓰므로 페이지 막대는 숨긴다.
///     "종료"는 창을 닫는다(데스크톱 앱은 메인 창을 닫으면 끝난다).
/// </summary>
public partial class LoginPage : ContentPage
{
    private ProfilesViewModel? _model;
    private ProfileItem? _openedWith;

    public LoginPage()
    {
        InitializeComponent();
        NavigationPage.SetHasNavigationBar(this, false);
        ExitSlot.IsVisible = !PlatformInfo.IsTouch; // 태블릿 앱은 스스로 끝낼 수 없다
        // 펼친 목록에서 다른 서버를 고르면 바로 비밀번호를 넣는다(닫힌 채 화살표로 고르는 동안은 그대로 둔다)
        ServerBox.DropDownOpened += (_, _) => _openedWith = _model?.SelectedServer;
        ServerBox.DropDownClosed += (_, _) =>
        {
            if (_model?.SelectedServer != _openedWith) _model?.RequestEntry();
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_model is not null) _model.EntryRequested -= FocusEntry;
        _model = DataContext as ProfilesViewModel;
        if (_model is not null) _model.EntryRequested += FocusEntry;
    }

    /// <summary>비었거나 틀린 칸에 포커스 — 이미 있는 글은 모두 골라 그대로 덮어쓰게 한다.</summary>
    private void FocusEntry(bool account)
    {
        if (PlatformInfo.IsTouch) return; // 화면 키보드가 저절로 올라오지 않게

        var target = !account ? SecretBox : _model!.IsTokenLogin ? TokenBox : UserBox;
        if (!target.IsEffectivelyVisible)
        {
            SignInButton.Focus(NavigationMethod.Tab); // OpenID 는 비밀번호 칸이 없다
            return;
        }

        target.Focus(NavigationMethod.Tab);
        target.SelectAll();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        (TopLevel.GetTopLevel(this) as Window)?.Close();
    }
}
