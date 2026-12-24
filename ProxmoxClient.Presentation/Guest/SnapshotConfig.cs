using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using Config = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>스냅숏을 만들 때의 게스트 설정 — 하드웨어·옵션 화면과 같은 이름으로 보이고, 지금과 다른 줄에는 지금 값을 덧붙인다.</summary>
internal static class SnapshotConfig
{
    /// <summary>게스트의 설정이 아니라 서버가 적어 둔 것.</summary>
    private static readonly string[] Records =
        ["digest", "lock", "parent", "snaptime", "snapstate", "description", "vmstate", "runningmachine", "runningcpu", "running-nets-host-mtu"];

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "name", HeaderKey = "MainWindow_40", Width = 200, Mobile = MobileColumn.Title },
        new() { Key = "then", HeaderKey = "Gs_SnapshotThen", Width = 0, NoteKey = "now", Mobile = MobileColumn.Summary }
    ];

    public static TableSpec View(ProxmoxApiClient api, PveResource guest, string snapshot) => new(async () =>
    {
        var then = api.GetSnapshotConfigAsync(guest.Node, guest.Kind, guest.VmId, snapshot);
        var now = api.GetGuestConfigAsync(guest.Node, guest.Kind, guest.VmId);
        return Rows(await then, await now, guest.Kind);
    }, Columns, "Gs_SnapshotConfigHint");

    /// <summary>지금과 다른 줄이 먼저다.</summary>
    internal static IReadOnlyList<Config> Rows(Config then, Config now, ResourceKind kind)
    {
        var config = GuestPendingConfig.Between(Settings(then), Settings(now));
        var hardware = kind == ResourceKind.Lxc ? HardwareRows.BuildCt(config) : HardwareRows.Build(config);
        var options = GuestOptions.For(kind).Concat(kind == ResourceKind.Lxc ? GuestOptions.CtDns : CloudInitOptions.All)
            .Where(option => option.KeysForPending.Any(IsSet)).Select(option => new OptionRow(option, config)).ToList();
        var named = hardware.SelectMany(row => row.Keys).Concat(options.SelectMany(row => row.Option.KeysForPending)).ToHashSet();
        return hardware.Select(row => Row(row.Header, row.Display, row.PendingText, row.HasPending, row.IsDeleted))
            .Concat(options.Select(row => Row(row.Label, row.Display, row.PendingText, row.HasPending, row.IsDeleted)))
            .Concat(config.Current.Keys.Union(config.Effective.Keys).Where(key => !named.Contains(key)).Order(StringComparer.Ordinal)
                .Select(key => Row(key, config.Current.GetValueOrDefault(key, ""), config.Effective.GetValueOrDefault(key, ""),
                    config.PendingKeys.Contains(key), config.DeletedKeys.Contains(key))))
            .OrderBy(row => row["now"].Length == 0).ToList();

        bool IsSet(string key) => config.Current.ContainsKey(key) || config.Effective.ContainsKey(key);
    }

    /// <summary>비밀번호는 스냅숏에만 해시로 온다 — 견줄 수 없으니 있다는 것만 남긴다.</summary>
    private static Dictionary<string, string> Settings(Config config) => config.Where(setting => !Records.Contains(setting.Key))
        .ToDictionary(setting => setting.Key, setting => setting.Key == "cipassword" ? "**********" : setting.Value);

    private static Config Row(string name, string then, string now, bool isChanged, bool isGone) => new Dictionary<string, string>
    {
        ["name"] = name,
        ["then"] = then.Length > 0 ? then : UiText.T("Common_None"),
        ["now"] = !isChanged ? string.Empty
            : isGone ? UiText.T("Gs_SnapshotNow", UiText.T("Common_None"))
            : now.Length > 0 ? UiText.T("Gs_SnapshotNow", now)
            : string.Empty
    };
}
