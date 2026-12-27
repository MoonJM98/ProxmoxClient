using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>역할마다 보이는 게스트 화면, 그 화면에서 켜져 있는 단추, 꺼진 단추의 까닭.</summary>
public static partial class Restore2Checks
{
    // 서버에 처음부터 있는 역할이 가진 것 가운데 게스트 화면이 보는 권한
    private const string AuditorRole = "VM.Audit,VM.GuestAgent.Audit,Sys.Audit,Datastore.Audit,Pool.Audit,SDN.Audit";
    private const string VmUserRole = "VM.Audit,VM.Backup,VM.Config.CDROM,VM.Config.Cloudinit,VM.Console,VM.GuestAgent.Audit,VM.PowerMgmt";

    private static async Task RolesAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        foreach (var vmid in new[] { 100, 200 }) await RoleTabsAsync(c, home, vmid);
        await AdministratorAsync(c, home);
        await ViewerAsync(c, home);
        await VmUserAsync(c, home);
        await CpuOnlyAsync(c, home);
        if (c.Desktop) await MainScreenAsync(c);
        else await PhoneDetailAsync(c, home);
    }

    /// <summary>역할마다 보이는 탭 — 휴대폰은 상세의 목록.</summary>
    private static async Task RoleTabsAsync(CheckContext c, Page? home, int vmid)
    {
        var all = await Tabs("0");
        await Expect("PVEAuditor", AuditorRole, "console", "backup", "clone");
        await Expect("PVEVMUser", VmUserRole, "monitor", "permissions", "clone");
        await Expect("VM.Audit", "VM.Audit", "console", "backup", "monitor", "permissions", "clone");
        c.Check($"{vmid} Administrator 의 탭", "모두", string.Join(" ", all), all.Count >= 12);

        async Task Expect(string role, string privileges, params string[] hidden)
        {
            var seen = await Tabs(privileges);
            c.Check($"{vmid} {role} 의 탭", $"관리자의 것에서 {string.Join("·", hidden)} 만 빠짐", string.Join(" ", seen), seen.SequenceEqual(all.Except(hidden)));
        }

        async Task<List<string>> Tabs(string privileges)
        {
            await UsePrivilegesAsync(c, privileges);
            if (c.Desktop) await OpenAsync(c, vmid, "summary");
            else await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, vmid))));
            c.Pump(500);
            List<string> tabs = c.Desktop
                ? [.. Visible<ListBox>(c).First(list => list.Classes.Contains("nav")).Items.OfType<ListBoxItem>().Select(i => i.Tag).OfType<NavTab>().Select(tab => tab.Id)]
                : [.. Listed((GuestDetailViewModel)c.Nav.CurrentPage!.DataContext!)];
            await HomeAsync(c, home);
            return tabs;
        }

        static IEnumerable<string> Listed(GuestDetailViewModel detail) =>
            detail.ManagementEntries.Concat(detail.ActionEntries).Select(entry => entry.Parameter).OfType<GuestFeature>().Select(feature => feature.Id);
    }

    private static readonly (int VmId, string Tab, string[] Parts)[] ChangeableTabs =
    [
        (100, "hardware", ["GuestHardware_All", "GuestHardware_Quick"]), (100, "cloudinit", [""]), (100, "options", [""]),
        (100, "replication", [""]), (100, "snapshots", [""]),
        (100, "firewall", ["DcFirewall_Rules", "DcFirewall_Aliases", "DcFirewall_IpSets", "GuestTab_Options"]),
        (200, "hardware", ["GuestHardware_All", "GuestHardware_Quick"]), (200, "network", [""]), (200, "dns", [""]), (200, "options", [""])
    ];

    /// <summary>권한이 다 있으면 어디에도 까닭이 붙지 않는다.</summary>
    private static async Task AdministratorAsync(CheckContext c, Page? home)
    {
        await UsePrivilegesAsync(c, "0");
        var reason = L.T("Rs_NeedsPrivilege", "");
        var blamed = new List<string>();
        foreach (var (vmid, tab, parts) in ChangeableTabs)
        {
            await OpenAsync(c, vmid, tab);
            foreach (var part in parts)
            {
                OpenPart(c, part);
                blamed.AddRange(Visible<Control>(c).Where(x => ToolTip.GetTip(x) is string tip && tip.Contains(reason) || x is TextBlock { Text: { } text } && text.Contains(reason))
                    .Select(x => $"{vmid} {tab} {part} {LabelOf(x)}"));
            }

            await HomeAsync(c, home);
        }

        c.Check("Administrator", "권한 때문에 꺼진 것이 없음", string.Join(" | ", blamed), blamed.Count == 0);
    }

    /// <summary>볼 수만 있는 사용자 — 탭마다 줄을 하나씩 골라 보아도 바꾸는 단추가 켜지지 않는다.</summary>
    private static async Task ViewerAsync(CheckContext c, Page? home)
    {
        await UsePrivilegesAsync(c, "VM.Audit");
        ClearRequests(c);
        foreach (var (vmid, tab, parts) in ChangeableTabs)
        {
            await OpenAsync(c, vmid, tab);
            foreach (var part in parts)
            {
                OpenPart(c, part);
                var found = Walk(c);
                c.Shot($"roles-viewer-{vmid}-{tab}-{part}".TrimEnd('-'));
                // 만들 때 정해져 누구도 못 바꾸는 항목은 누르면 그렇게 알린다
                string[] fixedOnes = vmid == 200 && tab == "options" && c.Desktop
                    ? [L.T("GuestSettingsWindow_08"), L.T("GuestOptions_Arch"), L.T("GuestOptions_Unprivileged")] : [];
                c.Check($"{vmid} {tab} {part}", "켜진 단추 없음", Said(found), found.Count > 1 == HasRows(c) &&
                    found.All(row => row.Live.Count == 0 || fixedOnes.Contains(row.Row) && row.Live is [var only] && only == L.T("ServerManagerWindow_03")));
            }

            await HomeAsync(c, home);
        }

        // IP 집합의 주소 목록은 따로 여는 창이다
        await OpenAsync(c, 100, "firewall");
        OpenPart(c, "DcFirewall_IpSets");
        OpenRow(c, "trusted");
        if (!c.Desktop) Click(c, "TableTab_Open");
        c.WaitFor(() => Dialogs.Sheet is not null && HasRows(c));
        var entries = Walk(c);
        c.Shot("roles-viewer-ipset");
        c.Check("IP 집합의 주소", "켜진 단추 없음", Said(entries), entries.Count > 1 && entries.All(row => row.Live.Count == 0));
        Dialogs.HandleBack();
        await HomeAsync(c, home);

        c.Check("볼 수만 있는 사용자가 보낸 것", "없음", $"{Requests(c).Count}건", Requests(c).Count == 0);
        if (!c.Desktop) return;

        // 꺼진 것에 마우스를 올리면 까닭이 뜬다
        await OpenAsync(c, 100, "snapshots");
        CheckTip(c, "스냅숏 만들기", ButtonOf(c, "SnapshotDialog_08"), "VM.Snapshot", "roles-tip-snapshot");
        await HomeAsync(c, home);
        await OpenAsync(c, 100, "hardware");
        OpenPart(c, "GuestHardware_Quick");
        CheckTip(c, "간편 설정의 메모리", Field(c, "CreateGuestWindow_09"), "VM.Config.Memory");
        CheckTip(c, "간편 설정의 저장", ButtonOf(c, "AppSettingsWindow_12"), "VM.Config.CPU, VM.Config.Memory, VM.Config.Network", "roles-tip-quick");
        OpenPart(c, "GuestHardware_All");
        CheckTip(c, "안내의 되돌리기", Visible<NoticeBar>(c).First().GetVisualDescendants().OfType<Button>().First(b => LabelOf(b) == L.T("OptionsTab_Revert")),
            "VM.Config.Memory, VM.Config.HWType");
        CheckTip(c, "장치 추가", ButtonOf(c, "Hw_AddMenu"), "VM.Config.Disk, VM.Config.CDROM, VM.Config.Network, VM.Config.HWType, VM.Config.Cloudinit", "roles-tip-add");
        await HomeAsync(c, home);
    }

    /// <summary>PVEVMUser — CD 와 Cloud-Init 만 바꿀 수 있고, 나머지는 까닭이 보인다.</summary>
    private static async Task VmUserAsync(CheckContext c, Page? home)
    {
        await UsePrivilegesAsync(c, VmUserRole);
        await OpenAsync(c, 100, "hardware");
        OpenPart(c, "GuestHardware_All");
        var found = Walk(c);
        var cd = L.T("Hw_Cdrom", "ide2");
        var add = $"{L.T("Hw_AddMenu")}[{L.T("HwAdd_Cdrom")}, {L.T("HwAdd_CloudInit")}]";
        c.Check("PVEVMUser 하드웨어", "추가는 CD·Cloud-Init 만, 줄은 CD 만 편집·제거(대기 중인 것은 되돌리기)", Said(found),
            found[0].Live.Contains(add) && found.Count == 20 &&
            found.Skip(1).All(row => (row.Row == cd ? [L.T("ServerManagerWindow_03"), L.T("Hw_Remove")] : Array.Empty<string>())
                .SequenceEqual(row.Live.Where(live => live != L.T("OptionsTab_Revert")))));

        if (c.Desktop)
        {
            Reveal(c, L.T("Hw_Memory"));
            SelectRow(c, L.T("Hw_Memory"));
            CheckTip(c, "메모리 편집", ButtonOf(c, "ServerManagerWindow_03"), "VM.Config.Memory", "roles-vmuser-hardware");
            await AddMenuAsync();
            ClearRequests(c);
            OpenRow(c, L.T("Hw_Memory"));
            c.Check("메모리를 두 번 누르기", "편집 창이 열리지 않음", $"{Dialogs.Sheet?.GetType().Name ?? "없음"}", Dialogs.Sheet is null);
        }
        else
        {
            await AddMenuAsync();
            Reveal(c, L.T("Hw_Memory"));
            SelectRow(c, L.T("Hw_Memory"));
            c.Shot("roles-vmuser-memory");
            c.Check("메모리 상세", "편집이 꺼지고 까닭이 글로", WhyOff(c, "ServerManagerWindow_03"), !ButtonOf(c, "ServerManagerWindow_03").IsEnabled && HasText(c, "Rs_NeedsPrivilege", "VM.Config.Memory"));
            Dialogs.HandleBack();
            c.Pump(300);
        }

        Reveal(c, cd);
        Choose(c, cd, "ServerManagerWindow_03");
        c.WaitFor(() => Dialogs.Sheet is not null && TextBlocks(c).Any(t => t.Text == L.T("DeviceTable_Iso")));
        c.Pump(300);
        Type(c, Field(c, "DeviceTable_Iso"), "local:iso/ubuntu-24.04.2-live-server-amd64.iso");
        c.Pump(200);
        c.Shot("roles-vmuser-cd");
        var changed = Send(c);
        c.Check("PVEVMUser 가 CD 바꾸기", "ide2 만 보냄", Text(changed),
            changed["path"].EndsWith("/qemu/100/config", StringComparison.Ordinal) && changed["ide2"].StartsWith("local:iso/", StringComparison.Ordinal) &&
            !changed["ide2"].Contains("debian-12.12.0") && changed["ide2"].EndsWith(",media=cdrom", StringComparison.Ordinal) &&
            changed.Keys.Except(["method", "path", "ide2", "digest", "background_delay"]).Count() == 0);
        await HomeAsync(c, home);

        await OpenAsync(c, 100, "options");
        found = Walk(c);
        c.Check("PVEVMUser 옵션", "전원 권한으로 바꾸는 '시작 시 CPU 멈춤' 만", Said(found),
            found.Where(row => row.Live.Count > 0).Select(row => row.Row).SequenceEqual([L.T("GuestOptions_Freeze")]));
        await HomeAsync(c, home);

        FakeConfig(c, 100, "ide0=local-lvm:vm-100-cloudinit,media=cdrom");
        await OpenAsync(c, 100, "cloudinit");
        found = Walk(c);
        c.Shot("roles-vmuser-cloudinit");
        c.Check("PVEVMUser Cloud-Init", "모두 고칠 수 있음", Said(found),
            found.Count > 5 && found.Skip(1).All(row => row.Live.Count == 1) && found[0].Live.Contains(L.T("CloudInit_Regenerate")));
        await HomeAsync(c, home);

        await UsePrivilegesAsync(c, "VM.Audit");
        await OpenAsync(c, 100, "cloudinit");
        found = Walk(c);
        c.Shot("roles-viewer-cloudinit-drive");
        c.Check("드라이브가 있는 Cloud-Init 을 보기만", "값 보기만", Said(found),
            found.Skip(1).All(row => row.Live.Count == 0) && !found[0].Live.Contains(L.T("CloudInit_Regenerate")) && found[0].Live.Count > 0);
        await HomeAsync(c, home);

        async Task AddMenuAsync()
        {
            var button = Visible<Button>(c).First(b => b.Flyout is MenuFlyout && LabelOf(b) == L.T("Hw_AddMenu"));
            ClickAt(c, button);
            c.Pump(300);
            var disk = ((MenuFlyout)button.Flyout!).Items.OfType<MenuItem>().First(item => $"{item.Header}".StartsWith(L.T("HwAdd_HardDisk"), StringComparison.Ordinal));
            var why = L.T("Rs_NeedsPrivilege", "VM.Config.Disk");
            c.Shot("roles-vmuser-add");
            c.Check("추가 메뉴의 디스크", "꺼지고 까닭 — 손가락으로는 글로", $"{disk.IsEnabled} · {disk.Header} · {ToolTip.GetTip(disk)}",
                !disk.IsEnabled && ToolTip.GetTip(disk) as string == why && (c.Desktop || $"{disk.Header}".EndsWith(why, StringComparison.Ordinal)));
            button.Flyout!.Hide();
            c.Pump(200);
            await Task.CompletedTask;
        }
    }

    /// <summary>CPU 만 바꿀 수 있는 사용자 — 간편 설정에서 CPU 칸만 켜지고 그것만 보낸다.</summary>
    private static async Task CpuOnlyAsync(CheckContext c, Page? home)
    {
        await UsePrivilegesAsync(c, "VM.Audit,VM.Config.CPU");
        await OpenAsync(c, 100, "hardware");
        OpenPart(c, "GuestHardware_Quick");
        c.Shot("roles-cpu-quick");
        TextBox cores = Field(c, "CreateGuestWindow_08"), memory = Field(c, "CreateGuestWindow_09"), sockets = Field(c, "GuestSettingsWindow_11");
        c.Check("CPU 권한만", "소켓·코어만 켜짐", $"소켓 {sockets.IsEffectivelyEnabled} · 코어 {cores.IsEffectivelyEnabled} · 메모리 {memory.IsEffectivelyEnabled} · {string.Join(", ", Live(c))}",
            sockets.IsEffectivelyEnabled && cores.IsEffectivelyEnabled && !memory.IsEffectivelyEnabled && Live(c).Count == 4);
        Type(c, cores, "6");
        ClearRequests(c);
        Click(c, "AppSettingsWindow_12");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        var sent = Requests(c).Single();
        c.Check("CPU 만 저장", "cores 만 보냄", Text(sent), sent["cores"] == "6" && sent.Keys.Except(["method", "path", "cores", "digest"]).Count() == 0);
        await HomeAsync(c, home);
    }

    /// <summary>PC 첫 화면 — 볼 수만 있어도 스냅숏·설정으로 들어가고, 찍기는 까닭과 함께 꺼진다. 이 화면에서 나가면 로그아웃되므로 맨 끝에 본다.</summary>
    private static async Task MainScreenAsync(CheckContext c)
    {
        await UsePrivilegesAsync(c, "VM.Audit");
        await c.Wait(AppServices.Navigator.PushAsync(new ClusterViewModel(c.Session)));
        var main = (MainViewModel)c.Nav.CurrentPage!.DataContext!;
        c.WaitFor(() => Visible<DataGridRow>(c).Any(IsWeb));
        ClickAt(c, Visible<DataGridRow>(c).First(IsWeb));
        c.WaitFor(() => main.NoSnapshotReason is not null);
        c.Pump(500);
        var buttons = Visible<GuestDetailPane>(c).First().GetVisualDescendants().OfType<ContentControl>()
            .Where(b => b is Button or SplitButton && b.IsEffectivelyVisible && b.TemplatedParent is null).Select(b => LabelOf(b)).Where(label => label.Length > 0).ToList();
        c.Check("첫 화면의 상세 단추", "스냅숏과 설정", string.Join(", ", buttons), buttons.SequenceEqual([L.T("Guest_Snapshots"), L.T("MainWindow_04")]));

        var row = Visible<DataGridRow>(c).First(IsWeb);
        var at = row.TranslatePoint(new Point(300, row.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, MouseButton.Right);
        c.Window.MouseUp(at, MouseButton.Right);
        c.Pump(500);
        var menu = c.Window.GetVisualDescendants().OfType<MenuItem>().Where(item => item.IsEffectivelyVisible).ToList();
        var take = menu.FirstOrDefault(item => item.Header as string == L.T("Shell_TakeSnapshot"));
        c.Shot("roles-viewer-main");
        c.Check("오른쪽 클릭 메뉴", "스냅숏 찍기는 꺼지고 까닭, 목록·방화벽·설정은 켜짐", string.Join(", ", menu.Select(item => $"{item.Header}{(item.IsEffectivelyEnabled ? "" : "(꺼짐)")}")),
            take is { IsEffectivelyEnabled: false } && ToolTip.GetTip(take) as string == L.T("Rs_NeedsPrivilege", "VM.Snapshot") &&
            menu.Where(item => item.IsEffectivelyEnabled).Select(item => $"{item.Header}")
                .SequenceEqual([L.T("Shell_SnapshotList"), L.T("GuestTab_Firewall"), L.T("MainWindow_04"), L.T("Common_Copy")]));
        c.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        c.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        c.Pump(300);
        await UsePrivilegesAsync(c, "0");

        static bool IsWeb(DataGridRow row) => row.DataContext is PveResource { VmId: 100 };
    }

    /// <summary>휴대폰 상세 — 콘솔·메모·스냅숏 단추가 권한대로.</summary>
    private static async Task PhoneDetailAsync(CheckContext c, Page? home)
    {
        FakeConfig(c, 100, "description=메모 한 줄");
        string console = L.T("Console_Open"), take = L.T("Snapshot_Create"), back = L.T("Snapshot_Rollback"), delete = L.T("Action_Delete"), edit = L.T("Action_Edit");
        foreach (var (role, privileges, expected) in new (string, string, string[])[]
                 {
                     ("VM.Audit", "VM.Audit", []),
                     ("되돌리기만", "VM.Audit,VM.Snapshot.Rollback", [back]),
                     ("관리자", "0", [console, edit, take, back, delete])
                 })
        {
            await UsePrivilegesAsync(c, privileges);
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
            c.WaitFor(() => Shows(c, "before-upgrade"));
            c.Pump(500);
            TextBlocks(c).First(t => t.Text == "before-upgrade").BringIntoView();
            c.Pump(400);
            c.Shot("roles-detail-" + (privileges == "0" ? "admin" : privileges.Contains("Rollback") ? "rollback" : "viewer"));
            string[] watched = [console, edit, take, back, delete];
            var live = Visible<Button>(c).Where(b => b.IsEffectivelyEnabled).Select(b => AutomationProperties.GetName(b) is { Length: > 0 } name ? name : LabelOf(b))
                .Where(watched.Contains).Distinct().OrderBy(name => Array.IndexOf(watched, name)).ToList();
            c.Check($"휴대폰 상세 — {role}", string.Join(", ", expected), string.Join(", ", live), live.SequenceEqual(expected));
            c.Check($"휴대폰 상세의 까닭 — {role}", privileges == "0" ? "없음" : "VM.Snapshot", $"{HasText(c, "Rs_NeedsPrivilege", "VM.Snapshot")}",
                HasText(c, "Rs_NeedsPrivilege", "VM.Snapshot") == (privileges != "0"));
            await HomeAsync(c, home);
        }
    }

    // ---------------------------------------------------------------- 도우미

    private static Button ButtonOf(CheckContext c, string labelKey) => Visible<Button>(c).First(b => LabelOf(b) == L.T(labelKey));

    /// <summary>꺼진 것에 마우스를 올려 까닭이 뜨는지 본다.</summary>
    private static void CheckTip(CheckContext c, string name, Control target, string privileges, string? shot = null)
    {
        c.Window.MouseMove(default);
        target.BringIntoView();
        c.Pump(300);
        c.Window.MouseMove(target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value);
        TablesChecks.RunTimers(c, 900);
        if (shot is not null) c.Shot(shot);
        c.Check(name, L.T("Rs_NeedsPrivilege", privileges), $"{Shown()} · 켜짐 {target.IsEffectivelyEnabled}", Shown() == L.T("Rs_NeedsPrivilege", privileges) && !target.IsEffectivelyEnabled);
        c.Window.MouseMove(default);
        c.Pump(200);

        string? Shown() => c.Window.GetVisualDescendants().OfType<ToolTip>().Select(tip => tip.Content as string).FirstOrDefault(text => text is not null);
    }

    /// <summary>화면 안의 하위 탭으로 — 왼쪽 메뉴에도 같은 이름이 있다.</summary>
    private static void OpenPart(CheckContext c, string labelKey)
    {
        if (labelKey.Length > 0)
            ClickAt(c, Visible<Control>(c).First(x => (x is RadioButton || x is ListBoxItem && x.FindAncestorOfType<ListBox>()!.Classes.Contains("SubTabs"))
                                                      && LabelOf(x) == L.T(labelKey)));
        c.Pump(600);
    }

    /// <summary>긴 목록에서 그 줄이 보이게 민다 — 화면 밖의 줄은 아직 만들어지지 않았다.</summary>
    private static void Reveal(CheckContext c, string name)
    {
        if (c.Desktop)
        {
            var grid = Visible<DataGrid>(c).First();
            grid.ScrollIntoView(grid.ItemsSource.Cast<object>().First(), null); // 한 화면에 드는 표에서는 맨 위면 된다
            c.Pump(200);
            return;
        }

        var cards = Cards(c)!;
        for (var i = 0; i < cards.ItemCount; i++)
        {
            cards.ScrollIntoView(i);
            c.Pump(50);
            if (RowName(cards.ContainerFromIndex(i)!) == name) return;
        }
    }

    private static bool HasRows(CheckContext c) => c.Desktop ? Visible<DataGridRow>(c).Any() : Cards(c) is { ItemCount: > 0 };

    private static ListBox? Cards(CheckContext c) => Visible<ListBox>(c).FirstOrDefault(list => !list.Classes.Contains("SubTabs") && !list.Classes.Contains("nav"));

    private static string Said(List<(string Row, List<string> Live)> found) => string.Join(" | ", found.Select(row => $"{row.Row}: {string.Join(", ", row.Live)}"));

    /// <summary>고르기 전에 누를 수 있는 것과, 줄을 하나씩 골랐을 때 더 켜지는 것(휴대폰은 카드를 누른 시트의 것).</summary>
    private static List<(string Row, List<string> Live)> Walk(CheckContext c)
    {
        var before = Live(c);
        List<(string, List<string>)> found = [("-", before)];
        if (!HasRows(c)) return found;

        if (c.Desktop)
        {
            var grid = Visible<DataGrid>(c).First();
            ClickAt(c, Visible<DataGridRow>(c).MinBy(row => row.Bounds.Y)!);
            for (var i = grid.ItemsSource.Cast<object>().Count(); i > 0; i--)
            {
                found.Add((RowName(Visible<DataGridRow>(c).First(row => row.IsSelected)), [.. Live(c).Except(before)]));
                grid.Focus(); // 메뉴를 펼쳐 보느라 초점이 옮겨 갔다
                c.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.None, null);
                c.Window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.None, null);
                c.Pump(50);
            }

            return found;
        }

        var cards = Cards(c)!;
        for (var i = 0; i < cards.ItemCount; i++)
        {
            cards.ScrollIntoView(i);
            c.Pump(100);
            var card = cards.ContainerFromIndex(i)!;
            var name = RowName(card);
            ClickAt(c, card);
            c.Pump(200);
            found.Add((name, Dialogs.Sheet is null ? [] : Dialogs.Sheet is RowDetailSheet ? Live(c) : ["바로 고침"]));
            Dialogs.HandleBack();
            c.Pump(300);
        }

        return found;
    }

    private static string RowName(Control row) =>
        row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? "?";

    /// <summary>지금 누르거나 적을 수 있는 것 — 창 머리글과 메뉴, 새로 고침·찾기·로그·복사·닫기처럼 보기만 하는 것은 빼고.</summary>
    private static List<string> Live(CheckContext c)
    {
        string[] harmless = [L.T("MainWindow_03"), L.T("Common_Close"), L.T("Tables_ClearText"), L.T("TableTab_Open"), L.T("NodeReplication_Log"), L.T("Gs_SnapshotConfig"), L.T("Hw_CopyMac")];
        var inWindow = Visible<ListBox>(c).Any(list => list.Classes.Contains("nav"));
        var live = new List<string>();
        foreach (var control in Visible<Control>(c).Where(x => x is Button or TextBox or ComboBox or CheckBox && x.IsEffectivelyEnabled).ToList())
        {
            if (control is RadioButton || control.TemplatedParent is not null) continue; // 하위 탭 · 칸 속의 부품
            if (control is TextBox { PlaceholderText: { } hint } && hint == L.T("TableTab_Filter")) continue;
            if (inWindow && control.TranslatePoint(default, c.Window)!.Value.X < 230) continue; // 창의 왼쪽

            var label = LabelOf(control) is { Length: > 0 } text ? text : ToolTip.GetTip(control) as string ?? control.GetType().Name;
            if (harmless.Contains(label)) continue;

            if (control is Button { Flyout: MenuFlyout menu } button)
            {
                ClickAt(c, button);
                var items = menu.Items.OfType<MenuItem>().Where(item => item.IsEnabled).Select(item => $"{item.Header}").Except(harmless).ToList();
                menu.Hide();
                c.Pump(100);
                if (items.Count == 0) continue;

                label += $"[{string.Join(", ", items)}]";
            }

            live.Add(label);
        }

        return live;
    }
}
