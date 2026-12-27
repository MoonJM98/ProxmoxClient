using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Files;
using ProxmoxClient.UI.Views.Guest.Hardware;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest;

/// <summary>
///     게스트(VM/CT) 탐색 화면을 만든다 — 권한에 맞는 탭만 골라 공통 셸(<see cref="NavWindow" />)에 넘긴다.
///     WPF GuestNavigator 와 같은 탭·이름·아이콘·순서.
/// </summary>
public static class GuestNavigator
{
    /// <summary>보이는 화면을 저절로 다시 읽는 간격 — 다른 곳에서 바꾼 것과, 재부팅해 적용된 것이 보이게.</summary>
    internal static TimeSpan RefreshEvery => TimeSpan.FromSeconds(PlatformInfo.IsDesktop ? 5 : 10);

    public static NavWindow Create(ServerSession session, PveResource guest, string? initialTabId = null)
    {
        var window = new NavWindow(Loc.T("GuestWindow_Title", guest.VmId, guest.Name), Tabs(session, guest), initialTabId, guest.Kind.ApiSegment())
        {
            HeaderContent = new GuestHeader(session, guest), Session = session,
            FooterContent = new GuestTaskRow(session, guest) { Margin = new Avalonia.Thickness(12, 8, 12, 0) },
            Targets = new NavTargets("Lk_OtherGuest", guest.Id, FindItems.Guests, (target, tab) => Create(session, (PveResource)target, tab))
        };
        LeaveWhenDeleted(window, session, guest);
        return window;
    }

    /// <summary>이 게스트에서 보이는 탭 목록(권한·게스트 종류에 맞는 것만). 탐색 화면과 모바일 "관리" 항목이 같이 쓴다.</summary>
    public static IReadOnlyList<NavTab> Tabs(ServerSession session, PveResource guest)
    {
        var tabs = GuestTabs.VisibleFor(session.Permissions, guest)
            .Select(tab => tab.Id == GuestTabs.Console
                ? new NavTab
                {
                    Id = tab.Id, LabelKey = tab.LabelKey, IconKey = tab.IconKey,
                    Run = () => ConsoleLauncher.OpenGuestAsync(session, guest),
                    Choices = guest.Kind == ResourceKind.Qemu ? () => new ConsoleMenu(session, () => guest) : null
                }
                : new NavTab
                {
                    Id = tab.Id,
                    LabelKey = guest.Kind == ResourceKind.Lxc && tab.CtLabelKey is { } ctLabel ? ctLabel : tab.LabelKey,
                    IconKey = tab.IconKey,
                    Create = () => CreateContent(tab.Id, session, guest)
                })
            .ToList();
        // 파일은 WPF 와 함께 쓰는 탭 목록에 없다(WPF 는 콘솔 창에서 연다)
        if (!guest.IsTemplate)
            tabs.Insert(tabs.FindIndex(tab => tab.Id == "tasks"), new NavTab
            {
                Id = "files", LabelKey = "GuestFiles_Toggle", IconKey = "IconFolder", Create = () => FilesModule.Create(session, guest)
            });
        return tabs;
    }

    /// <summary>탭 하나의 내용만 만든다(모바일 "관리" 목록에서 누르면 그 탭 화면이 바로 열린다). 볼 수 없는 탭이면 null.</summary>
    public static Control? Page(ServerSession session, PveResource guest, string tabId)
    {
        if (Tabs(session, guest).FirstOrDefault(tab => tab.Id == tabId)?.Create?.Invoke() is not { } view) return null;

        // 휴대폰에는 관리 창 머리글이 없다 — 걸린 작업(백업·이전 등)을 탭 위에 보인다
        var task = new GuestTaskRow(session, guest) { Margin = new Avalonia.Thickness(12, 12, 12, 0) };
        DockPanel.SetDock(task, Dock.Top);
        var page = new TabPage { Children = { task, view } };
        LeaveWhenDeleted(page, session, guest);
        return page;
    }

    /// <summary>휴대폰의 탭 화면 — 떠날 때 담은 탭에 고친 것이 있는지 본다.</summary>
    private sealed class TabPage : DockPanel, IUnsavedChanges
    {
        public bool HasUnsavedChanges => UnsavedChanges.Any(Children);

