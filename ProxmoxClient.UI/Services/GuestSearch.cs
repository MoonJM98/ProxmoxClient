using ProxmoxClient.Core.Models;

namespace ProxmoxClient.UI.Services;

public enum GuestFilter
{
    All,
    Running,
    Stopped
}

/// <summary>게스트 목록 검색 조건 — PC 와 휴대폰이 함께 쓴다.</summary>
public static class GuestSearch
{
    /// <summary>공백으로 나눈 낱말이 모두 이름·번호·노드·태그·풀 가운데 어딘가에 있으면 맞다.</summary>
    public static bool Matches(PveResource guest, string? query)
    {
        return (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => Has(guest.Name, word) || Has(guest.VmId.ToString(), word) || Has(guest.Node, word)
                         || Has(guest.Pool, word) || guest.Tags.Any(tag => Has(tag, word)));
    }

    /// <summary>'중지됨'에는 템플릿과 일시 정지된 게스트를 섞지 않는다.</summary>
    public static bool Matches(PveResource guest, GuestFilter filter)
    {
        return filter switch
        {
            GuestFilter.Running => guest.IsRunning,
            GuestFilter.Stopped => guest.Status == "stopped" && !guest.IsTemplate,
            _ => true
        };
    }

    private static bool Has(string? text, string word)
    {
        return text?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true;
    }
}
