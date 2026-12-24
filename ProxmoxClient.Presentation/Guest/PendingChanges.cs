using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Guest.Tabs;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>재부팅해야 적용되는 변경의 이름 — 하드웨어·옵션·Cloud-Init 화면에 보이는 그대로. 거기 없는 것은 설정 키.</summary>
internal static class PendingChanges
{
    public static IReadOnlyList<string> Names(GuestPendingConfig config, ResourceKind kind)
    {
        var isCt = kind == ResourceKind.Lxc;
        var shown = (isCt ? HardwareRows.BuildCt(config) : HardwareRows.Build(config)).Select(row => (Name: row.Header, row.Keys))
            .Concat(GuestOptions.For(kind).Concat(isCt ? GuestOptions.CtDns : CloudInitOptions.All)
                .Select(option => (Name: option.Label, Keys: option.KeysForPending)))
            .ToList();
        return
        [
            .. shown.Where(line => config.HasPending(line.Keys)).Select(line => line.Name),
            .. config.PendingKeys.Except(shown.SelectMany(line => line.Keys))
        ];
    }
}
