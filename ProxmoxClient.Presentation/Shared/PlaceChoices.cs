using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Hardware;

namespace ProxmoxClient.Presentation.Shared;

/// <summary>저장소·노드를 고르는 칸의 목록 — 고르기 전에 남은 공간과 사용률을 알 수 있게 이름 옆에 적는다.</summary>
internal static class PlaceChoices
{
    /// <summary>예: local-lvm (lvmthin) · 여유 120 GiB</summary>
    public static IReadOnlyList<(string Value, string Label)> Of(IEnumerable<StorageInfo> storages)
    {
        return storages.Select(s => (s.Id, WithFree($"{s.Id} ({s.Type})", s.FreeBytes))).ToList();
    }

    /// <summary>남은 공간을 모르면 이름만.</summary>
    public static string WithFree(string name, long freeBytes)
    {
        return freeBytes > 0 ? UiText.T("Guest2_StorageFree", name, TableFormats.BytesText(freeBytes)) : name;
    }

    /// <summary>켜진 노드만 — 예: pve2 · 메모리 63% · CPU 12%. 볼 권한이 없으면 이름만.</summary>
    public static List<(string Value, string Label)> OnlineNodes(IEnumerable<PveNode> nodes, string? except = null)
    {
        return nodes.Where(n => n.Node != except && string.Equals(n.Status, "online", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.Node, StringComparer.OrdinalIgnoreCase)
            .Select(n => (n.Node, n.MaxMemBytes > 0
                ? UiText.T("NodeChoice_Usage", n.Node, n.MemPercent.ToString("0"), n.CpuUsagePercent.ToString("0"))
                : n.Node))
            .ToList();
    }
}
