using System.ComponentModel;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>게스트 목록 — 표의 선택·정렬과 뷰모델을 잇는다.</summary>
public partial class GuestListPane : UserControl
{
    private MainViewModel? _vm;
    /// <summary>뷰모델에 맞춰 표의 선택을 바꾸는 중 — 되돌아온 선택 알림은 무시한다.</summary>
    private bool _syncing;
    /// <summary>손가락이 닿아 있다 — 표는 닿자마자 고르지만, 목록을 미는 것일 수 있어 뗄 때까지 기다린다.</summary>
    private bool _touching;

    public GuestListPane()
    {
        InitializeComponent();
        TapSelectButton.IsVisible = PlatformInfo.IsTouch;
        DataContextChanged += OnDataContextChanged;
        GuestGrid.SelectionChanged += (_, _) => PushSelection();
        GuestGrid.Sorting += (_, _) => Dispatcher.UIThread.Post(SaveSort); // 알림이 정렬보다 먼저 온다
        Tables.HideWhenNarrow(GuestGrid, ("UptimeSeconds", 1170), ("MaxDiskBytes", 1050), ("Node", 850));
        GuestGrid.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
        GuestGrid.AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Tunnel);
        GuestGrid.AddHandler(PointerPressedEvent, OnTouchPressed, RoutingStrategies.Tunnel);
        GuestGrid.AddHandler(PointerReleasedEvent, (_, _) => EndTouch(), RoutingStrategies.Bubble, handledEventsToo: true);
        GuestGrid.PointerCaptureLost += (_, _) => EndTouch();
        GuestGrid.Tapped += OnTapped;
        SearchBox.KeyDown += OnSearchKeyDown;
        SizeChanged += (_, _) => FitHeader();
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    /// <summary>화면의 줄에 있는 게스트 — 머리글·빈 영역이면 null.</summary>
    public static PveResource? GuestAt(object? source)
    {
        return (source as Visual)?.FindAncestorOfType<DataGridRow>()?.DataContext as PveResource;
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
        GuestGrid.ContextMenu = Menu("GuestMenu");
        NoGuestsNote.Command = vm is { CanCreate: true, HasCreateEntries: true }
            ? new RelayCommand(() => ShowCreateMenu(NoGuestsNote))
            : null;
        ApplySort(await vm.LoadSettingsAsync());
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.SelectedGuests):
                SyncSelection();
                GuestGrid.ContextMenu = Menu(_vm!.IsMultiSelect ? "BulkMenu" : "GuestMenu");
                FitHeader();
                if (_vm.SelectedGuests.Count == 0) TapSelectButton.IsChecked = false;
                break;
            case nameof(MainViewModel.IsDetailOpen) when _vm!.SelectedGuest is { } guest:
                // 상세가 열려 목록이 줄면 방금 고른 줄이 가려질 수 있다
                Dispatcher.UIThread.Post(() => GuestGrid.ScrollIntoView(guest, null), DispatcherPriority.Background);
                break;
        }
    }

    /// <summary>좁은 화면에서는 한꺼번에 하는 단추가 필터 칩의 자리를 쓴다.</summary>
    private void FitHeader()
    {
        FilterChips.IsVisible = _vm?.IsMultiSelect != true || Bounds.Width >= 1060;
    }

    private ContextMenu Menu(string key)
    {
        return (ContextMenu)Resources[key]!;
    }

    // ---- 선택

    private void PushSelection()
    {
        if (_syncing || _touching) return;

        _vm?.SelectGuests(GuestGrid.SelectedItems.Cast<PveResource>().ToList(), GuestGrid.SelectedItem as PveResource);
    }

    private void SyncSelection()
    {
        if (_touching) return; // 누른 줄이 뷰모델에 가기 전 — 되돌리면 누른 것이 사라진다

        var wanted = _vm!.SelectedGuests;
        if (GuestGrid.SelectedItems.Count == wanted.Count && wanted.All(GuestGrid.SelectedItems.Contains)) return;

        _syncing = true;
        try
        {
            GuestGrid.SelectedItem = wanted.FirstOrDefault();
            foreach (var guest in wanted.Skip(1)) GuestGrid.SelectedItems.Add(guest);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnTouchPressed(object? sender, PointerPressedEventArgs e)
    {
        _touching = e.Pointer.Type == PointerType.Touch;
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (!_touching || _vm is not { } vm) return;

        _touching = false;
        if (TapSelectButton.IsChecked != true)
        {
            PushSelection();
        }
        else if (GuestAt(e.Source) is { } guest)
        {
            var picked = vm.SelectedGuests.Contains(guest)
                ? vm.SelectedGuests.Where(g => g != guest).ToList()
                : [..vm.SelectedGuests, guest];
            vm.SelectGuests(picked, picked.LastOrDefault());
            SyncSelection();
        }
    }

    private void EndTouch()
    {
        if (!_touching) return;

        // 누르기(Tapped)는 이 뒤에 온다 — 오지 않으면 목록을 민 것이므로 고르기 전으로 되돌린다
        Dispatcher.UIThread.Post(() =>
        {
            if (!_touching) return;

            _touching = false;
            SyncSelection();
        });
    }

    /// <summary>길게 눌러 연 메뉴도 그 줄의 것이어야 한다 — 닿았을 때 표만 바뀌었으므로 뷰모델에 먼저 알린다.</summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (_vm is not { } vm) return;

        _touching = false;
        if (GuestAt(e.Source) is { } guest && !vm.SelectedGuests.Contains(guest)) vm.SelectGuests([guest], guest);
        SyncSelection();
        if (vm.SelectedGuest is null) e.Handled = true; // 고른 게스트가 없으면 메뉴도 없다
    }

    // ---- 정렬

    private void OnRowsArranged()
    {
        _syncing = true;
        Tables.Resort(GuestGrid);
        _syncing = false;
        SyncSelection();
    }

    private void ApplySort(AppSettings settings)
    {
        if (GuestGrid.Columns.All(c => c.SortMemberPath != settings.GuestSortColumn)) return;

        GuestGrid.CollectionView.SortDescriptions.Add(DataGridSortDescription.FromPath(settings.GuestSortColumn,
            settings.GuestSortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending));
    }

    private void SaveSort()
    {
        var sort = GuestGrid.CollectionView.SortDescriptions.FirstOrDefault();
        _ = _vm?.UpdateSettingsAsync(s => s with
        {
            GuestSortColumn = sort?.PropertyPath ?? string.Empty,
            GuestSortDescending = sort?.Direction == ListSortDirection.Descending
        });
    }

    // ---- 키보드 · 만들기

    /// <summary>Enter 는 더블클릭과 같다 — 표에 맡기면 다음 줄로 넘어간다.</summary>
    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _vm is not { SelectedGuest: not null } vm) return;

        vm.OpenConsoleCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>검색 칸에서 Enter·아래 화살표 — 첫 결과를 고르고 목록으로 옮겨 간다.</summary>
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Down) || GuestGrid.CollectionView.Cast<object>().FirstOrDefault() is not { } first) return;

        GuestGrid.SelectedItem = first;
        GuestGrid.Focus();
        e.Handled = true;
    }

    private void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        ShowCreateMenu(CreateButton);
    }

    /// <summary>등록된 클러스터 기능(VM·CT 마법사 등)을 메뉴로 보인다.</summary>
    private void ShowCreateMenu(Control target)
    {
        var menu = new MenuFlyout();
        foreach (var feature in _vm!.CreateEntries)
            menu.Items.Add(new MenuItem
            {
                Header = L.T(feature.LabelKey),
                Icon = new MenuIconExtension(feature.IconKey).ProvideValue(null!),
                Command = new AsyncRelayCommand(() => _vm.RunCreateAsync(feature))
            });
        menu.ShowAt(target);
    }
}