        public void DiscardChanges() => UnsavedChanges.Discard(Children);
    }

    /// <summary>설정 하나만 고친다(휴대폰 상세의 메모) — 옵션 탭과 같은 창·같은 저장이다. 취소하면 null.</summary>
    public static Task<string?> EditOptionAsync(ServerSession session, PveResource guest, string key)
    {
        return GuestOptionsTab(session, guest, GuestOptions.All).EditAsync(key);
    }

    /// <summary>게스트를 지우면 그 게스트의 화면(휴대폰은 아래에 깔린 상세까지)에서 나온다.</summary>
    private static void LeaveWhenDeleted(Control view, ServerSession session, PveResource guest)
    {
        GuestTasks.Watch(view, session.Tasks, guest, async task =>
        {
            if (task is not { Succeeded: true, Type: "qmdestroy" or "vzdestroy" }) return;

            var navigator = AppServices.Navigator;
            await navigator.PopAsync();
            if (navigator.CurrentPage?.DataContext is GuestDetailViewModel detail && detail.Guest.Id == guest.Id)
                await navigator.PopAsync();
        });
    }

    private static Control CreateContent(string tabId, ServerSession session, PveResource guest)
    {
        var api = session.Api;
        var permissions = session.Permissions;
        return tabId switch
        {
            "summary" => new SummaryTab(api, guest, permissions, GuestLifecycleActions.Create(api, guest, permissions),
                permissions.CanEditOptions ? GuestOptionsTab(session, guest, GuestOptions.All) : null),
            "hardware" => new HardwareSubTabs(session, guest),
            "network" => CtNetwork.Create(api, guest, permissions),
            "dns" => GuestOptionsTab(session, guest, GuestOptions.CtDns),
            "cloudinit" => CloudInitTab(session, guest),
            "options" => GuestOptionsTab(session, guest, GuestOptions.All),
            "tasks" => Tasks(session, guest),
            "monitor" => new MonitorTab(api, guest),
            "backup" => Backups(session, guest),
            "replication" => ViewSpecs.Build(NodeSystemTabs.Replication(api, permissions, () => guest.Node, guest.VmId)),
            "snapshots" => Snapshots(session, guest),
            "firewall" => FirewallTabs.ForGuest(api, guest, permissions.Missing("VM.Config.Network"), permissions.CanConsole),
            "permissions" => PermissionsTab(api, guest, permissions),
            _ => throw new ArgumentOutOfRangeException(nameof(tabId), tabId, "알 수 없는 게스트 탭")
        };
    }

    private static BackupView Backups(ServerSession session, PveResource guest)
    {
        var view = new BackupView(session.Api, guest, session.Permissions);
        GuestTasks.Watch(view, session.Tasks, guest, view.OnTaskChanged);
        return view;
    }

    private static SnapshotsTab Snapshots(ServerSession session, PveResource guest)
    {
        var view = new SnapshotsTab(session.Api, guest, session.Permissions);
        GuestTasks.Watch(view, session.Tasks, guest, view.OnTaskChanged);
        return view;
    }

    private static TaskHistoryTab Tasks(ServerSession session, PveResource guest)
    {
        var view = new TaskHistoryTab(session, guest: guest);
        GuestTasks.Watch(view, session.Tasks, guest, task => _ = view.RefreshAsync());
        return view;
    }

    /// <summary>이 게스트(/vms/{vmid})에 직접 걸린 권한만 보여 주고 고친다.</summary>
    private static TableTab PermissionsTab(ProxmoxApiClient api, PveResource guest, PermissionsInfo permissions)
    {
        var path = $"/vms/{guest.VmId}";
        return new TableTab(
            async () => (await api.Access.ListAclAsync())
                .Where(entry => entry.TryGetValue("path", out var p) && p == path)
                .ToList(),
            DatacenterTables.AclColumns,
            "GuestPermissions_Hint",
            AccessActions.Acl(api, path).Needing(permissions.Missing("Permissions.Modify")));
    }

    /// <summary>태그 편집 창 — 옵션 화면을 열지 않고 그 자리에서 고친다. 취소하면 null.</summary>
    public static async Task<string?> EditTagsAsync(ServerSession session, PveResource guest)
    {
        await GuestTags.LoadAsync(session.Api);
        return await GuestOptionsTab(session, guest, GuestOptions.All).EditAsync("tags");
    }

