using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Terminal;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>
///     콘솔 창 하나 — 휴대폰과 같은 콘솔·터미널 페이지를 자기 화면 스택에 담는다(콘솔 설정은 이 창 안에서 열린다).
///     창을 닫으면 세션도 끝난다.
/// </summary>
public sealed class ConsoleWindow : Window
{
    /// <summary>전체 화면 키 — VNC·RDP 에서는 F11 을 게스트가 쓴다(브라우저·부팅 메뉴).</summary>
    public const string ScreenShortcut = "Ctrl+Alt+Enter", TerminalShortcut = "F11";

    private readonly NavigationPage _navigation = new() { PageTransition = null };
    private Page? _page;
    private WindowState _beforeFullScreen;
    private bool _asking;

    public ConsoleWindow(ViewModelBase console, ConsoleTargetKey target)
    {
        Console = console;
        Target = target;
        Title = console is ConsoleViewModel vm ? $"{vm.Title} · {vm.Protocol.ToString().ToUpperInvariant()}" : console.Title;
        Width = TextScale.Of(1100); // 큰 모니터에서는 글자와 함께 커진다
        Height = TextScale.Of(760);
        MinWidth = 480;
        MinHeight = 320;
        Navigator.Attach(_navigation);
        Content = new Grid { Children = { new PageNavigationHost { Page = _navigation }, new DialogLayer() } };
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel); // 게스트로 가기 전에
    }

    public ViewModelBase Console { get; }

    public ConsoleTargetKey Target { get; }

    /// <summary>이 창의 화면 스택 — 맨 아래가 콘솔.</summary>
    public Navigator Navigator { get; } = new();

    public bool HasConnectedTerminal => Console is TerminalViewModel { IsConnected: true };

    /// <summary>이미 열린 콘솔을 다시 열었다 — 앞으로 가져오고, 끊겨 있었으면 다시 연결한다.</summary>
    public void BringToFront()
    {
        DialogLayer.BringToFront(this);
        if (Console is ConsoleViewModelBase { CanReconnect: true } console) _ = console.ReconnectAsync();
    }

    /// <summary>다른 콘솔에서 복사한 글이 PC 클립보드에 들어왔다 — 지금 보고 있는 이 게스트에도 보낸다.</summary>
    public void SyncClipboard()
    {
        _ = (_page as ConsolePage)?.SyncToGuestAsync();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _page = PageFactory.Create(Console, inWindow: true);
        _ = _navigation.PushAsync(_page);
    }

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        var pressed = Console is TerminalViewModel
            ? e is { Key: Key.F11, KeyModifiers: KeyModifiers.None }
            : e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Control | KeyModifiers.Alt };
        if (!pressed) return;

        ToggleFullScreen();
        e.Handled = true;
    }

    public void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _beforeFullScreen;
            return;
        }

        _beforeFullScreen = WindowState;
        WindowState = WindowState.FullScreen;
        AppServices.Dialogs.Toast(L.T("Con_FullScreenHint",
            Console is TerminalViewModel ? TerminalShortcut : ScreenShortcut));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty) (_page as ConsolePage)?.OnWindowActive(IsActive);
        if (change.Property != WindowStateProperty || _page is null) return;

        var (before, now) = change.GetOldAndNewValue<WindowState>();
        if (before == WindowState.FullScreen || now == WindowState.FullScreen)
        {
            (_page as ConsolePage)?.SetFullScreen(now == WindowState.FullScreen);
            (_page as TerminalPage)?.SetFullScreen(now == WindowState.FullScreen);
        }

        // 최소화한 동안은 보이지 않으니 화면 갱신을 멈춘다. 설정 화면이 덮고 있으면 이미 멈춰 있다
        if (_navigation.StackDepth != 1) return;

        if (now == WindowState.Minimized) Console.NotifyDisappearing(removed: false);
        else if (before == WindowState.Minimized) Console.NotifyAppearing();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.IsProgrammatic || e.CloseReason == WindowCloseReason.OSShutdown) return;

        var files = ConsoleWindows.FilesIn([this]);
        if (e.CloseReason == WindowCloseReason.ApplicationShutdown)
        {
            e.Cancel = ConsoleWindows.AsksBeforeExit; // 메인 창이 묻는다
        }
        else if (_asking || files is null && DialogLayer.IsOpenIn(this))
        {
            e.Cancel = true; // 이 창에 떠 있는 대화상자에 먼저 답해야 한다
        }
        else if (HasConnectedTerminal || files is not null)
        {
            e.Cancel = true;
            _ = CloseAfterConfirmAsync(files);
        }
    }

    /// <param name="files">함께 멈추는 파일을 알리는 글.</param>
    private async Task CloseAfterConfirmAsync(string? files)
    {
        _asking = true;
        DialogLayer.BringToFront(this);
        if (await (HasConnectedTerminal ? ((TerminalViewModel)Console).ConfirmLeaveAsync(files)
                : AppServices.Dialogs.ConfirmAsync(L.T("Con_CloseTitle"), files!, L.T("Common_Close"), true)))
        {
            await FileTransfer.StopAsync([this]);
            Close();
        }

        _asking = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Console.NotifyDisappearing(removed: true);
    }
}
