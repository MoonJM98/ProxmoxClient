using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>게스트 — 스냅숏 만들기 창, 요약의 만든 날, 재부팅 확인, 부팅 순서, HA 관리, 하드웨어의 미사용 디스크와 root@pam 만 되는 장치, 게스트 에이전트 메뉴의 권한, CT 기능, 파일 화면의 메뉴, 인증 앱 등록, 만들기 마법사. 환경 변수 ONLY=snapshot 처럼 쉼표로 일부만 돌릴 수 있다.</summary>
public static class Guest2Checks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Task>)[]
                 {
                     ("snapshot", SnapshotAsync), ("summary", SummaryAsync), ("boot", BootAsync), ("ha", HaAsync),
                     ("hardware", HardwareAsync), ("agent", AgentAsync), ("features", FeaturesAsync), ("files", FilesAsync), ("totp", TotpAsync), ("create", CreateAsync)
                 })
        {
            if (only is not null && !only.Contains(name)) continue;

            try
            {
                await check(c);
            }
            catch (Exception ex) // 한 묶음이 막혀도 나머지는 본다
            {
                c.Shot("stuck-" + name);
                Console.WriteLine(ex.StackTrace);
                c.Check(name, "끝까지 진행", $"{ex.GetType().Name}: {ex.Message}", false);
                AppServices.Dialogs.CloseSheets(); // 적던 창은 뒤로 가기에 물어 끝나지 않는다
                while (AppServices.Dialogs.HandleBack()) c.Pump(200);
                while (c.Nav.CurrentPage != home)
                {
                    var back = AppServices.Navigator.PopAsync();
                    c.Pump(500);
                    AppServices.Dialogs.Current?.ConfirmCommand.Execute(null); // 마법사는 버릴지 묻는다
                    await c.Wait(back);
                    c.Pump(500);
                }
            }
        }
    }

    // ---------------------------------------------------------------- 스냅숏

    private static async Task SnapshotAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "snapshots");
        c.WaitFor(() => Shows(c, "before-upgrade"));
        c.Shot("snapshot-list");
        c.Check("스냅숏 목록", "입력 칸 없이 목록과 [스냅숏 만들기]만", $"입력 칸 {Visible<TextBox>(c).Count()}개",
            !Visible<TextBox>(c).Any() && Visible<Button>(c).Any(b => LabelOf(b) == L.T("SnapshotDialog_08")));

        Click(c, "SnapshotDialog_08");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
        Type(c, Field(c, "MainWindow_40"), "1차");
        Click(c, "Common_Ok");
        c.Shot("snapshot-window");
        c.Check("쓸 수 없는 이름", "창을 둔 채 칸 아래에 알림", SheetError(c), AppServices.Dialogs.IsSheetOpen && SheetError(c) == L.T("Snapshot_NameInvalid"));

        ClearRequests(c);
        Type(c, Field(c, "MainWindow_40"), "before-patch");
        Type(c, Field(c, "FirewallWindow_13"), "10월 패치 전");
        Click(c, "Common_Ok");
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen && Shows(c, "before-patch"), 15000);
        c.Pump(500);
        c.Shot("snapshot-made");
        var sent = Requests(c).Single();
        c.Check("스냅숏 만들기", "이름·설명·메모리를 한 번에 보내고 목록에 나타남", Text(sent),
            sent["path"] == "/nodes/pve1/qemu/100/snapshot" && sent["snapname"] == "before-patch" && sent["description"] == "10월 패치 전"
            && sent["vmstate"] == "1" && Shows(c, "before-patch"));
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 요약 — 만든 날·고유 ID, 재부팅 확인

    private static async Task SummaryAsync(CheckContext c)
    {
        const string uid = "0b9f3c1e-7a52-4d0c-9a34-5b8d2f6e1c70";
        await OpenGuestAsync(c, 101); // meta 가 없는 옛 게스트
        c.Check("만든 정보가 없는 게스트", "그 줄이 없음", $"{HasText(c, "Gs_Created")} {HasText(c, "Gs_Uid")}", !HasText(c, "Gs_Created") && !HasText(c, "Gs_Uid"));
        await BackAsync(c);

        FakeConfig(c, 100, $"meta=creation-qemu=9.2.0,ctime=1735000000,uid={uid}");
        await OpenGuestAsync(c, 100);
        var created = DateTimeOffset.FromUnixTimeSeconds(1735000000).ToLocalTime().ToString("yyyy-MM-dd HH:mm") + " · QEMU 9.2.0";
        c.WaitFor(() => Shows(c, uid));
        TextBlocks(c).First(t => t.Text == uid).BringIntoView();
        c.Pump(300);
        c.Shot("summary-created");
        c.Check("만든 날과 고유 ID", $"{created} / {uid}", string.Join(" / ", TextBlocks(c).Select(t => t.Text).Where(t => t == created || t == uid)),
            Shows(c, created) && Shows(c, uid) && !Shows(c, "creation-qemu"));

        // 재부팅 확인 — 기다리던 변경의 이름을 알린다
        ClearRequests(c);
        Click(c, "GuestPower_Reboot");
        c.WaitFor(() => AppServices.Dialogs.Current?.Message.Contains(L.T("Hw_Memory")) == true);
        c.Pump(300);
        c.Shot("reboot-waiting");
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("재부팅 확인", "적용될 변경을 알리고 요청은 하나", $"{asked.ReplaceLineEndings(" ")} → {Text(Requests(c).Single())}",
            asked.EndsWith(L.T("Gs_RebootApplies", $"{L.T("Hw_Memory")}, {L.T("Hw_Serial", "serial0")}")) && Requests(c).Single()["path"].EndsWith("/100/status/reboot"));
        c.WaitFor(() => !c.Session.Tasks.HasRunning, 15000);
        c.Pump(500);

        Click(c, "GuestPower_Reboot");
        c.Pump(1000);
        c.Check("기다리는 변경이 없으면", "묻는 말만", AppServices.Dialogs.Current!.Message, !AppServices.Dialogs.Current.Message.Contains('\n'));
        AppServices.Dialogs.HandleBack();
        await BackAsync(c);
    }

    /// <summary>게스트의 첫 화면 — PC 는 요약 탭, 휴대폰은 상세(설정은 펼친 채).</summary>
    private static async Task OpenGuestAsync(CheckContext c, int vmid)
    {
        if (c.Desktop)
        {
            await OpenAsync(c, vmid, "summary");
            c.WaitFor(() => HasText(c, "Guest2_NoNotes") || Visible<ProxmoxClient.UI.Views.Controls.MarkdownView>(c).Any(v => v.Text?.Length > 0));
            return;
        }

        await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, vmid))));
        c.Pump(800);
        var settings = Visible<Expander>(c).Single();
        ClickAt(c, settings.GetVisualDescendants().OfType<ToggleButton>().First());
        c.Pump(300);
    }

    // ---------------------------------------------------------------- 부팅 순서

    private static async Task BootAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "options");
        OpenBoot(c);
        c.Check("부팅 장치가 있을 때", "경고 없음", $"안내 {Visible<NoticeBar>(c).Count()}개", !Visible<NoticeBar>(c).Any());
        foreach (var device in Visible<CheckBox>(c).Where(b => b.IsChecked == true).ToList()) ClickAt(c, device);
        c.Shot("boot-none");
        c.Check("부팅 장치를 모두 끔", "창에서 바로 알림", Visible<NoticeBar>(c).FirstOrDefault()?.Text ?? "",
            Visible<NoticeBar>(c).Single().Text == L.T("Gs_NoBootDeviceWarning"));

        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("boot-none-confirm");
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => HasText(c, "Gs_NoBootDevice"));
        c.Shot("boot-none-saved");
        c.Check("부팅 장치 없이 저장", "boot 를 빈칸으로 보내고(지우지 않음) 목록에 그렇게 보임", $"{asked.ReplaceLineEndings(" ")} → {Text(Requests(c).Single())}",
            asked.EndsWith("→ " + L.T("Gs_NoBootDevice")) && Requests(c).Single()["boot"] == " " && !Requests(c).Single().ContainsKey("delete") && HasText(c, "Gs_NoBootDevice"));

        OpenBoot(c);
        c.Check("다시 열면", "모두 꺼져 있음", $"켠 것 {Visible<CheckBox>(c).Count(b => b.IsChecked == true)}개", Visible<CheckBox>(c).Any() && Visible<CheckBox>(c).All(b => b.IsChecked != true));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- HA — 게스트 화면에서 넣고, 고치고, 빼기

    private static async Task HaAsync(CheckContext c)
    {
        void Manage()
        {
            GuestChecks.Act(c, "Gs_ManageHa");
            HardwareChecks.WaitForm(c);
        }

        await OpenGuestAsync(c, 102); // 꺼져 있고 HA 에 없다
        Manage();
        c.Shot("ha-add");
        c.Check("HA 에 없는 게스트", "그 게스트로 정해진 넣기 창이고, 꺼 둔 것은 켜지지 않게 '정지'", $"{Combo(c, "DcHa_Requested").SelectedItem}",
            HasText(c, "Gs_HaAdd", "102 win11-test") && Combo(c, "DcHa_Requested").SelectedItem as string == L.T("HaState_Stopped") && !HasText(c, "Table_Guest"));
        ClearRequests(c);
        HardwareChecks.SaveSheet(c);
        var added = Requests(c).Single();
        c.Check("HA 에 넣기", "그 게스트를 넣음", Text(added),
            added["method"] == "POST" && added["path"].EndsWith("/cluster/ha/resources") && added["sid"] == "vm:102" && added["state"] == "stopped" && added["max_restart"] == "1");

        Manage();
        c.Shot("ha-edit");
        c.Check("HA 에 있는 게스트", "같은 자리에서 설정을 고치거나 뺄 수 있음", "",
            HasText(c, "Gs_HaEdit", "102 win11-test") && HasText(c, "Dc2_HaRemove") && HasText(c, "Common_Save"));
        if (!c.Desktop)
        {
            var width = c.Window.Width;
            c.Window.Width = 360;
            var cut = new List<string>();
            foreach (var percent in new[] { 100, 130, 170 })
            {
                TextScale.UserPercent = percent;
                c.Pump(300);
                cut.AddRange(Visible<Button>(c).Where(b => b.Content is string && !IsWhole(b)).Select(b => $"{b.Content} {percent}%"));
            }

            c.Shot("ha-edit-large-text");
            TextScale.UserPercent = 100;
            c.Window.Width = width;
            c.Pump(300);
            c.Check("좁은 화면에 단추 셋", "글자를 키워도 다 보임", $"잘린 단추 {string.Join(", ", cut)}", cut.Count == 0);
        }

        Type(c, Field(c, "Table_MaxRestart"), "3");
        ClearRequests(c);
        Click(c, "Common_Save");
        Confirm(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Pump(500);
        var changed = Requests(c).Single();
        c.Check("HA 설정 고치기", "창의 단추 값은 빼고 보냄", Text(changed),
            changed["method"] == "PUT" && changed["path"].EndsWith("/cluster/ha/resources/vm:102") && changed["max_restart"] == "3" && !changed.ContainsKey("save") && !changed.ContainsKey("remove"));

        Manage();
        ClearRequests(c);
        Click(c, "Dc2_HaRemove");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("ha-remove");
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Pump(500);
        var removed = Requests(c).Single();
        c.Check("HA 에서 빼기", "한 번 묻고 뺌", $"{asked} → {Text(removed)}",
            asked == L.T("DcHa_DeleteConfirm", "win11-test (vm:102)") && removed["method"] == "DELETE" && removed["path"].EndsWith("/cluster/ha/resources/vm:102"));

        var start = GuestPower.RequestAsync(c.Session.Api, Guest(c, 102), GuestPowerAction.Start);
        await c.Wait(start);
        await c.Wait(c.Session.Api.WaitTaskAsync(start.Result));
        Guest(c, 102).HoldStatus("stopped"); // 목록은 몇 초 늦게 안다
        Manage();
        c.Check("방금 켠 게스트를 넣기", "HA 가 도로 끄지 않게 '시작'", $"{Combo(c, "DcHa_Requested").SelectedItem}",
            Combo(c, "DcHa_Requested").SelectedItem as string == L.T("HaState_Started"));
        HardwareChecks.CloseSheet(c);
        await BackAsync(c);

        await UseVersionAsync(c, "9.2.31");
        await OpenGuestAsync(c, 100); // HA 규칙에도 들어 있다
        Manage();
        ClearRequests(c);
        Click(c, "Dc2_HaRemove");
        c.WaitFor(() => Shows(c, "apart-db"));
        c.Shot("ha-remove-rules");
        c.Check("규칙에 든 게스트를 빼기", "규칙에서도 뺄지 고름", $"{CheckBoxOf(c, "Dc2_HaPurge").IsChecked}", CheckBoxOf(c, "Dc2_HaPurge").IsChecked == true && Shows(c, "pin-web"));
        HardwareChecks.CloseSheet(c);
        c.Check("그만두면", "보내지 않음", $"{Requests(c).Count}개", Requests(c).Count == 0);
        await BackAsync(c);
        await UseVersionAsync(c, "0");

        c.Fake("privs=Sys.Audit,VM.Audit,VM.Allocate,VM.Config.Options");
        await SecurityChecks.UsePermissionsAsync(c);
        await OpenGuestAsync(c, 102);
        var more = c.Desktop
            ? string.Join(" · ", ((MenuFlyout)Visible<Button>(c).First(b => b.Flyout is MenuFlyout && LabelOf(b) == L.T("GuestLife_MoreMenu")).Flyout!).Items.OfType<MenuItem>().Select(i => i.Header))
            : string.Join(" · ", TextBlocks(c).Select(t => t.Text).Where(t => t == L.T("GuestLife_Delete") || t == L.T("Gs_ManageHa")));
        c.Check("HA 권한(Sys.Console)이 없으면", "[HA 관리]가 없음", more, more.Contains(L.T("GuestLife_Delete")) && !more.Contains(L.T("Gs_ManageHa")));
        c.Fake("privs=0");
        await SecurityChecks.UsePermissionsAsync(c);
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 하드웨어 — 미사용 디스크 붙이기, root@pam 만 되는 장치

    private static async Task HardwareAsync(CheckContext c)
    {
        string Named() => $"편집 {HasText(c, "Action_Edit")} · 붙이기 {HasText(c, "Gs_Attach")}";
        var (disk, unused) = (L.T("Hw_Disk", "scsi0"), L.T("Hw_Unused", 0));
        await HardwareChecks.OpenHardwareAsync(c, 100);
        HardwareChecks.PickRow(c, disk);
        c.Check("쓰고 있는 디스크", "[편집]", Named(), HasText(c, "Action_Edit") && !HasText(c, "Gs_Attach"));
        if (!c.Desktop) HardwareChecks.CloseSheet(c);
        HardwareChecks.PickRow(c, unused);
        c.Shot("hardware-unused");
        c.Check("미사용 디스크", "같은 자리가 [붙이기]", Named(), !HasText(c, "Action_Edit") && HasText(c, "Gs_Attach"));
        if (c.Desktop)
        {
            var cell = TextBlocks(c).First(t => t.Text == unused);
            var at = cell.TranslatePoint(new Point(5, 5), c.Window)!.Value;
            c.Window.MouseDown(at, MouseButton.Right);
            c.Window.MouseUp(at, MouseButton.Right);
            c.Pump(400);
            c.Shot("hardware-unused-menu");
            var items = c.Window.GetVisualDescendants().OfType<MenuItem>().Where(i => i.IsEffectivelyVisible).Select(i => i.Header as string).ToList();
            c.Check("오른쪽 클릭 메뉴", "여기도 [붙이기]", string.Join(" · ", items), items.Contains(L.T("Gs_Attach")) && !items.Contains(L.T("Action_Edit")));
            c.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            c.Pump(200);
        }

        ClearRequests(c);
        HardwareChecks.RunRow(c, "Gs_Attach");
        HardwareChecks.WaitForm(c);
        c.Shot("hardware-attach");
        var title = HasText(c, "HwEd_AttachUnused", "local-lvm:vm-100-disk-3");
        HardwareChecks.SaveSheet(c);
        c.Check("붙이기", "고른 자리에 그 디스크를", Text(Requests(c).Single()), title && Requests(c).Single()["scsi1"].StartsWith("local-lvm:vm-100-disk-3"));

        // 다른 계정 — 매핑된 장치만 고를 수 있고, 이미 붙인 원시 장치는 고칠 수 없다
        await LoginAsAsync(c, "alice@pve");
        await BackAsync(c);
        await HardwareChecks.OpenHardwareAsync(c, 100);
        foreach (var (add, mode, modes) in new[]
                 {
                     ("HwAdd_Usb", "HwEd_UsbMode", new[] { "HwEd_UsbSpice", "HwEd_UsbMapped" }), ("HwAdd_Pci", "HwEd_PciMode", ["HwEd_PciMapped"])
                 })
        {
            ClickMenu(c, "Hw_AddMenu", add);
            HardwareChecks.WaitForm(c);
            c.Shot("hardware-alice-" + mode);
            var offered = Combo(c, mode).Items.Select(i => $"{i}").ToList();
            c.Check($"다른 계정 — {L.T(add)}", "직접 고르는 방식은 없고 까닭을 알림", string.Join(" · ", offered), offered.SequenceEqual(modes.Select(k => L.T(k))) && HasText(c, "Gs_RawDeviceRoot"));
            HardwareChecks.CloseSheet(c);
        }

        CheckLocked(c, "Hw_Usb", "usb0");
        CheckLocked(c, "Hw_Pci", "hostpci0");
        await BackAsync(c);

        await HardwareChecks.OpenHardwareAsync(c, 200);
        var add2 = Visible<Button>(c).First(b => LabelOf(b) == L.T("Hw_AddMenu"));
        ClickAt(c, add2);
        c.Shot("hardware-alice-ct");
        var device = ((MenuFlyout)add2.Flyout!).Items.OfType<MenuItem>().Single(i => i.Header as string == L.T("Gs_AddCtDeviceRoot"));
        c.Check("다른 계정 — CT 장치 추가", "이름에 까닭을 적고 끔", $"{device.Header} {device.IsEffectivelyEnabled}", !device.IsEffectivelyEnabled);
        add2.Flyout.Hide();
        c.Pump(200);
        CheckLocked(c, "Ct_Device", "dev0");
        await BackAsync(c);

        FakeConfig(c, 200, "mp1=/mnt/host,mp=/srv/logs");
        await HardwareChecks.OpenHardwareAsync(c, 200);
        CheckLocked(c, "Ct_MountPoint", "mp1", detach: true);
        FakeConfig(c, 200, "mp1=local-lvm:vm-200-disk-2,mp=/srv/logs,size=4G,mountoptions=noatime;nodev,ro=1");
        await BackAsync(c);

        await LoginAsAsync(c, "root@pam");
        await HardwareChecks.OpenHardwareAsync(c, 200);
        ClearRequests(c);
        ClickMenu(c, "Hw_AddMenu", "CtAdd_Device");
        HardwareChecks.WaitForm(c);
        Type(c, Field(c, "Ct_DevicePath"), "/dev/dri/renderD128");
        HardwareChecks.SaveSheet(c);
        c.Check("root@pam 의 CT 장치 추가", "전처럼 됨", Text(Requests(c).Single()), Requests(c).Single()["dev1"] == "/dev/dri/renderD128" && HardwareChecks.Notes(c).All(n => n != L.T("Gs_RootOnly")));
        await BackAsync(c);
    }

    /// <summary>고칠 수 없는 줄 — 까닭이 보이고 [편집]·[제거]를 할 수 없다. 호스트 폴더를 붙인 마운트는 [분리]할 수 있다.</summary>
    private static void CheckLocked(CheckContext c, string labelKey, string device, bool detach = false)
    {
        var row = L.T(labelKey, device);
        HardwareChecks.PickRow(c, row);
        c.Shot("hardware-locked-" + device);
        var able = Visible<Button>(c).Where(b => b.IsEffectivelyEnabled).Select(LabelOf)
            .Where(l => l == L.T("Action_Edit") || l == L.T("Hw_Remove") || l == L.T("Hw_Detach")).ToList();
        c.Check("다른 계정 — " + row, "까닭을 보이고 편집·제거를 막음", $"{string.Join(" · ", able)} / {Shows(c, L.T("Gs_RootOnly"))}",
            able.SequenceEqual(detach ? [L.T("Hw_Detach")] : []) && Shows(c, L.T("Gs_RootOnly")));
        if (!c.Desktop) HardwareChecks.CloseSheet(c);
    }

    // ---------------------------------------------------------------- 게스트 에이전트 메뉴 — 서버가 보는 권한과 같게

    private static async Task AgentAsync(CheckContext c)
    {
        foreach (var (privileges, trim, password) in new[]
                 {
                     ("VM.Console", false, false), ("VM.GuestAgent.FileSystemMgmt", true, false), ("VM.GuestAgent.Unrestricted", true, true)
                 })
        {
            c.Fake("privs=VM.Audit," + privileges);
            await SecurityChecks.UsePermissionsAsync(c);
            await OpenGuestAsync(c, 100);
            var button = Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T("GuestLife_AgentMenu"));
            button?.BringIntoView();
            c.Pump(200);
            if (button is not null) ClickAt(c, button);
            c.Shot("agent-" + privileges.Split('.')[^1]);
            var items = button?.Flyout is MenuFlyout menu ? [.. menu.Items.OfType<MenuItem>().Select(i => i.Header as string)]
                : AppServices.Dialogs.Sheet is null ? [] : Visible<Button>(c).Select(LabelOf).ToList<string?>();
            c.Check(privileges, $"TRIM {trim} · 암호 변경 {password}", string.Join(" · ", items),
                items.Contains(L.T("GuestAgent_FsTrim")) == trim && items.Contains(L.T("GuestAgent_SetPassword")) == password);
            button?.Flyout?.Hide();
            while (AppServices.Dialogs.HandleBack()) c.Pump(200);
            await BackAsync(c);
        }

        c.Fake("privs=0");
        await SecurityChecks.UsePermissionsAsync(c);
    }

    // ---------------------------------------------------------------- CT 기능

    private static async Task FeaturesAsync(CheckContext c)
    {
        await OpenAsync(c, 200, "options");
        HardwareChecks.OpenRow(c, L.T("GuestOptions_Features"));
        HardwareChecks.WaitForm(c);
        ClickAt(c, CheckBoxOf(c, "Features_Keyctl"));
        c.Shot("features-edit");
        ClearRequests(c);
        HardwareChecks.SaveSheet(c);
        c.Shot("features");
        var names = $"{L.T("Features_Nesting")}, {L.T("Features_Keyctl")}";
        var row = HardwareChecks.FindRow(c, L.T("GuestOptions_Features"));
        c.Check("CT 기능", $"보낸 뒤 목록에 {names}", $"{Text(Requests(c).Single())} → {row}", Requests(c).Single()["features"] == "nesting=1,keyctl=1" && Shows(c, names));
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 파일 화면의 메뉴

    private static async Task FilesAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "files");
        Confirm(c); // 에이전트로 읽기를 허락
        c.WaitFor(() => Shows(c, "etc"));
        var row = TextBlocks(c).First(t => t.Text == "etc");
        if (PlatformInfo.IsTouch)
        {
            Hold(c, row);
        }
        else
        {
            c.Window.MouseDown(CenterOf(c, row), MouseButton.Right);
            c.Window.MouseUp(CenterOf(c, row), MouseButton.Right);
            c.Pump(400);
        }

        c.Shot("files-menu");
        var items = c.Window.GetVisualDescendants().OfType<MenuItem>().Where(i => i.IsEffectivelyVisible).ToList();
        var shown = string.Join(" · ", items.Select(i => $"{i.Header}{(i.InputGesture is { } keys ? $" [{keys}]" : "")}"));
        c.Check("파일 메뉴", "이름에는 단축키가 없고, 휴대폰·태블릿에는 옆에도 없음", shown,
            !shown.Contains("(F2)") && !shown.Contains("(Delete)") && items.Any(i => i.InputGesture is not null) == !PlatformInfo.IsTouch);

        ClickAt(c, items.First(i => i.Header as string == L.T("GuestFiles_Rename")));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
        c.Shot("files-rename");
        c.Check("이름 바꾸기 창", "제목에 단축키가 없음", TextBlocks(c).First().Text ?? "", HasText(c, "GuestFiles_Rename") && !Shows(c, "F2"));
        AppServices.Dialogs.HandleBack();
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 인증 앱(TOTP) 등록

    private static async Task TotpAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Tfa");
        c.Pump(500);
        Click(c, "DcTfa_AddTotp");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
        c.Shot("totp");
        string Secret() => Visible<TextBox>(c).First(t => t.IsReadOnly).Text ?? "";
        var secret = Secret();
        c.Check("인증 앱 등록 창", "비밀 키와 확인 코드가 한 창에 있고 root@pam 에게는 암호를 묻지 않음", $"비밀 키 {secret.Length}자 · 암호 칸 {FieldOrNull(c, "DcUsers_MyPassword") is not null}",
            secret.Length == 32 && FieldOrNull(c, "DcTfa_Code") is not null && FieldOrNull(c, "DcUsers_MyPassword") is null);

        if (c.Desktop)
        {
            c.Check("QR 코드", "바로 찍을 수 있음", $"{Visible<QrCodeView>(c).Count()}개", Visible<QrCodeView>(c).Single().Bounds.Width >= 200);
        }
        else
        {
            Click(c, "Gs_TotpOpenApp"); // 검사 기기에는 인증 앱이 없다
            c.WaitFor(() => AppServices.Dialogs.ToastText is not null);
            c.Check("이 휴대폰의 인증 앱으로", "열 앱이 없으면 비밀 키를 복사하라고 알림", AppServices.Dialogs.ToastText ?? "",
                AppServices.Dialogs.ToastText == L.T("Gs_TotpNoApp") && Visible<Button>(c).Any(b => LabelOf(b) == L.T("Common_Copy")));
            ClickAt(c, Visible<Expander>(c).Single().GetVisualDescendants().OfType<ToggleButton>().First());
            c.Pump(400);
            c.Shot("totp-qr");
            c.Check("다른 기기로 찍기", "펼치면 QR 코드", $"{Visible<QrCodeView>(c).Count()}개", Visible<QrCodeView>(c).Any());
        }

        ClearRequests(c);
        Combo(c, "Table_UserId").SelectedItem = "alice@pve";
        Type(c, Field(c, "DcTfa_Code"), "12345");
        Click(c, "Gs_TotpRegister");
        c.Check("다섯 자리", "보내지 않고 칸 아래에 알림", SheetError(c), SheetError(c) == L.T("DcTfa_CodeInvalid") && Requests(c).Count == 0);

        Type(c, Field(c, "DcTfa_Code"), "000000");
        Click(c, "Gs_TotpRegister");
        Confirm(c);
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Pump(300);
        c.Shot("totp-refused");
        c.Check("틀린 코드", "창과 비밀 키를 둔 채 까닭을 보이고 코드만 비움", SheetError(c).ReplaceLineEndings(" "),
            AppServices.Dialogs.IsSheetOpen && SheetError(c).Contains("failed to verify TOTP challenge") && SheetError(c).EndsWith(L.T("Gs_TotpNewCode")) && Secret() == secret && Field(c, "DcTfa_Code").Text is null or "");

        Type(c, Field(c, "DcTfa_Code"), "123456");
        Click(c, "Gs_TotpRegister");
        Confirm(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Pump(800);
        c.Shot("totp-added");
        var sent = Requests(c);
        var address = "otpauth://totp/Proxmox%20VE%20-%20pve-lab%3Aalice%40pve?secret=" + secret;
        c.Check("맞는 코드", "같은 비밀 키로 고른 사용자에게 등록하고 서버 이름이 들어감", Text(sent[^1]),
            sent.Count == 2 && sent.All(r => r["path"].EndsWith("/access/tfa/alice@pve") && r["totp"].StartsWith(address) && r["type"] == "totp" && r["description"] == "TOTP" && !r.ContainsKey("password"))
            && sent[1]["value"] == "123456");

        // root@pam 이 아니면 서버가 내 암호를 요구한다
        await LoginAsAsync(c, "alice@pve");
        Click(c, "DcTfa_AddTotp");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
        ClearRequests(c);
        Type(c, Field(c, "DcTfa_Code"), "123456");
        Click(c, "Gs_TotpRegister");
        var blank = Requests(c).Count == 0;
        Type(c, Field(c, "DcUsers_MyPassword"), "wrong");
        Click(c, "Gs_TotpRegister");
        Confirm(c);
        c.WaitFor(() => SheetError(c).Contains("invalid credentials"));
        c.Pump(300);
        c.Shot("totp-password");
        var (refused, code) = (SheetError(c), Field(c, "DcTfa_Code").Text);
        Type(c, Field(c, "DcUsers_MyPassword"), "secret");
        Click(c, "Gs_TotpRegister");
        Confirm(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        var last = Requests(c)[^1];
        c.Check("다른 계정의 인증 앱", "암호 없이는 보내지 않고, 암호가 틀리면 코드는 그대로", $"보내지 않음 {blank} · {refused} · 코드 '{code}' · 보낸 암호 {last.ContainsKey("password")}",
            blank && !refused.Contains(L.T("Gs_TotpNewCode")) && code == "123456" && last["password"] == "secret" && last["path"].EndsWith("/access/tfa/alice@pve"));
        await LoginAsAsync(c, "root@pam");
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 만들기 마법사

    private static async Task CreateAsync(CheckContext c)
    {
        // VM — ISO 를 이름으로 찾고, 총 코어 수를 보며 적고, HA 에 넣는다
        await GuestChecks.OpenWizardAsync(c, "create-vm");
        Type(c, Field(c, "Wz_VmId"), "150");
        ClickAt(c, CheckBoxOf(c, "FormDialog_Advanced"));
        c.Pump(300);
        ClickAt(c, Visible<CheckBox>(c).First(b => LabelOfBox(b) == L.T("Bk_AddToHa")));
        c.Shot("create-ha");
        GuestChecks.NextTo(c, "Wz_Os");
        c.WaitFor(() => AllOf(c, "DeviceTable_Iso").Count > 1);
        var first = Field(c, "DeviceTable_Iso").Text;
        Click(c, "Wizard_Next");
        c.Pump(300);
        c.Shot("create-pick-iso");
        c.Check("ISO 가 여럿이면", "아무것이나 미리 고르지 않고, 고르기 전에는 넘어가지 않음", $"'{first}' · {GuestChecks.Step(c)} · {GuestChecks.Problems(c)}",
            first is null or "" && GuestChecks.Step(c) == L.T("Wz_Os") && GuestChecks.Problems(c).Contains(L.T("HwEd_CdPickIso")));
        var found = PickFrom(c, "DeviceTable_Iso", "nas:iso/virtio-win-0.1.262.iso", "create-find-iso", typed: "win");
        c.Check("ISO 찾기", "적은 글이 든 것만", found, found == "nas:iso/virtio-win-0.1.262.iso");
        Type(c, Field(c, "DeviceTable_Iso"), "netinst");
        Field(c, "DeviceTable_Iso").FindAncestorOfType<AutoCompleteBox>()!.IsDropDownOpen = false;
        Click(c, "Wizard_Next");
        c.Pump(300);
        c.Check("다 적지 않은 이름", "목록에서 고르라고 알림", GuestChecks.Problems(c), GuestChecks.Step(c) == L.T("Wz_Os") && GuestChecks.Problems(c).Contains(L.T("Gs_PickFromList")));
        var all = PickFrom(c, "DeviceTable_Iso", "local:iso/debian-12.12.0-amd64-netinst.iso", "create-all-iso");
        c.Check("목록 단추", "적은 글과 상관없이 모두", all, all.Contains("ubuntu") && all.Contains("virtio-win"));

        GuestChecks.NextTo(c, "Wz_Cpu");
        var before = Total(c);
        Type(c, Field(c, "HwEd_Sockets"), "2");
        Type(c, Field(c, "HwEd_Cores"), "4");
        c.Shot("create-cores");
        c.Check("총 코어 수", "적는 동안 바뀜", $"{before} → {Total(c)}", before == L.T("Gs_TotalCores", 1) && Total(c) == L.T("Gs_TotalCores", 8));
        GuestChecks.NextTo(c, "Wz_Confirm");
        c.Shot("create-confirm");
        c.Check("확인 단계", "HA 에 넣는 것도 보임", "", TextBlocks(c).Any(t => t.Text?.EndsWith("150 · " + L.T("Bk_AddToHa")) == true));
        ClearRequests(c);
        Click(c, "Wizard_Finish");
        c.WaitFor(() => Requests(c).Count > 0);
        var sent = Requests(c).Single();
        c.Check("HA 에 넣으며 만들기", "ha-managed=1 과 고른 ISO", Text(sent),
            sent["path"].EndsWith("/qemu") && sent["ha-managed"] == "1" && sent["ide2"] == "local:iso/debian-12.12.0-amd64-netinst.iso,media=cdrom" && sent["sockets"] == "2" && sent["cores"] == "4");
        c.WaitFor(() => c.Nav.CurrentPage?.Header as string == "150 · VM-150", 15000);
        await BackAsync(c);

        // CT — SSH 키를 파일에서
        await GuestChecks.OpenWizardAsync(c, "create-ct");
        Type(c, Field(c, "Wz_CtId"), "151");
        Type(c, Field(c, "Wz_SshKeys"), LaptopKey);
        LoadFile(c, "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1r\n-----END OPENSSH PRIVATE KEY-----\n");
        c.Shot("create-private-key");
        c.Check("개인 키 파일을 골랐을 때", "넣지 않고 공개 키를 고르라고 알림", $"{GuestChecks.Problems(c)} · '{Field(c, "Wz_SshKeys").Text}'",
            GuestChecks.Problems(c) == L.T("Gs_SshPrivateKey") && Field(c, "Wz_SshKeys").Text == LaptopKey);
        LoadFile(c, PhoneKey + "\n");
        c.Shot("create-ssh-keys");
        c.Check("키 파일 불러오기", "적어 둔 키 뒤에 이어 붙임", Field(c, "Wz_SshKeys").Text!.ReplaceLineEndings(" | "), Field(c, "Wz_SshKeys").Text == $"{LaptopKey}\n{PhoneKey}\n" && GuestChecks.Problems(c).Length == 0);
        Type(c, Field(c, "Wz_SshKeys"), $"{LaptopKey}\nmy key");
        Click(c, "Wizard_Next");
        c.Pump(300);
        c.Check("키가 아닌 줄", "그 단계에서 알림", GuestChecks.Problems(c), GuestChecks.Step(c) == L.T("Wz_General") && GuestChecks.Problems(c) == L.T("Gs_SshBadLine", "my key"));
        Type(c, Field(c, "Wz_SshKeys"), $"{LaptopKey}\n{PhoneKey}\n");
        GuestChecks.NextTo(c, "Wz_Template");
        c.WaitFor(() => AllOf(c, "Wz_Template").Count > 0);
        PickFrom(c, "Wz_Template", AllOf(c, "Wz_Template")[0], "create-find-template");
        GuestChecks.NextTo(c, "Wz_Confirm");
        ClearRequests(c);
        Click(c, "Wizard_Finish");
        c.WaitFor(() => Requests(c).Count > 0);
        sent = Requests(c).Single();
        c.Check("CT 만들기", "두 키를 보내고, 켜지 않은 HA 는 보내지 않음", Text(sent),
            sent["ssh-public-keys"] == $"{LaptopKey}\n{PhoneKey}\n" && !sent.ContainsKey("ha-managed") && !sent.ContainsKey("password"));
        c.WaitFor(() => c.Nav.CurrentPage?.Header as string == "151 · CT-151", 15000);
        await BackAsync(c);
    }

    private const string LaptopKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIB laptop";
    private const string PhoneKey = "ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAAB phone";

    /// <summary>만들기 화면의 확인란 이름은 글 상자로 들어 있다.</summary>
    private static string? LabelOfBox(CheckBox box) => (box.Content as TextBlock)?.Text;

    private static string? Total(CheckContext c) => TextBlocks(c).FirstOrDefault(t => t.Text?.StartsWith(L.T("Gs_TotalCores", "")[..2]) == true)?.Text;

    private static void LoadFile(CheckContext c, string text)
    {
        OpenPicker.Use(c.Window, text);
        Click(c, "FormDialog_LoadFile");
        c.Pump(300);
    }

    /// <summary>서버가 그 버전이라고 한다("0" 이면 원래대로).</summary>
    private static async Task UseVersionAsync(CheckContext c, string version)
    {
        c.Fake("version=" + version);
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    /// <summary>그 계정으로 로그인한 것으로 한다.</summary>
    internal static async Task LoginAsAsync(CheckContext c, string user)
    {
        c.Fake("login_as=" + user);
        await c.Wait(c.Session.Api.LoginAsync());
    }

    private static void OpenBoot(CheckContext c)
    {
        SelectRow(c, L.T("GuestSettingsWindow_09"));
        if (c.Desktop) Click(c, "Action_Edit");
        c.WaitFor(() => AppServices.Dialogs.Sheet is FormSheet);
        c.Pump(300);
    }
}

/// <summary>파일 고르기 창 흉내 — 이 글이 든 파일을 고른 것으로 한다(헤드리스에는 파일 고르기가 없다).</summary>
public class OpenPicker : DispatchProxy
{
    private static string _text = string.Empty;

    public static void Use(TopLevel top, string text)
    {
        _text = text;
        typeof(TopLevel).GetField("_storageProvider", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(top, Create<IStorageProvider, OpenPicker>());
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        return method!.Name switch
        {
            "get_" + nameof(IStorageProvider.CanOpen) => true,
            nameof(IStorageProvider.OpenFilePickerAsync) => Task.FromResult<IReadOnlyList<IStorageFile>>([Create<IStorageFile, OpenPicker>()]),
            nameof(IStorageFile.OpenReadAsync) => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(_text))),
            _ => null
        };
    }
}
