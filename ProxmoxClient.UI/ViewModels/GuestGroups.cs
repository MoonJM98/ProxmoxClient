using CommunityToolkit.Mvvm.ComponentModel;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.ViewModels;

public enum GuestGrouping
{
    None,
    Node,
    Pool,
    Kind
}

/// <summary>묶은 목록의 제목 줄 — "pve1 · 실행 3 / 8". 누르면 그 묶음을 접거나 편다.</summary>
public sealed partial class GuestGroup(string key, string title) : ObservableObject
{
    /// <summary>접은 묶음을 저장하는 이름("Node/pve1").</summary>
    public string Key => key;

    public string Title => title;

    [ObservableProperty] public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty] public partial bool IsCollapsed { get; set; }
}

/// <summary>
///     게스트 목록을 노드·풀·종류로 묶는다 — PC 와 휴대폰이 함께 쓴다. 묶기와 접은 묶음은 서버마다 이 기기에 저장한다.
///     태그는 한 게스트에 여러 개라 묶지 않는다.
/// </summary>
public sealed class GuestGroups
{
    private readonly Guid _profile;
    private readonly HashSet<string> _collapsed;
    private readonly Dictionary<string, GuestGroup> _groups = []; // 새로 읽어도 같은 객체라 제목 줄이 그대로 남는다
    private bool _isSearching;

    public GuestGroups(Guid profile)
    {
        _profile = profile;
        var memory = GuestListStore.Load(profile);
        By = memory.Grouping;
        _collapsed = [.. memory.Collapsed];
    }

    public GuestGrouping By { get; private set; }

    /// <summary>지금 보이는 묶음(위에서부터). 묶지 않으면 비어 있다.</summary>
    public IReadOnlyList<GuestGroup> Shown { get; private set; } = [];

    public void Select(GuestGrouping by)
    {
        By = by;
        GuestListStore.Update(_profile, memory => memory with { Grouping = by });
    }

    public void Toggle(GuestGroup group)
    {
        if (_isSearching) return; // 찾는 동안은 모두 펴져 있다

        if (!_collapsed.Remove(group.Key)) _collapsed.Add(group.Key);
        GuestListStore.Update(_profile, memory => memory with { Collapsed = [.. _collapsed.Order(StringComparer.Ordinal)] });
    }

    /// <summary>묶음과 그 안에 보일 게스트(접었으면 없음). 찾는 동안은 접은 묶음도 펴서 찾은 것이 가려지지 않는다.</summary>
    public IReadOnlyList<(GuestGroup Group, IReadOnlyList<PveResource> Guests)> Arrange(IEnumerable<PveResource> guests, bool isSearching)
    {
        _isSearching = isSearching;
        var arranged = new List<(GuestGroup, IReadOnlyList<PveResource>)>();
        foreach (var members in guests.GroupBy(NameOf).OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var group = Get(members.Key);
            group.Summary = Summarize([.. members]);
            group.IsCollapsed = !isSearching && _collapsed.Contains(group.Key);
            arranged.Add((group, group.IsCollapsed ? [] : [.. members]));
        }

        Shown = [.. arranged.Select(a => a.Item1)];
        return arranged;
    }

    public GuestGroup Of(PveResource guest) => Get(NameOf(guest));

    /// <summary>묶는 이름 — 풀이 없는 게스트는 빈 글자(맨 아래로 간다).</summary>
    private string NameOf(PveResource guest) => By switch
    {
        GuestGrouping.Node => guest.Node,
        GuestGrouping.Pool => guest.Pool ?? string.Empty,
        _ => guest.Kind.Label()
    };

    private GuestGroup Get(string name)
    {
        var key = $"{By}/{name}";
        if (!_groups.TryGetValue(key, out var group))
            _groups[key] = group = new GuestGroup(key, name.Length > 0 ? name : L.T("Shell_NoPool"));
        return group;
    }

    /// <summary>"실행 3 / 8" — 켤 수 없는 템플릿과 상태를 모르는 게스트는 따로 센다.</summary>
    private static string Summarize(List<PveResource> guests)
    {
        var templates = guests.Count(g => g.IsTemplate);
        var running = templates < guests.Count
            ? L.T("Shell_GroupRunning", guests.Count(g => g.IsRunning), guests.Count - templates) + ClusterTotals.AndUnknown(guests)
            : null;
        var template = templates > 0 ? $"{L.T("MainWindow_43")} {templates}" : null;
        return string.Join(" · ", new[] { running, template }.Where(text => text is not null));
    }
}
