using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>게스트 탭 — 검색·필터·정렬과 줄에서 바로 하는 작업.</summary>
public sealed partial class ClusterViewModel
{
    private readonly List<PveResource> _allGuests = [];

    /// <summary>검색·필터에 맞는 게스트.</summary>
    public ObservableCollection<PveResource> Guests { get; } = [];

    /// <summary>화면의 줄 — 게스트와, 묶었으면 그 제목(<see cref="GuestGroup" />).</summary>
    public ObservableCollection<object> GuestRows { get; } = [];

    private readonly GuestGroups _groups;

    public GuestGrouping Grouping
    {
        get => _groups.By;
        set
        {
            _groups.Select(value);
            ApplyFilter();
            OnPropertyChanged();
        }
    }

    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterAll), nameof(FilterRunning), nameof(FilterStopped))]
    public partial GuestFilter Filter { get; set; }

    public bool FilterAll
    {
        get => Filter == GuestFilter.All;
        set
        {
            if (value) Filter = GuestFilter.All;
        }
    }

    public bool FilterRunning
    {
        get => Filter == GuestFilter.Running;
        set
        {
            if (value) Filter = GuestFilter.Running;
        }
    }

    public bool FilterStopped
    {
        get => Filter == GuestFilter.Stopped;
        set
        {
            if (value) Filter = GuestFilter.Stopped;
        }
    }

    /// <summary>정렬과 종류·노드·풀·태그 필터(시트에서 고른다).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterChips), nameof(HasFilterChips))]
    public partial GuestListOptions Options { get; set; } = new();

    public IReadOnlyList<FilterChip> FilterChips => Options.Chips();

    public bool HasFilterChips => !Options.IsDefault;

    /// <summary>시트에서 고를 수 있는 노드·풀·태그 — 지금 있는 것만.</summary>
    public IReadOnlyList<string> GuestNodes => [.. _allGuests.Select(g => g.Node).Distinct().Order(StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyList<string> GuestPools => [.. _allGuests.Select(g => g.Pool).OfType<string>().Distinct().Order(StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyList<string> GuestTags => [.. _allGuests.SelectMany(g => g.Tags).Distinct().Order(StringComparer.OrdinalIgnoreCase)];

    [ObservableProperty] public partial string GuestSummary { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool IsGuestListEmpty { get; private set; }

    /// <summary>게스트는 있는데 검색·필터에 맞는 것이 없다 — 한 번에 푸는 단추를 보인다.</summary>
    [ObservableProperty] public partial bool IsFilteredEmpty { get; private set; }

    partial void OnSearchTextChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnFilterChanged(GuestFilter value)
    {
        ApplyFilter();
    }

    partial void OnOptionsChanged(GuestListOptions value)
    {
        GuestListStore.Update(Session.Profile.Id, memory => memory with { Sort = value.Sort });
        ApplyFilter();
    }

    private void ApplyGuests(IEnumerable<PveResource> incoming)
    {
        var byId = _allGuests.ToDictionary(g => g.Id, StringComparer.Ordinal);
        IReadOnlyList<int>? favorites = null; // 새로 나타난 게스트가 있을 때만 읽는다
        _allGuests.Clear();
        foreach (var guest in incoming.OrderBy(g => g.VmId))
            if (byId.TryGetValue(guest.Id, out var current))
            {
                current.CopyFrom(guest);
                _allGuests.Add(current);
            }
            else
            {
                favorites ??= GuestListStore.Load(Session.Profile.Id).Favorites;
                guest.IsFavorite = favorites.Contains(guest.VmId);
                _allGuests.Add(guest);
            }

        GuestNames.Update(_allGuests);
        ApplyFilter();
        // 템플릿은 켤 수 없어 세지 않는다
        GuestSummary = L.T("Cluster_GuestSummary", _allGuests.Count(g => g.IsRunning), _allGuests.Count(g => !g.IsTemplate))
            + ClusterTotals.AndUnknown(_allGuests);
    }

    /// <summary>목록에 있는 같은 게스트. 막 만들어 아직 없으면 넣는다 — 다음 새로 고침이 그 객체를 이어 쓴다.</summary>
    internal PveResource Listed(PveResource guest)
    {
        if (_allGuests.Find(g => g.Id == guest.Id) is { } listed) return listed;

        _allGuests.Add(guest);
        return guest;
    }

    private void ApplyFilter()
    {
        var shown = Options.Apply(_allGuests.Where(g => GuestSearch.Matches(g, Filter) && GuestSearch.Matches(g, SearchText))).ToList();
        CollectionSync.Arrange(Guests, shown);
        CollectionSync.Arrange(GuestRows, _groups.By == GuestGrouping.None ? shown
            : [.. _groups.Arrange(shown, !string.IsNullOrWhiteSpace(SearchText)).SelectMany(g => g.Guests.Prepend<object>(g.Group))]);
        IsGuestListEmpty = IsLoaded && _allGuests.Count == 0;
        IsFilteredEmpty = shown.Count == 0 && _allGuests.Count > 0;
    }

    /// <summary>묶음의 제목 — 접거나 편다.</summary>
    [RelayCommand]
    private void ToggleGroup(GuestGroup group)
    {
        _groups.Toggle(group);
        ApplyFilter();
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
    }

    [RelayCommand]
    private Task ShowFilter()
    {
        return AppServices.Dialogs.ShowSheetAsync(new GuestFilterSheet(this));
    }

    /// <summary>태블릿에는 필터 시트가 없다 — 고른 종류·노드·풀·태그를 검색어로 옮긴다(<see cref="GuestSearch" />).</summary>
    private string QueryWithOptions()
    {
        string?[] words =
        [
            SearchText.Trim(), Options.Kind is { } kind ? $"kind:{kind.Label()}" : null, Options.Node is { } node ? $"node:{node}" : null,
            Options.Pool is { } pool ? $"pool:{pool}" : null, Options.Tag is { } tag ? $"tag:{tag}" : null
        ];
        return string.Join(' ', words.Where(word => !string.IsNullOrEmpty(word)));
    }

    [RelayCommand]
    private void RemoveFilter(FilterChip chip)
    {
        Options = chip.Without;
    }

    [RelayCommand]
    private void ClearFilters()
    {
        SearchText = string.Empty;
        Filter = GuestFilter.All;
        Options = new GuestListOptions { Sort = Options.Sort };
    }

    [RelayCommand]
    private Task OpenGuest(PveResource guest)
    {
        return AppServices.Navigator.PushAsync(new GuestDetailViewModel(Session, guest));
    }

    [RelayCommand(AllowConcurrentExecutions = true)] // 한 게스트의 작업이 끝나기 전에도 다른 게스트의 메뉴를 열 수 있게
    private async Task ShowGuestMenu(PveResource guest)
    {
        await GuestTasks.ShowMenuAsync(Session, guest);
        ApplyFilter(); // 즐겨찾기를 바꿨으면 자리가 달라진다
    }
}
