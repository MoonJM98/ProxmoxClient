using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary><see cref="CheckPicker" /> 의 한 줄 — 게스트면 상태 점과 노드·태그가 함께 보인다.</summary>
public sealed partial class PickItem(string value, string title, PveResource? guest) : ObservableObject
{
    public string Value { get; } = value;

    public string Title { get; } = title;

    public string? Detail { get; } = guest is null ? null : string.Join(" · ", new[] { guest.Node, guest.Pool }.Concat(guest.Tags).Where(t => !string.IsNullOrEmpty(t)));

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    public bool IsGuest => guest is not null;

    public IBrush? Dot { get; } = guest is null ? null : Conv.StatusToBrush(guest.Status);

    [ObservableProperty] public partial bool IsChecked { get; set; }

    public bool Matches(string? query, GuestFilter filter)
    {
        return guest is not null
            ? GuestSearch.Matches(guest, query) && GuestSearch.Matches(guest, filter)
            : (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => Title.Contains(word, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>고를 것들 — 이미 고른 것을 앞에 둔다(긴 목록에서 찾지 않게).</summary>
    public static IReadOnlyList<PickItem> From(IReadOnlyList<(string Value, string Label)> choices,
        IReadOnlyList<PveResource>? guests, IReadOnlySet<string> selected)
    {
        return choices.Select(c =>
            {
                var guest = guests?.FirstOrDefault(g => g.VmId.ToString() == c.Value);
                var title = guest is null ? L.T(c.Label) : $"{guest.VmId}  {guest.Name}";
                return new PickItem(c.Value, title, guest) { IsChecked = selected.Contains(c.Value) };
            })
            .OrderByDescending(item => item.IsChecked).ToList();
    }
}
