using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>
///     게스트 탭의 위아래 나눔 — 상세가 펼쳐져 있으면 정한 높이를 쓰고, 접으면 내용만큼만 쓴다. 고르기 전에도 게스트를 모두 보일 수 있으면
///     그 높이를 비워 두어, 골라서 상세가 열려도 목록이 밀리지 않는다.
/// </summary>
public partial class GuestPanel : UserControl
{
    private const double MinDetailHeight = 110;
    private const double MinListHeight = 200;

    /// <summary>그래프 네 장(폭이 좁으면 두 장)이 다 보이는 높이 — 세로로 긴 화면에서 목록 아래가 비면 여기까지 높인다.</summary>
    private const double TallDetailHeight = 445;

    /// <summary>화면 키보드가 떠 이보다 낮아지면 찾는 동안 요약·상세를 접는다 — 찾기 칸 아래에 결과가 보이게.</summary>
    private const double MinTypingHeight = 450;

    private MainViewModel? _vm;
    private double _detailHeight = AppSettings.DefaultGuestDetailHeight; // 배율을 곱하기 전의 높이
    private PveResource? _pressed;
    private double _listHeight;
    private bool _typing;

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
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.RowsArranged -= OnRowsArranged;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is not { } vm) return;

        vm.PropertyChanged += OnVmPropertyChanged;
        vm.RowsArranged += OnRowsArranged;
        _detailHeight = (await vm.LoadSettingsAsync()).GuestDetailHeight;
        ApplyHeight();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsDetailOpen)) ApplyHeight();
    }

    /// <summary>게스트가 늘거나 줄었을 때만 — 경계를 끄는 중에 새로 읽어도 되돌리지 않는다.</summary>
    private void OnRowsArranged()
    {
        if (List.FullHeight != _listHeight) ApplyHeight();
    }

    /// <summary>큰 창에서 정한 높이가 작은 창에서 목록을 화면 밖으로 밀어내지 않게 막는다 — 창을 키우면 정한 높이로 돌아온다.</summary>
    private void ApplyHeight()
    {
        if (_vm is not { } vm) return;

        // 찾은 게스트를 눌러 초점이 떠나도 키보드가 내려갈 때까지는 접어 둔다 — 누른 줄이 밀리지 않게
        _typing = (_typing || List.IsSearching) && Bounds.Height < TextScale.Of(MinTypingHeight) && this.FindAncestorOfType<AppShell>()?.KeyboardInset > 0;
        Top.IsVisible = !_typing;
        _listHeight = List.FullHeight;
        var rows = Layout.RowDefinitions;
        rows[2].MinHeight = _typing ? 0 : MinListHeight;
        var most = Math.Max(MinDetailHeight, Bounds.Height - rows[1].MinHeight - MinListHeight);
        var spare = Bounds.Height - rows[1].MinHeight - _listHeight; // 목록을 다 보이고 남는 높이
        // 글자가 커진 만큼 높이되, 그 때문에 목록이 절반보다 낮아지지는 않게
        var height = Math.Max(_detailHeight, Math.Min(TextScale.Of(_detailHeight), Bounds.Height / 2));
        // 경계를 끌어 정한 높이는 그대로 둔다
        if (_detailHeight == AppSettings.DefaultGuestDetailHeight && Bounds.Height > Bounds.Width)
            height = Math.Max(height, Math.Min(TextScale.Of(TallDetailHeight), spare));
        height = Math.Min(most, height);

        var open = vm.IsDetailOpen && !_typing;
        Splitter.IsVisible = open;
        rows[0].Height = open ? new GridLength(height) : GridLength.Auto;
        rows[0].MinHeight = open ? MinDetailHeight : 0;
        rows[0].MaxHeight = open ? most : double.PositiveInfinity;

        var holds = vm is { IsDetailCollapsed: false, HasNoGuests: false } && height <= spare;
        Overview.MinHeight = holds ? height : 0;
        PickNote.IsVisible = holds && vm.Guests.Count > 0;
    }

    private void OnSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        var height = Layout.RowDefinitions[0].ActualHeight;
        _detailHeight = height > Bounds.Height / 2 ? height : height / Math.Max(1, TextScale.Current);
        _ = _vm?.UpdateSettingsAsync(s => s with { GuestDetailHeight = _detailHeight });
    }
}
