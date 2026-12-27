using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Hardware;

/// <summary>
///     VM·CT 의 모든 장치 — 줄마다 지금 값과 재시작 후 적용될 값(…/pending), 그 줄에 할 수 있는 작업.
///     추가 메뉴·편집 창·디스크 작업은 HardwareView.Menus.cs.
/// </summary>
public sealed partial class HardwareView : UserControl
{
    private readonly ServerSession _session;
    private readonly ProxmoxApiClient _api;
    private readonly PveResource _guest;
    private readonly bool _isCt;
    private readonly TableTab _table;
    private readonly IReadOnlyList<TableAction> _waitingActions;
    private Dictionary<string, HardwareRow> _rows = [];
    private HardwareContext? _ctx; // 읽기 전에는 없다

    public HardwareView(ServerSession session, PveResource guest)
    {
        _session = session;
        _api = session.Api;
        _guest = guest;
        _isCt = guest.Kind == ResourceKind.Lxc;
        _waitingActions = WaitingActions();
        IReadOnlyList<TableColumn> columns =
        [
            new() { Key = "header", HeaderKey = "MainWindow_40", Width = 220, Icon = row => row["_icon"] },
            new()
            {
                Key = "value", HeaderKey = "DeviceTable_Value", Width = 0, NoteKey = "after", IsStruck = row => row.ContainsKey("_gone"),
                MobileText = row => row["_brief"], MobileNoteKey = "_after"
            }
        ];
        Content = _table = new TableTab(LoadAsync, columns, string.Empty, Actions(),
            refreshEvery: GuestNavigator.RefreshEvery)
        {
            Banner = () => Task.FromResult(WaitingBanner()),
            CopyPart = ("Hw_CopyMac", row => row["_key"].StartsWith("net", StringComparison.Ordinal) ? HardwareRows.MacOf(_ctx!.Get(row["_key"])) : "")
        };
        GuestTasks.Watch(this, session.Tasks, guest, task =>
        {
            if (!task.IsRunning) _ = _table.RefreshAsync();
        });
    }

    /// <summary>목록을 띄우지 않고 [추가 › Cloud-Init 드라이브] 만 한다(Cloud-Init 화면). 취소하면 null.</summary>
    public static async Task<string?> AddCloudInitDriveAsync(ServerSession session, PveResource guest)
    {
        var view = new HardwareView(session, guest);
        await view.LoadAsync();
        var ctx = view._ctx!;
        return await DigestGuard.RunAsync(() => view.EditAsync(ctx, () => DiskEditors.CloudInitAsync(ctx)));
    }

    private HardwareRow Row(IReadOnlyDictionary<string, string> row) => _rows[row["_key"]];

