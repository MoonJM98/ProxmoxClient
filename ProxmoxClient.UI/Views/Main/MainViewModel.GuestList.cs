using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>게스트 목록 — 검색·필터·템플릿 표시와 고른 줄(한 대는 상세, 여러 대는 한꺼번에 전원 동작).</summary>
public sealed partial class MainViewModel
{
    private bool _arranging;

    /// <summary>게스트 표의 줄(번호 순 — 열 정렬은 표가 한다). 선택·조회는 <see cref="Guests" /> 를 쓴다.</summary>
    public ObservableCollection<PveResource> VisibleGuests { get; } = [];

    /// <summary>목록의 줄을 다시 맞췄다 — 표가 정렬과 고른 줄을 되살린다.</summary>
    public event Action? RowsArranged;

    [ObservableProperty] public partial string GuestQuery { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll), nameof(IsFilterRunning), nameof(IsFilterStopped))]
    public partial GuestFilter GuestFilter { get; set; }

    public bool IsFilterAll
    {
        get => GuestFilter == GuestFilter.All;
        set { if (value) GuestFilter = GuestFilter.All; }
    }

    public bool IsFilterRunning
    {
        get => GuestFilter == GuestFilter.Running;
        set { if (value) GuestFilter = GuestFilter.Running; }
    }

    public bool IsFilterStopped
    {
        get => GuestFilter == GuestFilter.Stopped;
        set { if (value) GuestFilter = GuestFilter.Stopped; }
    }

    /// <summary>목록을 노드·풀·종류로 묶은 제목 줄들.</summary>
    public GuestGroups Groups { get; }

    /// <summary>묶기 고르기 칸의 순번 — <see cref="GuestGrouping" /> 의 차례와 같다.</summary>
    public int GroupingIndex
    {
        get => (int)Groups.By;
        set
        {
            if (value < 0 || value == GroupingIndex) return;

            Groups.Select((GuestGrouping)value);
            ArrangeVisibleGuests();
            OnPropertyChanged(); // 찾기·거르기처럼 줄을 맞춘 뒤에 알린다
        }
    }

    /// <summary>풀을 쓰는 서버에서만 풀 열을 보인다.</summary>
    public bool UsesPools => Guests.Any(g => g.Pool is not null);

    /// <summary>템플릿 표시 — 끄면 목록에서 템플릿을 숨긴다(설정에 저장).</summary>
    [ObservableProperty] public partial bool ShowTemplates { get; set; } = true;

    [ObservableProperty] public partial int VisibleGuestCount { get; private set; }

    /// <summary>"25개", 거르는 중이면 "3 / 25".</summary>
    [ObservableProperty] public partial string GuestCountText { get; private set; } = string.Empty;

    public bool IsGuestListFiltered => GuestFilter != GuestFilter.All || !string.IsNullOrWhiteSpace(GuestQuery);

    /// <summary>서버에 게스트가 없다(검색 결과가 없는 것과 다르다).</summary>
    public bool HasNoGuests => IsLoaded && Guests.Count == 0;

    public bool HasNoMatches => Guests.Count > 0 && VisibleGuestCount == 0;

    /// <summary>상세를 보이는 게스트 — 여러 대를 고르면 마지막에 누른 것.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGuest), nameof(NoSelectedGuest), nameof(IsDetailOpen))]
    public partial PveResource? SelectedGuest { get; set; }

    /// <summary>표에서 고른 줄 — 두 대 이상이면 한꺼번에 하는 단추가 나온다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMultiSelect), nameof(IsSingleSelect), nameof(SelectedCountText))]
    [NotifyCanExecuteChangedFor(nameof(BulkPowerCommand))]
    public partial IReadOnlyList<PveResource> SelectedGuests { get; private set; } = [];

    public bool IsMultiSelect => SelectedGuests.Count > 1;

    public bool IsSingleSelect => !IsMultiSelect;

    public string SelectedCountText => L.T("Main2_SelectedCount", SelectedGuests.Count);

    public bool HasSelectedGuest => SelectedGuest is not null;

    public bool NoSelectedGuest => SelectedGuest is null;

    /// <summary>표에서 줄을 골랐다. 검색·새로 고침이 줄을 빼며 생긴 변화는 무시한다 — 보던 상세가 닫히지 않게.</summary>
    public void SelectGuests(IReadOnlyList<PveResource> guests, PveResource? current)
    {
        if (_arranging) return;

        SelectedGuests = guests;
        SelectedGuest = current;
    }

    public void ToggleGroup(GuestGroup group)
    {
        Groups.Toggle(group);
        ArrangeVisibleGuests();
    }

    /// <summary>상세의 태그 — 그 태그의 게스트만 남긴다(검색 칸에 넣으므로 지우면 풀린다).</summary>
    [RelayCommand]
    private void FilterByTag(string tag)
    {
        GuestFilter = GuestFilter.All;
        GuestQuery = $"tag:{tag}";
    }

    [RelayCommand]
    private void ClearSelection()
    {
        SelectedGuest = null;
    }

    [RelayCommand]
    private void ClearGuestSearch()
    {
        GuestQuery = string.Empty;
        GuestFilter = GuestFilter.All;
    }

    partial void OnGuestQueryChanged(string value)
    {
        ArrangeVisibleGuests();
    }

    partial void OnGuestFilterChanged(GuestFilter value)
    {
        ArrangeVisibleGuests();
    }

    partial void OnShowTemplatesChanged(bool value)
    {
        ArrangeVisibleGuests();
        if (!value && SelectedGuest is { IsTemplate: true }) SelectedGuest = null; // 숨긴 행을 선택한 채 두지 않는다
        if (!_applyingSettings) _ = UpdateSettingsAsync(s => s with { ShowTemplates = value });
    }

    partial void OnSelectedGuestChanged(PveResource? value)
    {
        if (value is null) SelectedGuests = [];
        else if (!SelectedGuests.Contains(value)) SelectedGuests = VisibleGuests.Contains(value) ? [value] : [];

        GuestListStore.Remember(Session.Profile.Id, memory => memory with { Guest = value?.VmId });
        AttachGuest(value);
        RaiseGuestState();

        // 읽는 동안(또는 읽지 못하면) 앞 게스트의 그래프·메모가 남아 보이지 않게 비운다
        _guestGraphSignature = null;
        GuestUsage = null;
        GuestNote = string.Empty;
        _ = LoadGuestGraphAsync();
        _ = LoadGuestAddressesAsync();
        _ = LoadGuestNoteAsync();
    }

    /// <summary>템플릿 표시·필터·검색을 반영해 줄을 맞춘다. 객체는 그대로 두므로 선택·스크롤이 유지된다.</summary>
    private void ArrangeVisibleGuests()
    {
        var shown = Guests.Where(g => ShowTemplates || !g.IsTemplate).ToList();
        var matched = shown.Where(g => GuestSearch.Matches(g, GuestFilter) && GuestSearch.Matches(g, GuestQuery)).ToList();
        var visible = Groups.By == GuestGrouping.None ? matched
            : Groups.Arrange(matched, !string.IsNullOrWhiteSpace(GuestQuery)).SelectMany(g => g.Guests).ToList();
        _arranging = true;
        try
        {
            CollectionSync.Arrange(VisibleGuests, visible);
        }
        finally
        {
            _arranging = false;
        }

        VisibleGuestCount = matched.Count;
        GuestCountText = IsGuestListFiltered ? $"{matched.Count} / {shown.Count}" : L.T("Main2_Count", shown.Count);
        OnPropertyChanged(nameof(HasNoGuests));
        OnPropertyChanged(nameof(HasNoMatches));

        // 가려진 줄은 고른 줄에서 뺀다 — 보이지 않는 게스트에 한꺼번에 하는 동작이 가지 않게. 보던 상세는 그대로 둔다
        var picked = SelectedGuests.Where(visible.Contains).ToList();
        if (picked.Count == 0 && SelectedGuest is { } guest && visible.Contains(guest)) picked = [guest];
        if (!picked.SequenceEqual(SelectedGuests)) SelectedGuests = picked;
        RowsArranged?.Invoke();
    }
}