    /// <summary>
    ///     게스트 설정을 읽고 쓰는 옵션 화면 — 이 게스트에 해당하는 항목만 넘긴다.
    ///     웹 UI 처럼 …/pending 으로 읽어 재시작 후 적용될 값을 따로 보여 주고, 되돌리기(revert)를 할 수 있다.
    /// </summary>
    private static OptionsTab GuestOptionsTab(ServerSession session, PveResource guest,
        IReadOnlyList<GuestOption> options, IReadOnlyList<TableAction>? extraActions = null)
    {
        var api = session.Api;
        // 서버 버전이 모르는 설정(예: 8.0 전의 ciupgrade)은 옵션 목록이 저장 요청(target)을 보고 뺀다
        // 노드는 그때그때 읽는다 — 이 화면을 연 채로 다른 노드로 이전할 수 있다
        var kind = guest.Kind;
        var vmid = guest.VmId;
        var tab = new OptionsTab(
            options.Where(o => o.AppliesTo(kind)).ToList(),
            () => api.GetGuestPendingAsync(guest.Node, kind, vmid),
            changes => api.UpdateGuestConfigAsync(guest.Node, kind, vmid, FormHelpers.UpdateForm(changes)),
            keys => api.RevertGuestPendingAsync(guest.Node, kind, vmid, keys),
            extraActions,
            api.Guests.Feature(nameof(GuestsApi.SetConfigAsync)), RefreshEvery)
        {
            Lacks = key => session.Permissions.LackingOption(kind, key),
            LacksRevert = key => session.Permissions.LackingRevert(session.Permissions.LackingOption(kind, key))
        };
        tab.ChooseFrom("vmstatestorage", async () =>
            [("", "VmState_Auto"), .. PlaceChoices.ForNewVolume(await StorageInfo.LoadAsync(api, guest.Node, "vm-state"))]);
        GuestTasks.Watch(tab, session.Tasks, guest, task =>
        {
            if (!task.IsRunning) _ = tab.RefreshAsync();
        });
        return tab;
    }

    /// <summary>
    ///     Cloud-Init 탭 — 웹 UI 처럼 Cloud-Init 드라이브(ide/sata/scsi N = …:cloudinit)가 있어야 고칠 수 있다.
    ///     없으면 목록을 흐리게 두고 하드웨어에서 드라이브를 추가하라고 알린다.
    /// </summary>
    private static OptionsTab CloudInitTab(ServerSession session, PveResource guest)
    {
        var api = session.Api;
        var tab = GuestOptionsTab(session, guest, CloudInitOptions.All,
            [RegenerateCloudInit(session, guest), ..CloudInitViews.Actions(api, guest)]);
        tab.LockWhen(config => HasCloudInitDrive(config) ? null : Loc.T("CloudInit_NoDrive"), new TableAction
        {
            LabelKey = "Gs_AddCloudInitDrive", IconKey = "IconPlus", Lacks = _ => session.Permissions.Lacking(HardwareItem.CloudInit),
            Run = (_, _) => HardwareView.AddCloudInitDriveAsync(session, guest)
        });
        return tab;
    }

    private static bool HasCloudInitDrive(IReadOnlyDictionary<string, string> config)
    {
        return config.Any(kv => kv.Key.TrimEnd("0123456789".ToCharArray()) is "ide" or "sata" or "scsi"
                                && kv.Value.Contains("cloudinit", StringComparison.Ordinal));
    }

    /// <summary>Cloud-Init 이미지 다시 만들기(PUT …/cloudinit) — 바꾼 설정을 드라이브에 바로 반영한다.</summary>
    private static TableAction RegenerateCloudInit(ServerSession session, PveResource guest)
    {
        return new TableAction
        {
            LabelKey = "CloudInit_Regenerate", IconKey = "IconRotate", Lacks = _ => session.Permissions.Missing("VM.Config.Cloudinit"),
            Run = async (_, _) =>
            {
                await session.Api.Guests.RegenerateCloudInitAsync(guest.Node, guest.VmId);
                return Loc.T("CloudInit_Regenerated");
            }
        };
    }
}
