using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest.Hardware;

/// <summary>브리지 고르기 — "vmbr1 · 꺼짐 · 사무실망" 처럼 보이고 이름만 보낸다.</summary>
internal static class BridgeChoices
{
    private const int NoteLength = 40;

    public static async Task<IReadOnlyList<(string Value, string Label)>> LoadAsync(ProxmoxApiClient api, string node,
        CancellationToken ct = default)
    {
        return (await api.GetNodeBridgesAsync(node, ct)).Select(bridge => (bridge.Name, Label(bridge))).ToList();
    }

    internal static string Label(NodeBridge bridge)
    {
        var note = bridge.Comments.Trim().Split('\n')[0].TrimEnd();
        if (note.Length > NoteLength) note = note[..NoteLength] + "…";
        return string.Join(" · ", new[] { bridge.Name, bridge.IsActive ? "" : UiText.T("Tables_State_inactive"), note }.Where(part => part.Length > 0));
    }
}
