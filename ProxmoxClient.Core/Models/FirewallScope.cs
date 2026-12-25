namespace ProxmoxClient.Core.Models;

/// <summary>방화벽이 걸리는 곳의 종류.</summary>
public enum FirewallLevel
{
    Datacenter,
    SecurityGroup,
    Node,
    Guest,
    Vnet
}

/// <summary>
///     방화벽이 걸리는 범위 — 데이터센터·노드·게스트마다 같은 규칙/옵션 API 가 경로만 달리해 존재한다.
/// </summary>
public sealed class FirewallScope
{
    private readonly Func<string> _basePath;
    private readonly string? _rulesPath;

    private FirewallScope(FirewallLevel level, string name, Func<string> basePath, string? rulesPath = null)
    {
        Level = level;
        Name = name;
        _basePath = basePath;
        _rulesPath = rulesPath;
    }

    public FirewallLevel Level { get; }

    /// <summary>노드·VNet·보안 그룹의 이름이나 게스트 번호(데이터센터는 비어 있다).</summary>
    public string Name { get; }

    /// <summary>".../firewall" 까지의 API 상대 경로(이미 이스케이프됨).</summary>
    public string BasePath => _basePath();

    /// <summary>규칙 목록 경로 — 보통 {BasePath}/rules, 보안 그룹은 그룹 경로 자체.</summary>
    public string RulesPath => _rulesPath ?? $"{BasePath}/rules";

    /// <summary>사용 여부 등 옵션이 있는지 — 보안 그룹에는 없다.</summary>
    public bool HasOptions => Level != FirewallLevel.SecurityGroup;

    /// <summary>규칙에 보안 그룹을 넣을 수 있는지 — 그룹 안에는 다른 그룹을 넣을 수 없다.</summary>
    public bool TakesGroups => Level != FirewallLevel.SecurityGroup;

    /// <summary>규칙에 인터페이스를 정할 수 있는지 — 여러 곳이 함께 쓰는 그룹과 VNet 에는 정할 인터페이스가 없다.</summary>
    public bool HasInterfaces => Level is not (FirewallLevel.SecurityGroup or FirewallLevel.Vnet);

    /// <summary>SDN VNet 방화벽인지 — 지나가는(forward) 트래픽 규칙만 있다.</summary>
    public bool IsVnet => Level == FirewallLevel.Vnet;

    /// <summary>사용 여부를 정하지 않았을 때 서버가 쓰는 값 — 노드만 켜짐이다.</summary>
    public bool EnabledByDefault => Level == FirewallLevel.Node;

    /// <summary>읽은 옵션으로 본 사용 여부. 서버는 정한 값만 돌려준다.</summary>
    public bool IsEnabled(IReadOnlyDictionary<string, string> options)
    {
        // 데이터센터의 값은 참/거짓이 아니라 0 이상의 수다
        return options.TryGetValue("enable", out var value) ? value != "0" : EnabledByDefault;
    }

    public static FirewallScope Cluster { get; } = new(FirewallLevel.Datacenter, string.Empty, () => "cluster/firewall");

    /// <summary>데이터센터 보안 그룹 — 여러 게스트가 함께 쓰는 규칙 묶음.</summary>
    public static FirewallScope ForSecurityGroup(string group)
    {
        return new FirewallScope(FirewallLevel.SecurityGroup, group, () => "cluster/firewall",
            $"cluster/firewall/groups/{Uri.EscapeDataString(group)}");
    }

    /// <summary>SDN VNet 방화벽(8.3+) — 규칙과 옵션(전달 정책·로그)만 있다. 별칭·IP 집합은 데이터센터 것을 쓴다.</summary>
    public static FirewallScope ForVnet(string vnet)
    {
        return new FirewallScope(FirewallLevel.Vnet, vnet, () => $"cluster/sdn/vnets/{Uri.EscapeDataString(vnet)}/firewall");
    }

    public static FirewallScope ForNode(string node)
    {
        return new FirewallScope(FirewallLevel.Node, node, () => $"nodes/{Uri.EscapeDataString(node)}/firewall");
    }

    /// <summary>게스트 — 화면을 연 채 다른 노드로 옮겨도 맞도록 노드를 그때그때 읽는다.</summary>
    public static FirewallScope ForGuest(PveResource guest)
    {
        return new FirewallScope(FirewallLevel.Guest, $"{guest.VmId}",
            () => $"nodes/{Uri.EscapeDataString(guest.Node)}/{guest.Kind.ApiSegment()}/{guest.VmId}/firewall");
    }
}
