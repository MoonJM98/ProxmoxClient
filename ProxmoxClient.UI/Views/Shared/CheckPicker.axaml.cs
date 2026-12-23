using Avalonia.Controls;
using Avalonia.Input;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>여러 개 고르기 — 게스트처럼 많은 것에서 찾아 한꺼번에 고르고 푼다.</summary>
public partial class CheckPicker : UserControl
{
    private readonly IReadOnlyList<PickItem> _items;
    private List<PickItem> _shown = [];
    private GuestFilter _filter = GuestFilter.All;
    private bool _several;

    public CheckPicker() : this([], false)
    {
    }

    public CheckPicker(IReadOnlyList<PickItem> items, bool guests)
    {
        InitializeComponent();
        _items = items;
        Search.PlaceholderText = L.T(guests ? "Picker_SearchGuests" : "Picker_Search");
        Filters.IsVisible = guests;
        Search.TextChanged += (_, _) => Filter();
        Search.KeyDown += (_, e) => e.Handled |= e.Key == Key.Enter; // 찾던 중에 창을 보내지 않게
        foreach (var (chip, filter) in new[]
                     { (FilterAll, GuestFilter.All), (FilterRunning, GuestFilter.Running), (FilterStopped, GuestFilter.Stopped) })
            chip.IsCheckedChanged += (_, _) =>
            {
                if (chip.IsChecked != true) return;

                _filter = filter;
                Filter();
            };
        All.Click += (_, _) => CheckShown(true);
        None.Click += (_, _) => CheckAll(_items, false);
        foreach (var item in items) item.PropertyChanged += (_, _) => OnChecked();
        Filter();
    }

    /// <summary>고른 값들 — 쉼표로 잇는다.</summary>
    public string Value => string.Join(",", _items.Where(i => i.IsChecked).Select(i => i.Value).Order(ByNumber));

    public event Action? Changed;

    /// <summary>번호는 번호 순, 나머지는 글자 순.</summary>
    private static readonly Comparer<string> ByNumber = Comparer<string>.Create((a, b) =>
        int.TryParse(a, out var x) && int.TryParse(b, out var y) ? x.CompareTo(y) : string.CompareOrdinal(a, b));

    private void Filter()
    {
        _shown = _items.Where(i => i.Matches(Search.Text, _filter)).ToList();
        List.ItemsSource = _shown;
        Empty.IsVisible = _shown.Count == 0;
        ShowCount();
    }

    private void CheckShown(bool isChecked)
    {
        CheckAll(_shown, isChecked);
    }

    private void CheckAll(IReadOnlyList<PickItem> items, bool isChecked)
    {
        _several = true; // 알림은 한 번만
        foreach (var item in items) item.IsChecked = isChecked;
        _several = false;
        OnChecked();
    }

    private void OnChecked()
    {
        if (_several) return;

        ShowCount();
        Changed?.Invoke();
    }

    private void ShowCount()
    {
        var picked = _items.Count(i => i.IsChecked);
        var hidden = picked - _shown.Count(i => i.IsChecked);
        Count.Text = hidden > 0 ? L.T("Picker_CountHidden", picked, _items.Count, hidden) : L.T("Picker_Count", picked, _items.Count);
        All.IsEnabled = _shown.Exists(i => !i.IsChecked);
        None.IsEnabled = picked > 0;
    }
}
