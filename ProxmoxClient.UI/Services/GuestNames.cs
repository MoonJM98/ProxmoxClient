using ProxmoxClient.Core.Models;

namespace ProxmoxClient.UI.Services;

/// <summary>게스트 번호 → 이름 — 작업 목록과 알림에서 번호 옆에 보인다. 게스트 목록을 읽을 때마다 바뀐다.</summary>
public static class GuestNames
{
    private static volatile IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();

    public static void Update(IEnumerable<PveResource> guests)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var guest in guests) names[guest.VmId.ToString()] = guest.Name;
        _names = names;
    }

    /// <summary>"100 web-01" — 이름을 모르는 번호나 게스트가 아닌 값은 그대로.</summary>
    public static string Label(string id)
    {
        return _names.TryGetValue(id, out var name) && name.Length > 0 ? $"{id} {name}" : id;
    }
}
