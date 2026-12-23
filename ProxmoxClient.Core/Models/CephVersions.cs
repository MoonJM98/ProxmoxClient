using System.Text.Json;

namespace ProxmoxClient.Core.Models;

/// <summary>OSD 가 도는 버전과 노드에 설치된 Ceph 버전을 견준다(cluster/ceph/metadata).</summary>
public static class CephVersions
{
    /// <summary>OSD 마다 있는 노드와, 설치된 것과 다른 버전으로 도는지(업그레이드 뒤 아직 재시작하지 않음). 설치된 버전을 모르면 null.</summary>
    public static IReadOnlyList<(string Host, bool? IsOutdated)> Osds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("osd", out var osds) || osds.ValueKind != JsonValueKind.Array) return [];

        return [.. osds.EnumerateArray().Select(osd =>
        {
            var host = Text(osd, "hostname").Split('.')[0]; // 도메인까지 붙여 주는 서버가 있다
            var installed = Text(root, "node", host, "version", "str");
            return (host, installed.Length == 0 ? (bool?)null : Text(osd, "ceph_version_short") != installed);
        })];
    }

    private static string Text(JsonElement element, params string[] path)
    {
        foreach (var name in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
                return string.Empty;
        return element.ToString();
    }
}