    private async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> LoadAsync()
    {
        var config = await _api.GetGuestPendingAsync(_guest.Node, _guest.Kind, _guest.VmId);
        await GuestStatus.TryRefreshAsync(_api, _guest);
        _ctx = new HardwareContext(_api, _guest, config, _guest.IsPoweredOn);
        var rows = _isCt ? HardwareRows.BuildCt(config) : HardwareRows.Build(config);
        // 휴대폰의 첫 카드가 거의 볼 일 없는 아키텍처가 되지 않게
        if (!PlatformInfo.IsDesktop) rows = [.. rows.OrderBy(row => row.Item == HardwareItem.Arch)];
        _rows = rows.ToDictionary(row => row.Key, StringComparer.Ordinal);
        return rows.Select(row =>
        {
            var brief = HardwareBrief.Of(row, config.Current) ?? row.Display;
            var shown = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["_key"] = row.Key, ["_icon"] = IconOf(row.Item), ["header"] = row.Header, ["value"] = row.Display, ["_brief"] = brief
            };
            if (row.IsDeleted) (shown["_gone"], shown["after"]) = ("1", L.T("Gs_AfterRestart", L.T("Gs_Gone")));
            else if (row.PendingText.Length > 0)
            {
                shown["after"] = L.T("Gs_AfterRestart", row.PendingText);
                // 줄이면 지금과 같아지는 변경(CPU 종류 등)은 원문으로 알린다
                if (HardwareBrief.Of(row, config.Effective) is { } later && later != brief) shown["_after"] = L.T("Gs_AfterRestart", later);
            }
            else if (IsLocked(row)) shown["after"] = L.T("Gs_RootOnly");
            return shown;
        }).ToList();
    }

    /// <summary>이 계정으로는 서버가 고치거나 지우게 하지 않는 장치 — 마운트는 분리할 수 있다.</summary>
    private bool IsLocked(HardwareRow row) => !_api.IsRoot && HardwareRows.IsRootOnly(row.Item, _ctx!.Get(row.Key));

    private static string IconOf(HardwareItem item) => item switch
    {
        HardwareItem.Memory or HardwareItem.Swap when !PlatformInfo.IsDesktop => "IconMemory",
        HardwareItem.Processors or HardwareItem.Cores when !PlatformInfo.IsDesktop => "IconCpu",
        HardwareItem.Disk or HardwareItem.Unused or HardwareItem.Efi or HardwareItem.Tpm or HardwareItem.VmState
            or HardwareItem.RootFs or HardwareItem.MountPoint => "IconDatabase",
        HardwareItem.Cdrom or HardwareItem.CloudInit => "IconDisc",
        HardwareItem.Virtiofs => "IconFolder",
        HardwareItem.Network => "IconSwitch",
        HardwareItem.Usb => "IconUsb",
        HardwareItem.Pci or HardwareItem.Device => "IconBox",
        HardwareItem.Display => "IconMonitor",
        HardwareItem.Serial => "IconTerminal",
        _ => "IconSettings"
    };

    // ------------------------------------------------------------ 재부팅해야 적용되는 것

    private TableBanner? WaitingBanner()
    {
        var waiting = _rows.Values.Where(row => row.HasPending).Select(row => row.Header).ToList();
        return waiting.Count == 0 ? null : new TableBanner(L.T("Guest2_AfterReboot", string.Join(", ", waiting)), false, _waitingActions);
    }

    private List<TableAction> WaitingActions()
    {
        var actions = new List<TableAction>();
        if (_session.Permissions.CanPowerMgmt)
            actions.Add(new TableAction
            {
                LabelKey = "Guest2_RebootNow", IconKey = "IconRotate",
                Run = async (_, _) =>
                {
                    await GuestPower.RunAsync(_session, _guest, GuestPowerAction.Reboot);
                    return null; // 걸린 작업은 화면 위에 보이고, 끝나면 다시 읽는다
                }
            });
        actions.Add(new TableAction
        {
            LabelKey = "OptionsTab_Revert", IconKey = "IconUndo",
            Lacks = _ => _session.Permissions.LackingRevert(string.Join(", ",
                _rows.Values.Where(row => row.HasPending).Select(row => _session.Permissions.Lacking(row.Item)).OfType<string>().Distinct())),
            Run = async (_, _) =>
            {
                await RevertAsync(_rows.Values);
                return L.T("Guest2_Reverted");
            }
        });
        return actions;
    }

    /// <summary>대기 중인 변경을 버리고 지금 값으로.</summary>
    private Task RevertAsync(IEnumerable<HardwareRow> rows)
    {
        var keys = rows.SelectMany(row => row.Keys).Where(_ctx!.Config.PendingKeys.Contains).ToList();
        return _api.RevertGuestPendingAsync(_guest.Node, _guest.Kind, _guest.VmId, keys);
    }

    // ------------------------------------------------------------ 작업

    private IReadOnlyList<TableAction> Actions()
    {
        return
        [
            .. AddActions(),
            RowAction("Action_Edit", "IconPencil", row => row.HasEditor && !IsLocked(row), EditAsync) with
            {
                IsDefault = true, LabelFor = row => row["_key"].StartsWith("unused", StringComparison.Ordinal) ? "Gs_Attach" : null
            },
            // 디스크를 분리하면 미사용 디스크로 남는다
            RowAction("Hw_Detach", "IconUnlink", row => row is { IsUsedDisk: true, CanRemove: true },
                row => SendConfirmedAsync(Without(row), _guest.IsPoweredOn, L.T("DeviceTable_Detached"), L.T("Hw_Detach")))
                with { Confirm = row => L.T("Hw_DetachConfirm", Row(row!).Header) },
            .. DiskActionMenu(),
            RowAction("OptionsTab_Revert", "IconUndo", row => row.HasPending, async row =>
            {
                await RevertAsync([row]);
                return L.T("OptionsTab_Reverted", row.Header);
            }) with { Lacks = row => _session.Permissions.LackingRevert(Lacking(row)) },
            RowAction("Hw_Remove", "IconTrash", row => row is { IsUsedDisk: false, CanRemove: true } && !IsLocked(row), RemoveAsync)
        ];
    }

    private TableAction RowAction(string labelKey, string iconKey, Func<HardwareRow, bool> applies, Func<HardwareRow, Task<string?>> run)
    {
        return new TableAction
        {
            LabelKey = labelKey, IconKey = iconKey, NeedsSelection = true,
            // 다시 읽는 사이에는 고른 줄이 이미 없을 수 있다
            AppliesTo = row => _rows.TryGetValue(row["_key"], out var item) && applies(item),
            Lacks = Lacking, Run = (row, _) => run(Row(row!))
        };
    }

    /// <summary>고른 장치를 바꾸는 데 모자란 권한.</summary>
    private string? Lacking(IReadOnlyDictionary<string, string>? row) =>
        row is not null && _rows.TryGetValue(row["_key"], out var item) ? _session.Permissions.Lacking(item.Item) : null;

    private static Dictionary<string, string> Without(HardwareRow row) => new() { [row.Key] = string.Empty };

    /// <summary>미사용 디스크·최대 절전 상태는 지우면 되돌릴 수 없으므로 이름을 직접 입력해야 한다.</summary>
    private async Task<string?> RemoveAsync(HardwareRow row)
    {
        var destroys = row.Item is HardwareItem.Unused or HardwareItem.VmState;
        var asked = destroys
            ? await FormDialog.ShowAsync(L.T("Hw_DestroyConfirm", row.Key), [FormHelpers.TypeToConfirmField(expected: row.Key)],
                FormHelpers.TypedMatches(row.Key)) is not null
            : await Ask.ConfirmAsync(L.T("Hw_RemoveConfirm", row.Header), L.T("Hw_Remove"), destructive: true);
        if (!asked) return null;

        return await SendConfirmedAsync(Without(row), destroys || row.Item == HardwareItem.CloudInit && _guest.IsPoweredOn,
            L.T("Hw_Removed"), L.T("Hw_Remove"));
    }

    private async Task<string?> EditAsync(HardwareRow row)
    {
        var ctx = _ctx!;
        return (_isCt ? CtEditor(ctx, row) : VmEditor(ctx, row)) is { } open ? await EditAsync(ctx, open) : null;
    }

    /// <summary>편집 창을 띄우고 확인하면 바뀐 설정만 보낸다(대기 중 값 기준으로 같은 값은 뺀다).</summary>
    private async Task<string?> EditAsync(HardwareContext ctx, Func<Task<HardwareEdit>> open)
    {
        var edit = await PrepareAsync(open);
        string? upid = null;
        var done = L.T("GuestSettingsWindow_M04");
        // 설정 저장 요청을 알리면 서버가 모르는 설정 칸(예: 9.0 전의 allow-ksm)은 창이 뺀다
        var sent = await FormDialog.SubmitAsync(edit.Title, edit.Fields, async values =>
        {
            var changes = edit.Build(values)
                .Where(kv => ctx.Effective.GetValueOrDefault(kv.Key, "") != kv.Value)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            if (changes.Count == 0) return;

            upid = await SendAsync(ctx, changes, edit.Background);
            done = L.T("GuestSettingsWindow_M06");
        }, edit.Validate, _api.Guests.Feature(nameof(GuestsApi.SetConfigAsync)));
        return sent is null ? null : await FinishAsync(upid, done);
    }

    /// <summary>창에 필요한 목록(저장소·브리지 등)을 읽는 동안 상태 줄에 알린다.</summary>
    private async Task<T> PrepareAsync<T>(Func<Task<T>> load)
    {
        _table.Say(L.T("Hw_Loading"));
        try
        {
            return await load();
        }
        finally
        {
            _table.Say(null);
        }
    }

    // ------------------------------------------------------------ 보내기

    /// <summary>
    ///     설정 변경을 보낸다 — 빈 값은 delete 로. 디스크처럼 오래 걸릴 수 있는 것(background)은 웹 UI 처럼 POST …/config +
    ///     background_delay=5 로 보내고 생긴 작업 번호(UPID)를 돌려준다. 그 밖에는 null.
    /// </summary>
    private async Task<string?> SendAsync(HardwareContext ctx, IReadOnlyDictionary<string, string> changes, bool background)
    {
        // 창을 열 때 읽은 digest — 그 사이 다른 곳에서 설정이 바뀌었으면 서버가 거절한다(덮어쓰지 않음)
        var form = ctx.Config.AddDigest(FormHelpers.UpdateForm(changes));
        if (_isCt || !background)
        {
            await _api.UpdateGuestConfigAsync(_guest.Node, _guest.Kind, _guest.VmId, form);
            return null;
        }

        form["background_delay"] = "5";
        return await _api.Guests.UpdateConfigAsync(_guest, form);
    }

    /// <summary>이미 확인을 받은 변경을 보낸다.</summary>
    private async Task<string?> SendConfirmedAsync(IReadOnlyDictionary<string, string> changes, bool background, string done, string title)
    {
        using var flow = WriteConfirmation.Begin(title, confirmed: true);
        return await FinishAsync(await SendAsync(_ctx!, changes, background), done);
    }

    /// <summary>작업(UPID)이 생겼으면 끝날 때까지 기다린다.</summary>
    private async Task<string> FinishAsync(string? upid, string done)
    {
        if (upid is not null) await FormHelpers.RunTaskAsync(_api, Task.FromResult(upid), "Hw_TaskDone");
        return done;
    }
}
