using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;

namespace ProxmoxClient.Core.Models;

/// <summary>이전 전에 서버가 알려 주는 조건(GET .../migrate). VM 은 밑줄, CT 는 하이픈 이름으로 와서 둘 다 읽는다.</summary>
/// <param name="Obstacles">옮길 수 없는 노드와 까닭. 문제가 없는 노드는 넣지 않는다.</param>
/// <param name="LocalDisks">함께 옮길 로컬 디스크.</param>
/// <param name="LocalCds">로컬 CD/DVD — 빼지 않으면 어디로도 옮길 수 없다(Cloud-Init 드라이브는 다시 만들어지므로 뺀다).</param>
/// <param name="LocalResources">이 노드에만 있는 자원(PCI·USB 통과 등).</param>
/// <param name="OfflineResources">매핑돼 있지만 켜진 채로는 옮길 수 없는 자원.</param>
/// <param name="DependentResources">HA 규칙 때문에 함께 옮겨지는 자원("vm:101").</param>
/// <param name="CanKeepConnections">연결 추적 정보를 함께 보낼 수 있는 노드인가.</param>
public sealed partial record MigrationCheck(
    bool Running,
    IReadOnlyDictionary<string, NodeObstacles> Obstacles,
    IReadOnlyList<MigrationDisk> LocalDisks,
    IReadOnlyList<string> LocalCds,
    IReadOnlyList<string> LocalResources,
    IReadOnlyList<string> OfflineResources,
    IReadOnlyList<string> DependentResources,
    bool CanKeepConnections)
{
    /// <summary>사전 확인이 없는 서버 — 켜져 있는지만 안다.</summary>
    public static MigrationCheck Unknown(bool running)
    {
        return new MigrationCheck(running, new Dictionary<string, NodeObstacles>(), [], [], [], [], [], false);
    }

    internal static MigrationCheck Parse(JsonElement data)
    {
        // 매핑된 자원은 local_resources 에도 들어 있다. 자세한 정보(mapped-resource-info)는 새 서버만 준다
        var mapped = data.Fields("mapped-resource-info").ToDictionary(m => m.Name, m => m.Value.Flag("live-migration"));
        foreach (var name in Strings(data, "mapped-resources")) mapped.TryAdd(name, false);

        var disks = data.Items("local_disks").ToLookup(disk => disk.Flag("cdrom"));
        return new MigrationCheck(
            data.Flag("running"),
            data.Fields("not_allowed_nodes").Concat(data.Fields("not-allowed-nodes"))
                .Select(node => (node.Name, Why: NodeObstacles.Parse(node.Value))).Where(node => !node.Why.IsEmpty)
                .ToDictionary(node => node.Name, node => node.Why, StringComparer.Ordinal),
            disks[false].Select(disk => new MigrationDisk(disk.Text("volid"),
                long.TryParse(disk.Text("size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0,
                disk.Flag("is_unused"))).ToList(),
            disks[true].Select(disk => disk.Text("volid")).Where(volume => !CloudInit().IsMatch(volume)).ToList(),
            Strings(data, "local_resources").Where(name => !mapped.ContainsKey(name)).ToList(),
            mapped.Where(m => !m.Value).Select(m => m.Key).ToList(),
            Strings(data, "dependent-ha-resources"),
            data.Flag("has-dbus-vmstate"));
    }

    internal static List<string> Strings(JsonElement data, string name)
    {
        return data.Items(name).Select(ProxmoxApiClient.ToText).Where(text => text.Length > 0).ToList();
    }

    [GeneratedRegex(@"vm-\d+-cloudinit")]
    private static partial Regex CloudInit();
}

/// <summary>함께 옮길 디스크 — 크기를 모르면 0.</summary>
public sealed record MigrationDisk(string Volume, long Size, bool IsUnused)
{
    public string Storage => Volume.Split(':')[0];
}

/// <summary>한 노드로 옮길 수 없는 까닭들.</summary>
/// <param name="Storages">그 노드에 없는 저장소.</param>
/// <param name="Mappings">그 노드에 없는 매핑 자원.</param>
/// <param name="HaResources">HA 규칙이 막는 자원과 규칙 종류(node-affinity, resource-affinity).</param>
/// <param name="Identity">게스트 식별 정보를 지키지 못하는 버전과 필요한 버전.</param>
/// <param name="Others">모르는 까닭 — 서버가 준 이름과 값.</param>
public sealed record NodeObstacles(
    IReadOnlyList<string> Storages,
    IReadOnlyList<string> Mappings,
    IReadOnlyList<(string Id, string Cause)> HaResources,
    (string Version, string Required)? Identity,
    IReadOnlyList<(string Name, string Value)> Others)
{
    public bool IsEmpty => Storages.Count + Mappings.Count + HaResources.Count + Others.Count == 0 && Identity is null;

    internal static NodeObstacles Parse(JsonElement node)
    {
        var why = node.ValueKind == JsonValueKind.Object ? node.EnumerateObject().ToLookup(p => p.Name.Replace('_', '-'), p => p.Value) : null;
        if (why is null) return new NodeObstacles([], [], [], null, []);

        var identity = why["guest-identity-unsupported"].FirstOrDefault();
        return new NodeObstacles(
            why["unavailable-storages"].SelectMany(Texts).ToList(),
            why["unavailable-resources"].SelectMany(Texts).ToList(),
            why["blocking-ha-resources"].Where(list => list.ValueKind == JsonValueKind.Array).SelectMany(list => list.EnumerateArray())
                .Select(ha => (ha.Text("sid"), ha.Text("cause"))).ToList(),
            identity.ValueKind == JsonValueKind.Object ? (identity.Text("version"), identity.Text("required-version")) : null,
            why.Where(reason => !Known.Contains(reason.Key)).Select(reason => (reason.Key, ProxmoxApiClient.ToText(reason.First())))
                .Where(reason => reason.Item2 is not ("" or "{}")).ToList());
    }

    private static readonly string[] Known = ["unavailable-storages", "unavailable-resources", "blocking-ha-resources", "guest-identity-unsupported"];

    private static IEnumerable<string> Texts(JsonElement value)
    {
        return ProxmoxApiClient.ToText(value).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
