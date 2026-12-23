using System.Text.Json;

namespace ProxmoxClient.Core.Models;

/// <summary>Ceph 상태(ceph status) 가운데 화면에 보일 것.</summary>
/// <param name="Health">HEALTH_OK · HEALTH_WARN · HEALTH_ERR.</param>
/// <param name="Warnings">경고 문장 — 알림을 끈(muted) 것은 뺀다.</param>
public sealed record CephStatus(string Health, IReadOnlyList<string> Warnings, int Osds, int OsdsUp, int OsdsIn,
    long UsedBytes, long TotalBytes)
{
    public static CephStatus Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var warnings = Find(root, "health", "checks") is { ValueKind: JsonValueKind.Object } checks
            ? checks.EnumerateObject()
                .Where(check => Find(check.Value, "muted") is not { ValueKind: JsonValueKind.True })
                .Select(check => Find(check.Value, "summary", "message")?.GetString() ?? check.Name).ToList()
            : [];
        return new CephStatus(Find(root, "health", "status")?.GetString() ?? string.Empty, warnings,
            (int)Number("osdmap", "num_osds"), (int)Number("osdmap", "num_up_osds"), (int)Number("osdmap", "num_in_osds"),
            Number("pgmap", "bytes_used"), Number("pgmap", "bytes_total"));

        long Number(params string[] path)
        {
            return Find(root, path) is { ValueKind: JsonValueKind.Number } value ? value.GetInt64() : 0;
        }
    }

    private static JsonElement? Find(JsonElement element, params string[] path)
    {
        foreach (var name in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
                return null;
        return element;
    }
}
