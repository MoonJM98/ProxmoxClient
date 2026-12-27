using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>게스트 목록 — 표의 선택·정렬과 뷰모델을 잇는다.</summary>
public partial class GuestListPane : UserControl
{
    private const int PageRows = 10;
    private const double SearchMinWidth = 120;

    private readonly Action _fitColumns;
    private MainViewModel? _vm;
    /// <summary>뷰모델에 맞춰 표의 선택을 바꾸는 중 — 되돌아온 선택 알림은 무시한다.</summary>
    private bool _syncing;
    /// <summary>손가락이 닿아 있다(제목 줄은 마우스로 눌러도) — 표는 닿자마자 고르지만, 목록을 미는 것일 수 있어 뗄 때까지 기다린다.</summary>
    private bool _touching;
    /// <summary>표에서 고르는 중 — 다른 화면에서 온 게스트는 지킬 자리가 없다.</summary>
    private bool _picking;
    /// <summary>상세를 접어 두었다 — 접고 펼 때도 줄은 제자리에 남는다.</summary>
    private bool _collapsed;
    private bool _rowsChanged;

    public GuestListPane()
    {
        InitializeComponent();
        TapSelectButton.IsVisible = PlatformInfo.IsTouch;
        DataContextChanged += OnDataContextChanged;
        GuestGrid.SelectionChanged += (_, _) => PushSelection();
        GuestGrid.Sorting += (_, _) => Dispatcher.UIThread.Post(SaveSort); // 알림이 정렬보다 먼저 온다
        GuestGrid.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
        Tables.CopyOnKey(GuestGrid, row => Tables.RowText(GuestGrid.Columns.Where(c => c.IsVisible), row));
        GuestGrid.AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Tunnel);
        GuestGrid.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        GuestGrid.AddHandler(PointerReleasedEvent, (_, _) => EndTouch(), RoutingStrategies.Bubble, handledEventsToo: true);
        GuestGrid.PointerCaptureLost += (_, _) => EndTouch();
        GuestGrid.Tapped += OnTapped;
        SearchBox.KeyDown += OnSearchKeyDown;
        _fitColumns = Tables.KeepFitted(GuestGrid, ExtraColumns);
        Tables.StartAtTop(GuestGrid, nameof(MainViewModel.GuestQuery), nameof(MainViewModel.GuestFilter), nameof(MainViewModel.GroupingIndex));
        SizeChanged += (_, _) => FitHeader();
        TextScale.Watch(this, _ => FitHeader());
    }

    /// <summary>게스트를 모두 보이는 높이 — 찾거나 걸러 줄이 줄어도 그대로다.</summary>
    public double FullHeight
    {
        get
        {
            if (_vm is not { } vm) return 0;

            var groups = vm.Groups.By == GuestGrouping.None ? 0 : vm.Guests.Select(vm.Groups.Of).Distinct().Count();
            var row = (double)Application.Current!.FindResource("RowHeight")!;
            // 찾기 줄(한 줄 반, 단추가 아랫줄로 내려가면 한 줄 남짓 더)과 표의 제목 줄도 센다
            var head = Grid.GetRow(Tools) == 0 ? 2.5 : 3.8;
            return (vm.Guests.Count + groups) * (row + 1) + head * row; // 1 은 줄 사이의 선
        }
    }

    public bool IsSearching => SearchBox.IsFocused;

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

    /// <summary>묶은 목록의 제목 줄 — 그 밖의 자리면 null.</summary>
    private static GuestGroup? GroupAt(object? source)
    {
        return ((source as Visual)?.FindAncestorOfType<DataGridRowGroupHeader>(includeSelf: true)?.DataContext as DataGridCollectionViewGroup)?.Key as GuestGroup;
    }

    /// <summary>이름이 잘렸을 때만 풍선으로 — 다 보이는 이름의 풍선은 아랫줄을 가리기만 한다.</summary>
    private void OnNamePointerMoved(object? sender, PointerEventArgs e)
    {
        var name = (TextBlock)sender!;
        ToolTip.SetTip(name, name.TextLayout.TextLines.Any(line => line.HasCollapsed) ? name.Text : null);
    }

    private async void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.RowsArranged -= OnRowsArranged;
            _vm.VisibleGuests.CollectionChanged -= OnRowsChanged;
        }

        _vm = DataContext as MainViewModel;
        if (_vm is not { } vm) return;

        vm.PropertyChanged += OnVmPropertyChanged;
        vm.RowsArranged += OnRowsArranged;
        vm.VisibleGuests.CollectionChanged += OnRowsChanged;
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
                if (_vm.SelectedGuests.Count == 0) TapSelectButton.IsChecked = false;
                break;
            case nameof(MainViewModel.SelectedCountText): // IsMultiSelect 보다 뒤에 온다 — 어느 단추 줄이 보일지 정해진 뒤에 잰다
            case nameof(MainViewModel.GroupingIndex):
                FitHeader();
                break;
            case nameof(MainViewModel.IsDetailOpen):
                if (_picking || _collapsed != _vm!.IsDetailCollapsed || !_vm.IsDetailOpen) KeepRowsInPlace();
                _collapsed = _vm!.IsDetailCollapsed;
                // 상세가 열려 목록이 줄면 방금 고른 줄이 가려질 수 있다
                if (_vm!.SelectedGuest is { } guest)
                    Dispatcher.UIThread.Post(() => GuestGrid.ScrollIntoView(guest, null), DispatcherPriority.Background);
                break;
        }
    }

    /// <summary>상세가 목록의 위쪽을 밀거나 비켜 준 만큼 굴린다 — 누른 줄이 그 자리에 남는다.</summary>
    private void KeepRowsInPlace()
    {
        var top = Bounds.Y;
        Dispatcher.UIThread.Post(() =>
        {
            UpdateLayout();
            Tables.Scroll(GuestGrid, Bounds.Y - top);
        });
    }

    /// <summary>
    ///     좁은 화면에서는 한꺼번에 하는 단추가 필터 칩의 자리를 쓰고, 그 밖에는 개수를 뺀다. 그래도 넘치면(세운 태블릿, 큰 글자)
    ///     단추를 아랫줄로 내려 다시 다 보이고, 아랫줄에서도 넘치는 단추는 아이콘만 남긴다.
    /// </summary>
    private void FitHeader()
    {
        var bar = _vm?.IsMultiSelect == true ? BulkBar : Tools;
        FilterChips.IsVisible = bar == Tools || Bounds.Width >= TextScale.Of(1060);
        Button[] buttons = [ClearButton, ..BulkPower.Children.OfType<Button>().Reverse()];
        foreach (var button in buttons) Shorten(button, false);
        PlaceBelow(false);
        CountText.IsVisible = true;
        if (Fits()) return;

        CountText.IsVisible = false;
        if (Fits()) return;

        FilterChips.IsVisible = CountText.IsVisible = true;
        PlaceBelow(true);
        foreach (var button in buttons.TakeWhile(_ => WidthOf(bar) > Bounds.Width)) Shorten(button, true);

        bool Fits() => SearchMinWidth + WidthOf(FilterChips) + WidthOf(bar) <= Bounds.Width;

        static double WidthOf(Control control)
        {
            control.Measure(Size.Infinity);
            return control.DesiredSize.Width;
        }

        static void Shorten(Button button, bool on)
        {
            button.Classes.Set("short", on);
            // 단추 안이 바뀐 것은 다음 배치 때에야 바깥에 알려진다 — 바로 잴 수 있게 사이의 것도 다시 재게 한다
            foreach (var part in button.GetVisualDescendants().Concat(button.GetSelfAndVisualAncestors().TakeWhile(x => x is not Grid)))
                (part as Layoutable)?.InvalidateMeasure();
        }

        void PlaceBelow(bool below)
        {
            Grid.SetRow(bar, below ? 1 : 0);
            Grid.SetColumn(bar, below ? 0 : 3);
            Grid.SetColumnSpan(bar, below ? 4 : 1);
            bar.Margin = below ? new Thickness(0, 8, 0, 0) : new Thickness(14, 0, 0, 0);
        }
    }

    private ContextMenu Menu(string key)
    {
        return (ContextMenu)Resources[key]!;
    }

    // ---- 선택

    private void PushSelection()
    {
        if (_syncing || _touching) return;

        Pick(GuestGrid.SelectedItems.Cast<PveResource>().ToList(), GuestGrid.SelectedItem as PveResource);
    }

    private void Pick(IReadOnlyList<PveResource> guests, PveResource? guest)
    {
        _picking = true;
        _vm?.SelectGuests(guests, guest);
        _picking = false;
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

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        // 제목 줄을 누르면 표는 고른 줄을 푼다 — 손가락처럼 뗀 뒤에 되돌린다
        var onGroup = GroupAt(e.Source) is not null;
        _touching = e.Pointer.Type == PointerType.Touch || onGroup;
        if (onGroup) e.Handled = true; // 두 번 누르면 표가 스스로 접는 것을 막는다
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (!_touching || _vm is not { } vm) return;

        _touching = false;
        if (GroupAt(e.Source) is { } group)
        {
            vm.ToggleGroup(group);
            SyncSelection();
        }
        else if (TapSelectButton.IsChecked != true)
        {
            PushSelection();
        }
        else if (GuestAt(e.Source) is { } guest)
        {
            var picked = vm.SelectedGuests.Contains(guest)
                ? vm.SelectedGuests.Where(g => g != guest).ToList()
                : [..vm.SelectedGuests, guest];
            Pick(picked, picked.LastOrDefault());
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
        if (GuestAt(e.Source) is { } guest && !vm.SelectedGuests.Contains(guest)) Pick([guest], guest);
        SyncSelection();
        if (vm.SelectedGuest is null || GroupAt(e.Source) is not null) e.Handled = true; // 고른 게스트가 없으면 메뉴도 없다
        else _ = vm.CheckSnapshotAsync();
    }

    // ---- 정렬

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _rowsChanged = true;
    }

    private void OnRowsArranged()
    {
        _syncing = true;
        ApplyGroups();
        // 묶은 표는 비어 있던 묶음(접었던 것)에 들어온 줄을 그리지 않는다
        if (_rowsChanged && _vm!.Groups.By != GuestGrouping.None) GuestGrid.CollectionView.Refresh();
        else Tables.Resort(GuestGrid);
        _rowsChanged = false;
        _syncing = false;
        SyncSelection();
        _fitColumns();
    }

    /// <summary>표의 묶음을 뷰모델에 맞춘다 — 차례를 정해 주므로 접어서 줄이 없는 묶음도 제목은 남는다.</summary>
    private void ApplyGroups()
    {
        var view = (DataGridCollectionView)GuestGrid.CollectionView;
        var shown = _vm!.Groups.By == GuestGrouping.None ? [] : _vm.Groups.Shown;
        if (shown.SequenceEqual(view.GroupDescriptions.FirstOrDefault()?.GroupKeys ?? [])) return;

        using (view.DeferRefresh())
        {
            view.GroupDescriptions.Clear();
            if (shown.Count > 0) view.GroupDescriptions.Add(new Grouping(_vm.Groups));
        }
    }

    private sealed class Grouping : DataGridGroupDescription
    {
        private readonly GuestGroups _groups;

        public Grouping(GuestGroups groups)
        {
            _groups = groups;
            GroupKeys.AddRange(groups.Shown);
        }

        public override object GroupKeyFromItem(object item, int level, CultureInfo culture) => _groups.Of((PveResource)item);
    }

    /// <summary>풀 열은 풀을 쓰는 서버에서만 보인다.</summary>
    private string[][] ExtraColumns()
    {
        var usesPools = _vm?.UsesPools == true;
        if (!usesPools) GuestGrid.Columns.First(c => c.SortMemberPath == "Pool").IsVisible = false;
        return [["MemBytes"], ["Kind"], ["Node"], ["MaxDiskBytes"], ["UptimeSeconds"], usesPools ? ["Pool"] : [], ["NodeCpuPercent", "NodeMemPercent"]];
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
        if (e.KeyModifiers != KeyModifiers.None || _vm is not { } vm) return;

        if (e.Key == Key.Enter && vm.SelectedGuest is not null)
        {
            vm.OpenConsoleCommand.Execute(null);
            e.Handled = true;
        }
        else if (vm.Groups.By != GuestGrouping.None)
        {
            e.Handled = MoveSelection(e.Key);
        }
    }

    /// <summary>묶은 목록에서 표는 제목 줄에도 멈추고 그때 고른 줄을 푼다 — 제목 줄을 건너뛰고 게스트만 고른다.</summary>
    private bool MoveSelection(Key key)
    {
        var rows = GuestGrid.CollectionView.Cast<PveResource>().ToList();
        var at = GuestGrid.SelectedItem is PveResource selected ? rows.IndexOf(selected) : -1;
        int? to = key switch
        {
            Key.Up => at - 1,
            Key.Down => at + 1,
            Key.PageUp => at - PageRows,
            Key.PageDown => at + PageRows,
            Key.Home => 0,
            Key.End => rows.Count - 1,
            _ => null
        };
        if (to is null || rows.Count == 0) return false;

        var guest = rows[Math.Clamp(to.Value, 0, rows.Count - 1)];
        GuestGrid.SelectedItem = guest;
        GuestGrid.ScrollIntoView(guest, null);
        return true;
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
