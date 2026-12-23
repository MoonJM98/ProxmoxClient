using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>데스크톱 메인 화면 — 단축키만 맡고, 규칙과 상태는 <see cref="MainViewModel" /> 에 있다.</summary>
public partial class MainView : ContentPage
{
    private TopLevel? _top;

    public MainView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // 초점이 이 화면 밖(막 열렸을 때의 창)에 있어도 듣도록 창에 건다
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnShortcut);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(KeyDownEvent, OnShortcut);
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>F5 새로 고침 · Ctrl+F 검색 · Ctrl+1~4 탭 · Esc 검색 지우기 → 상세 닫기. 입력 칸이 먼저 쓴 키는 오지 않는다.</summary>
    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        var dialogs = AppServices.Dialogs;
        if (Vm is not { } vm || dialogs.IsDialogOpen || dialogs.IsSheetOpen || dialogs.IsBusyVisible
            || !ReferenceEquals(AppServices.Navigator.CurrentPage, this))
            return;

        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (e.KeyModifiers == command) e.Handled = OnCommandKey(vm, e.Key);
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.F5)
        {
            vm.RefreshCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape)
        {
            e.Handled = vm.ShowGuestsPanel ? Guests.Escape() : vm.ShowTasksPanel && Tasks.Escape();
        }
    }

    private bool OnCommandKey(MainViewModel vm, Key key)
    {
        switch (key)
        {
            case >= Key.D1 and <= Key.D4:
                vm.NavIndex = key - Key.D1;
                return true;
            case Key.F when vm.ShowTasksPanel:
                Tasks.FocusSearch();
                return true;
            case Key.F:
                vm.NavIndex = 0;
                Guests.FocusSearch();
                return true;
            default:
                return false;
        }
    }
}
