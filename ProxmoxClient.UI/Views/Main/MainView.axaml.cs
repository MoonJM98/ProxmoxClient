using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>데스크톱 메인 화면 — 단축키와 아래 작업 목록의 높이만 맡고, 규칙과 상태는 <see cref="MainViewModel" /> 에 있다.</summary>
public partial class MainView : ContentPage
{
    /// <summary>탭 줄과 게스트 탭의 상세(110)·손잡이(10)·목록(200)이 들어가는 높이 — 아래 작업 목록이 이만큼은 남긴다.</summary>
    private const double MinContentHeight = 390;

    /// <summary>이보다 좁으면 도구 모음의 새로고침·바로 찾기는 아이콘만 보인다.</summary>
    private const double NarrowWidth = 960;

    /// <summary>이보다 좁으면(세로로 편 폴더블) 설정도 — 연결 상태가 자동 새로고침에 가리지 않게.</summary>
    private const double FoldableWidth = 760;

    /// <summary>이보다 좁으면(반으로 나눈 창) 나머지 단추도.</summary>
    private const double SplitWidth = 670;

    private TopLevel? _top;
    private MainViewModel? _vm;
    private double _dockHeight = AppSettings.DefaultTaskPanelHeight;

    public MainView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        SizeChanged += (_, _) => FitSize();
        TextScale.Watch(this, _ => FitSize());
    }

    private void FitSize()
    {
        ApplyDockHeight();
        Layout.Classes.Set("narrow", Bounds.Width < TextScale.Of(NarrowWidth));
        SettingsButton.Classes.Set("short", Bounds.Width < TextScale.Of(FoldableWidth));
        foreach (var button in new[] { SwitchButton, DatacenterButton })
            button.Classes.Set("short", Bounds.Width < TextScale.Of(SplitWidth));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // 초점이 이 화면 밖(막 열렸을 때의 창)에 있어도 듣도록 창에 건다
        _top = TopLevel.GetTopLevel(this);
        _top?.AddHandler(KeyDownEvent, OnShortcut);
        // 글자 크기는 이 위에 연 화면에서도 바꾼다 — 떨어질 때 떼지 않으므로, 다시 붙을 때 두 번 걸리지 않게 먼저 뗀다
        _top?.RemoveHandler(KeyDownEvent, OnTextSizeKey);
        _top?.AddHandler(KeyDownEvent, OnTextSizeKey);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _top?.RemoveHandler(KeyDownEvent, OnShortcut);
        _top = null;
        base.OnDetachedFromVisualTree(e);
    }

    private async void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as MainViewModel;
        if (_vm is not { } vm) return;

        vm.PropertyChanged += OnVmPropertyChanged;
        _dockHeight = (await vm.LoadSettingsAsync()).TaskPanelHeight;
        ApplyDockHeight();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ShowTaskDock)) ApplyDockHeight();
    }

    /// <summary>작은 창에서는 정한 높이보다 낮춘다 — 창을 키우면 돌아온다.</summary>
    private void ApplyDockHeight()
    {
        var rows = Layout.RowDefinitions;
        var open = _vm?.ShowTaskDock == true;
        rows[3].Height = open ? new GridLength(_dockHeight) : GridLength.Auto;
        rows[3].MinHeight = open ? AppSettings.MinTaskPanelHeight : 0;
        rows[3].MaxHeight = open
            ? Math.Max(rows[3].MinHeight, rows[1].ActualHeight + rows[3].ActualHeight - MinContentHeight)
            : double.PositiveInfinity;
    }

    private void OnTaskDockResized(object? sender, VectorEventArgs e)
    {
        _dockHeight = Layout.RowDefinitions[3].ActualHeight;
        _ = _vm?.UpdateSettingsAsync(s => s with { TaskPanelHeight = _dockHeight });
    }

    private void OnTaskOpened(PveTask task)
    {
        _vm?.OpenTaskCommand.Execute(task);
    }

    /// <summary>F5 새로 고침 · Ctrl+F 검색 · Ctrl+1~4 탭 · Esc 검색 지우기 → 상세 닫기. 입력 칸이 먼저 쓴 키는 오지 않는다.</summary>
    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        var dialogs = AppServices.Dialogs;
        if (_vm is not { } vm || dialogs.IsDialogOpen || dialogs.IsSheetOpen || dialogs.IsBusyVisible
            || !ReferenceEquals(AppServices.Navigator.CurrentPage, this))
            return;

        if (e.KeyModifiers == AppKeys.Command) e.Handled = OnCommandKey(vm, e.Key);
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

    /// <summary>글자 크기 — Ctrl+= 크게 · Ctrl+- 작게 · Ctrl+0 보통. 설정 화면에서는 그 화면의 칸으로 바꾼다.</summary>
    private static void OnTextSizeKey(object? sender, KeyEventArgs e)
    {
        var navigator = AppServices.Navigator;
        if ((e.KeyModifiers & ~KeyModifiers.Shift) != AppKeys.Command // "Ctrl++" 는 Shift 와 함께 눌린다
            || navigator.Home is not MainViewModel vm || navigator.CurrentPage is ContentPage { Content: AppSettingsPage })
            return;

        var percent = e.Key switch
        {
            Key.OemPlus or Key.Add => TextScale.UserPercent + AppSettings.TextPercentStep,
            Key.OemMinus or Key.Subtract => TextScale.UserPercent - AppSettings.TextPercentStep,
            Key.D0 or Key.NumPad0 => AppSettings.DefaultTextPercent,
            _ => 0
        };
        if (percent == 0) return;

        e.Handled = true;
        percent = Math.Clamp(percent, AppSettings.MinTextPercent, AppSettings.MaxTextPercent);
        TextScale.UserPercent = percent;
        AppServices.Dialogs.Toast(L.T("Disp_TextPercent", percent));
        _ = vm.UpdateSettingsAsync(s => s with { TextPercent = percent });
    }
}
