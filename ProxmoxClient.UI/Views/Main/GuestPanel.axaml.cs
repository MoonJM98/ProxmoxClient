using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>게스트 탭의 위아래 나눔 — 상세가 펼쳐져 있을 때만 정한 높이를 쓰고, 요약·접은 상세는 내용만큼만 쓴다.</summary>
public partial class GuestPanel : UserControl
{
    private const double MinDetailHeight = 110;

    private MainViewModel? _vm;
    private double _detailHeight = AppSettings.DefaultGuestDetailHeight; // 배율을 곱하기 전의 높이
    private PveResource? _pressed;

    public GuestPanel()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        SizeChanged += (_, _) => ApplyHeight();
        TextScale.Watch(this, _ => ApplyHeight());
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
    }

    public void FocusSearch() => List.FocusSearch();

    /// <summary>Esc — 여러 대 선택 풀기 → 검색 지우기 → 상세 닫기 순서로 하나씩.</summary>
    public bool Escape()
    {
        if (_vm is not { } vm) return false;

        if (!vm.IsMultiSelect && vm.IsGuestListFiltered) vm.ClearGuestSearchCommand.Execute(null);
        else if (vm.HasSelectedGuest || vm.IsMultiSelect) vm.ClearSelectionCommand.Execute(null);
        else return false;

        return true;
    }

    /// <summary>
    ///     더블클릭 → 콘솔. 첫 클릭에 상세가 열리며 줄이 밀려 두 번째 클릭은 다른 줄이나 상세 위에 떨어진다 —
    ///     처음 누른 게스트로 연다.
    /// </summary>
    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.Properties.IsLeftButtonPressed || e.KeyModifiers != KeyModifiers.None) return;

        if (e.ClickCount == 1)
        {
            _pressed = GuestListPane.GuestAt(e.Source);
        }
        else if (e.ClickCount == 2 && _pressed is { } guest && _vm is { IsMultiSelect: false } vm)
        {
            e.Handled = true;
            _pressed = null;
            vm.SelectedGuest = guest;
            vm.OpenConsoleCommand.Execute(null);
        }
    }

    private async void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as MainViewModel;
        if (_vm is not { } vm) return;

        vm.PropertyChanged += OnVmPropertyChanged;
        _detailHeight = (await vm.LoadSettingsAsync()).GuestDetailHeight;
        ApplyHeight();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsDetailOpen)) ApplyHeight();
    }

    /// <summary>큰 창에서 정한 높이가 작은 창에서 목록을 화면 밖으로 밀어내지 않게 막는다 — 창을 키우면 정한 높이로 돌아온다.</summary>
    private void ApplyHeight()
    {
        var open = _vm?.IsDetailOpen == true;
        var rows = Layout.RowDefinitions;
        // 글자가 커진 만큼 높이되, 그 때문에 목록이 절반보다 낮아지지는 않게
        rows[0].Height = open
            ? new GridLength(Math.Max(_detailHeight, Math.Min(TextScale.Of(_detailHeight), Bounds.Height / 2)))
            : GridLength.Auto;
        rows[0].MinHeight = open ? MinDetailHeight : 0;
        rows[0].MaxHeight = open
            ? Math.Max(MinDetailHeight, Bounds.Height - rows[1].MinHeight - rows[2].MinHeight)
            : double.PositiveInfinity;
    }

    private void OnSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        var height = Layout.RowDefinitions[0].ActualHeight;
        _detailHeight = height > Bounds.Height / 2 ? height : height / Math.Max(1, TextScale.Current);
        _ = _vm?.UpdateSettingsAsync(s => s with { GuestDetailHeight = _detailHeight });
    }
}
