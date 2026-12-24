namespace ProxmoxClient.Core.Profiles;

/// <summary>로그인 아이디 "이름@영역" — 이름에도 @ 가 들 수 있어(kim@example.com@corp-ad) 서버처럼 마지막 @ 에서 나눈다.</summary>
public static class UserId
{
    /// <summary>영역이 없으면 빈 글.</summary>
    public static (string Name, string Realm) Split(string userId)
    {
        var at = userId.LastIndexOf('@');
        return at >= 0 ? (userId[..at], userId[(at + 1)..]) : (userId, string.Empty);
    }

    /// <summary>적은 이름에 고른 영역을 붙인다. 영역까지 적었으면 그대로 둔다.</summary>
    /// <param name="realms">서버의 영역들 — 못 받았으면 null 이고, @ 뒤를 영역으로 본다.</param>
    /// <param name="stored">저장된 아이디 — 합쳐서 이것이 되면 영역을 적은 것이 아니다.</param>
    public static string Join(string name, string realm, IEnumerable<string>? realms, string stored)
    {
        var full = $"{name}@{realm}";
        var typed = Split(name).Realm;
        if (typed.Length == 0 || full == stored) return full;

        return realms?.Contains(typed) ?? true ? name : full;
    }
}
