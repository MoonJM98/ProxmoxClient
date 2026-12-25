namespace ProxmoxClient.Core.Models;

/// <summary>사용자·토큰이 실제로 가진 권한 하나 — 그룹·역할·위 경로에서 이어받은 것까지 서버가 계산한 결과.</summary>
/// <param name="Propagates">아래 경로까지 미치는지. 아니면 이 경로에서만이다.</param>
public sealed record EffectivePermission(string Path, string Privilege, bool Propagates)
{
    /// <summary>GET /access/permissions 의 { 경로: { 권한: 1 | 0 } } — 경로·이름순.</summary>
    public static IReadOnlyList<EffectivePermission> Parse(IReadOnlyDictionary<string, string> paths)
    {
        return paths.OrderBy(path => path.Key, StringComparer.Ordinal)
            .SelectMany(path => PropertyString.Parse(PropertyString.FromJsonObject(path.Value)).Items
                .OrderBy(privilege => privilege.Key, StringComparer.Ordinal)
                .Select(privilege => new EffectivePermission(path.Key, privilege.Key, privilege.Value == "1")))
            .ToList();
    }
}
