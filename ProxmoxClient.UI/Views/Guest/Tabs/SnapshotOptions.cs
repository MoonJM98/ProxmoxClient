using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>새 스냅숏을 만들기 전에 알아 둘 것 — 메모리를 담을 수 있는지, 에이전트가 켜져 있는지.</summary>
internal sealed record SnapshotOptions(bool CanIncludeRam, bool HasAgent, long RamBytes)
{
    public static async Task<SnapshotOptions> LoadAsync(ProxmoxApiClient api, PveResource guest)
    {
        await GuestStatus.TryRefreshAsync(api, guest);
        var canIncludeRam = guest.Kind == ResourceKind.Qemu && guest.IsPoweredOn;
        var hasAgent = !canIncludeRam || await TrueUnless(async () => PropertyString
            .Parse((await api.GetGuestPendingAsync(guest.Node, guest.Kind, guest.VmId)).Current.GetValueOrDefault("agent", string.Empty), "enabled")
            .IsOn("enabled"));
        return new SnapshotOptions(canIncludeRam, hasAgent, guest.MaxMemBytes);
    }

    /// <summary>디스크와 장치가 스냅숏을 지원하는가.</summary>
    public static Task<bool> IsSupportedAsync(ProxmoxApiClient api, PveResource guest)
    {
        return TrueUnless(() => api.Guests.CanSnapshotAsync(guest));
    }

    /// <summary>입력 창에 둘 칸들.</summary>
    public IReadOnlyList<FormField> Fields(string name)
    {
        var fields = new List<FormField>
        {
            new() { Key = "name", LabelKey = "MainWindow_40", Required = true, Initial = name,
                Check = text => GuestInputChecks.IsSnapshotName(text) ? null : Loc.T("Snapshot_NameInvalid") },
            new() { Key = "description", LabelKey = "FirewallWindow_13" }
        };
        if (CanIncludeRam)
            fields.Add(new FormField { Key = "ram", LabelKey = "SnapshotDialog_09", Kind = FormFieldKind.Bool, Initial = "1",
                Hint = Loc.T("Gs_SnapshotRam", Format.Bytes(RamBytes)) });
        if (CanIncludeRam && !HasAgent) // 켜진 채 메모리를 빼면 파일을 맞춰 줄 것이 없다
            fields.Add(new FormField { Key = "_files", LabelKey = "Gs_SnapshotFiles", Kind = FormFieldKind.Notice,
                Hint = Loc.T("Gs_SnapshotFilesHint"), VisibleWhen = values => values["ram"] == "0" });
        return fields;
    }

    /// <summary>못 읽었다고 막지 않는다 — 찍을 수 없으면 서버가 까닭을 답한다.</summary>
    private static async Task<bool> TrueUnless(Func<Task<bool>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[스냅숏] 확인 실패: {ex.Message}");
            return true;
        }
    }
}
