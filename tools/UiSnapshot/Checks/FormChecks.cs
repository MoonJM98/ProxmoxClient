using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>입력 창 — 서버가 거절하거나 변경 확인에서 취소해도 적은 값이 남고, 무엇이 바뀌는지 보고 확인한다.</summary>
public static class FormChecks
{
    private const string Secret = "S3cret-pass";

    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "alice@pve"));
        Refused(c);
        Edited(c);
        SecretHidden(c);
        await HomeAsync(c, home);
        await AskedAsync(c);
        await HomeAsync(c, home);
        await OutdatedAsync(c);
        await HomeAsync(c, home);
        await GoneAsync(c);
        await HomeAsync(c, home);
        await ScanHereAsync(c);
        await HomeAsync(c, home);
        if (c.Desktop) // 창은 휴대폰도 같다
        {
            await LateAnswerAsync(c);
            await HomeAsync(c, home);
        }

        await FieldsAsync(c);
        await GuestsAsync(c);
        if (!c.Desktop)
        {
            await LyingAsync(c);
            await NarrowAsync(c);
        }

        await ExpiredAsync(c); // 되돌릴 수 없어 맨 끝에
    }

    /// <summary>사용자 추가 — 창의 [추가]가 확인이라 다시 묻지 않는다. 거절되면 고쳐서 다시.</summary>
    private static void Refused(CheckContext c)
    {
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Type(c, Field(c, "DcUsers_UserName"), "carol");
        Type(c, Field(c, "DcUsers_InitialPassword"), Secret);
        Type(c, Field(c, "DcUsers_ConfirmPassword"), Secret);
        Type(c, Field(c, "Table_Email"), "carol@bad");
        ClearRequests(c);
        Click(c, "Action_Add");
        c.WaitFor(() => SheetErrors(c).Count > 1 || Dialogs.Current is not null);
        c.Shot("form-refused");
        c.Check("사용자 추가", "[추가]를 누르면 다시 묻지 않고 보냄", $"물음 {Dialogs.Current?.Message ?? "없음"} · 요청 {Requests(c).Count}개",
            Dialogs.Current is null && Requests(c).Count == 1);
        c.Check("서버가 거절", "창이 남고 그 칸 아래에 까닭", string.Join(" / ", SheetErrors(c)),
            SheetErrors(c).Any(p => p.Contains("valid email address")) && SheetErrors(c).Contains(L.T("FormDialog_FixFields"))
            && Field(c, "DcUsers_UserName").Text == "carol" && Field(c, "DcUsers_InitialPassword").Text == Secret);

        Type(c, Field(c, "Table_Email"), "carol@example.com");
        c.Check("고쳐 적으면", "그 칸의 붉은 글이 사라짐", string.Join(" / ", SheetErrors(c)), !SheetErrors(c).Any(p => p.Contains("valid email")));
        ClearRequests(c);
        c.Fake("form_hold=1");
        Click(c, "Action_Add");
        c.WaitFor(() => Visible<ProgressBar>(c).Any());
        c.Shot("form-sending");
        Dialogs.HandleBack(); // 보내는 중에는 닫히지 않는다
        c.Pump(100);
        var kept = Dialogs.Sheet is not null && !SubmitButton().IsEffectivelyEnabled;
        c.Fake("form_hold=0");
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Check("다시 보내기", "보내는 동안 잠겨 있다가 받아들이면 닫힘", $"보내는 중 잠김 {kept} · {Text(Requests(c).Single())}",
            kept && Requests(c).Single() is { } sent && sent["userid"] == "carol@pve" && sent["email"] == "carol@example.com");
        c.Pump(500);
    }

    /// <summary>고치기 — 바뀐 칸만 전 → 후로.</summary>
    private static void Edited(CheckContext c)
    {
        SelectRow(c, "alice@pve");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        Type(c, Field(c, "Table_Comment"), "담당 변경");
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("form-changes");
        var message = Dialogs.Current!.Message;
        c.Check("고친 칸", "바뀐 칸만 보임", message.Replace("\n", " / "),
            message.EndsWith($"\n\n{L.T("Table_Comment")}: 운영 담당 → 담당 변경"));
        Dialogs.Current.CancelCommand.Execute(null);
        c.Pump(200);
        Dialogs.HandleBack();
        c.Pump(300);
    }

    /// <summary>비밀번호 — 적었다는 것만 보이고 값은 감춘다.</summary>
    private static void SecretHidden(CheckContext c)
    {
        SelectRow(c, "alice@pve");
        Click(c, "DcUsers_Password");
        c.WaitFor(() => FieldOrNull(c, "DcUsers_NewPassword") is not null);
        Type(c, Field(c, "DcUsers_NewPassword"), Secret);
        Type(c, Field(c, "DcUsers_ConfirmPassword"), Secret);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Pump(200);
        var message = Dialogs.Current!.Message;
        c.Check("변경 확인의 비밀번호", "적었다는 것만 보임", message.Replace("\n", " / "),
            message.EndsWith($"{L.T("DcUsers_NewPassword")}: {L.T("FormChange_Entered")}") && !DialogTexts(c).Any(t => t?.Contains(Secret) == true));
        Dialogs.Current!.CancelCommand.Execute(null);
        c.Pump(200);
        var kept = FieldOrNull(c, "DcUsers_NewPassword")?.Text;
        c.Check("비밀번호 변경에서 취소", "적은 비밀번호가 남음", $"{kept?.Length ?? 0}자", kept == Secret);
        Dialogs.CloseSheet();
        c.Pump(300);
    }

    /// <summary>방화벽 규칙은 새로 더할 때도 무엇을 보내는지 보이고 묻는다.</summary>
    private static async Task AskedAsync(CheckContext c)
    {
        const string address = "POST /nodes/pve1/qemu/100/firewall/rules";
        await OpenAsync(c, 100, "firewall");
        Click(c, "Action_Add");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        Type(c, Field(c, "Table_Comment"), "웹 서버");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("form-confirm");
        var asked = Dialogs.Current!;
        c.Check("방화벽 규칙 추가", "보내기 전에 적은 값을 보이며 묻고, 요청 주소는 감춤", asked.Message.Replace("\n", " / "),
            asked.Message.Contains($"{L.T("Table_Comment")}: 웹 서버") && !DialogTexts(c).Any(t => t?.Contains("/firewall/rules") == true) && Requests(c).Count == 0);
        c.Window.GetVisualDescendants().OfType<ToggleButton>().First(b => b.Name == "DetailsButton").IsChecked = true;
        c.Pump(200);
        c.Shot("form-confirm-details");
        c.Check("변경 확인 [자세히]", "요청 주소가 보임", asked.Details ?? "-", DialogTexts(c).Contains(address));

        asked.CancelCommand.Execute(null);
        c.Pump(300);
        c.Check("변경 확인에서 취소", "보내지 않고 적은 값이 남음", $"요청 {Requests(c).Count}개, 설명 {FieldOrNull(c, "Table_Comment")?.Text}",
            Requests(c).Count == 0 && FieldOrNull(c, "Table_Comment")?.Text == "웹 서버");
        Dialogs.CloseSheet();
        c.Pump(300);
    }

    /// <summary>창을 연 사이 다른 곳에서 바뀐 설정 — 덮어쓰지 않고 알리며, 닫으면 목록을 다시 읽는다.</summary>
    private static async Task OutdatedAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenAsync(c, 100, "firewall");
        c.WaitFor(() => Visible<Control>(c).Any(x => x is DataGridRow or ListBoxItem { DataContext: TableRow }));
        ClickAt(c, Visible<Control>(c).First(x => x is DataGridRow or ListBoxItem { DataContext: TableRow }));
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        c.Fake("value=changed", "fw-digest");
        Type(c, Field(c, "Table_Comment"), "고친 설명");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetErrors(c).Count > 0);
        c.Shot("form-outdated");
        c.Check("그사이 바뀐 설정", "저장하지 않았다고 알리고 적은 값이 남음", string.Join(" / ", SheetErrors(c)),
            SheetErrors(c).Contains(L.T("FormDialog_Outdated")) && Field(c, "Table_Comment").Text == "고친 설명");
        Click(c, "Common_Cancel");
        c.WaitFor(() => HasText(c, "Digest_Changed"));
        c.Check("그대로 닫기", "목록을 다시 읽었다고 알림", HasText(c, "Digest_Changed") ? L.T("Digest_Changed") : "-", HasText(c, "Digest_Changed"));
        c.Fake("value=fwdigest1", "fw-digest");
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => Shows(c, "prod"));
        SelectRow(c, "prod");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "NodeNetwork_Mtu") is not null);
        Type(c, Field(c, "NodeNetwork_Mtu"), "1400");
        c.Fake("stale=1");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetErrors(c).Count > 0);
        Click(c, "Common_Cancel");
        Told("그사이 바뀐 SDN 을 고치다 닫기");
        c.Fake("stale=0");
        await HomeAsync(c, home);

        // 창 없이 바로 보내는 작업
        await OpenNodeAsync(c, "pve1", "NodeTab_Updates");
        Click(c, "NodeApt_Repositories");
        c.WaitFor(() => Shows(c, "enterprise.proxmox.com"));
        c.Fake("digest=stale");
        SelectRow(c, "enterprise.proxmox.com");
        Click(c, "NodeApt_Toggle");
        Confirm(c);
        Told("그사이 바뀐 APT 저장소 켜고 끄기");
        c.Shot("form-outdated-action");
        c.Fake("digest=-");

        void Told(string name)
        {
            c.WaitFor(() => HasText(c, "Digest_Changed"));
            var status = TextBlocks(c).FirstOrDefault(t => t.Text == L.T("Digest_Changed"));
            c.Check(name, "서버의 영어 글이 아니라 다시 읽었다고, 경고색으로", $"{status?.Text ?? "-"} · {status?.Foreground}",
                status is not null && Equals(status.Foreground, StatusChip.BrushOf(StatusLevel.Warning)));
        }
    }

    /// <summary>다른 것을 골라 사라진 칸 — 적혀 있던 값이 이제 해당하지 않는다고 확인 창에 보인다.</summary>
    private static async Task GoneAsync(CheckContext c)
    {
        Task<string> prepared;
        using (WriteConfirmation.Begin("준비", confirmed: true))
            prepared = c.Session.Api.Jobs.UpdateBackupJobAsync("backup-db-daily", new Dictionary<string, string> { ["mailto"] = "ops@example.com" });
        await c.Wait(prepared);
        await OpenDatacenterAsync(c, "GuestTab_Backup");
        c.WaitFor(() => Shows(c, "21:00"));
        SelectRow(c, "21:00");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "DcNotify_MailTo") is not null);
        Combo(c, "DcBackup_Selection").SelectedIndex = 0;
        Combo(c, "DcBackup_NotifyMode").SelectedIndex = 1;
        c.Pump(300);
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("form-gone");
        var asked = Dialogs.Current!.Message.Replace("\n", " / ");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        var sent = Text(Requests(c).Single());
        var gone = L.T("FormChange_Gone");
        c.Check("사라진 칸", "게스트와 받는 주소가 '해당 없음' — 받는 주소는 서버에 남아 '비움'이라고 하지 않는다", $"{asked} | {sent}",
            asked.Contains($"{L.T("DcBackup_Guests")}: 101  db-01") && asked.Contains($"→ {gone}") && asked.Contains($"{L.T("DcNotify_MailTo")}: ops@example.com → {gone}")
            && !asked.Contains(L.T("FormChange_Empty")) && !asked.Contains($"{L.T("DcBackup_MailWhen")}:") && sent.Contains("vmid") && !sent.Contains("mailto"));
    }

    /// <summary>저장소를 쓸 노드로 접속한 노드를 고른다 — '찾아볼 노드' 목록에는 그 이름이 없어도 고른 것이 풀리지 않는다.</summary>
    private static async Task ScanHereAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Storage");
        c.WaitFor(() => Shows(c, "local-lvm"));
        foreach (var type in new[] { "StorageType_Iscsi", "StorageType_Lvm" })
        {
            Click(c, "Action_Add");
            c.WaitFor(() => Dialogs.Sheet is not null);
            c.Pump(200);
            Combo(c, "Table_Type").SelectedItem = L.T(type);
            Click(c, "Common_Ok");
            c.WaitFor(() => HasText(c, "St_ScanNode"));
            c.Pump(300);
            ClickAt(c, CheckBoxNamed("pve1"));
            c.Shot("form-scan-here");
            var state = $"pve1 {CheckBoxNamed("pve1").IsChecked} · {Combo(c, "St_ScanNode").SelectedItem ?? "빈칸"}";
            c.Check($"접속한 노드에만 쓰기 — {L.T(type)}", "체크가 남고 찾아볼 노드는 접속한 노드", state, state == $"pve1 True · {L.T("St_ScanHere", "pve1")}");
            if (type == "StorageType_Lvm") break;

            Click(c, "Common_Cancel");
        }

        Type(c, Field(c, "Table_Id"), "here");
        Type(c, Field(c, "DcStorage_VolumeGroup"), "vg0");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        var sent = Requests(c).Single();
        c.Check("보낸 저장소", "nodes=pve1", Text(sent), sent.GetValueOrDefault("nodes") == "pve1");

        CheckBox CheckBoxNamed(string name) => Visible<CheckBox>(c).First(box => box.Content as string == name);
    }

    /// <summary>받을 게스트를 고르자마자 바꾼다 — 먼저 고른 게스트의 답이 늦게 와도 나중에 고른 게스트의 것으로 보낸다.</summary>
    private static async Task LateAnswerAsync(CheckContext c)
    {
        c.Fake("vmid=102&node=pve1", "main2");
        c.Fake("slow_config=101");
        await OpenAsync(c, 100, "hardware");
        Click(c, "GuestHardware_All");
        c.WaitFor(() => Shows(c, L.T("Hw_Disk", "scsi0")));
        SelectRow(c, L.T("Hw_Disk", "scsi0"));
        ClickMenu(c, "Hw_DiskMenu", "Hw_DiskReassign");
        c.WaitFor(() => HasText(c, "HwDisk_TargetGuest"));
        c.Pump(200);
        Combo(c, "HwDisk_TargetGuest").SelectedIndex = 0; // 101
        Combo(c, "HwDisk_TargetGuest").SelectedIndex = 1; // 102
        c.Pump(1500);
        var chosen = Combo(c, "HwDisk_TargetGuest").SelectedItem;
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        var sent = Requests(c).Single();
        c.Check("늦게 온 답", "102 로 보내며 digest 도 102 의 것(bbb)", $"{chosen} | {Text(sent)}",
            sent.GetValueOrDefault("target-vmid") == "102" && sent.GetValueOrDefault("target-digest") == "bbb");
        c.Fake("slow_config=0");
        c.Fake("vmid=102&node=pve2", "main2");
    }

    /// <summary>[추가]를 누르는 순간 세션이 끝나 있다 — 알린 뒤 창을 모두 닫고 로그인 화면으로.</summary>
    private static async Task ExpiredAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => Shows(c, "alice@pve"));
        Click(c, "Action_Add");
        c.WaitFor(() => FieldOrNull(c, "DcUsers_UserName") is not null);
        Type(c, Field(c, "DcUsers_UserName"), "late");
        Type(c, Field(c, "DcUsers_InitialPassword"), Secret);
        Type(c, Field(c, "DcUsers_ConfirmPassword"), Secret);
        var waiting = Dialogs.ShowSheetAsync(new TextBlock { Text = "기다리던 창" });
        c.Fake("", "expire");
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("form-expired");
        var asked = Dialogs.Current?.Title;
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ProfilesViewModel);
        c.Pump(500);
        c.Check("세션이 끝나면", "알리고, 열린 창 없이 로그인 화면", $"{asked} · {c.Nav.CurrentPage?.DataContext?.GetType().Name} · 창 {Dialogs.Sheet?.GetType().Name ?? "없음"} · 기다리던 창 {waiting.IsCompleted}",
            asked == L.T("Session_ExpiredTitle") && c.Nav.CurrentPage?.DataContext is ProfilesViewModel && !Dialogs.IsSheetOpen);
    }

    /// <summary>칸의 규칙 — 고르지 않은 필수 칸, 목록에 없는 지금 값, 다른 칸에 따라 보이는 칸, 숫자 범위.</summary>
    private static async Task FieldsAsync(CheckContext c)
    {
        var form = FormDialog.ShowAsync("칸", new List<FormField>
        {
            new() { Key = "mode", LabelKey = "Table_Mode", Kind = FormFieldKind.Choice, Choices = [("dhcp", "DHCP"), ("static", "Static")], Initial = "dhcp" },
            new() { Key = "address", LabelKey = "Table_Address", Required = true, VisibleWhen = v => v["mode"] == "static" },
            new() { Key = "storage", LabelKey = "Table_Storage", Kind = FormFieldKind.Choice, Choices = [("local", "local")], Initial = "old-nas" },
            new() { Key = "node", LabelKey = "Table_Node", Kind = FormFieldKind.Choice, Choices = [("pve1", "pve1"), ("pve2", "pve2")], Required = true },
            new() { Key = "count", LabelKey = "NodePower_MaxWorkers", Initial = "3", Number = new NumberRange(1, 10) }
        });
        c.Pump(300);
        c.Shot("form-fields");
        c.Check("목록에 없는 지금 값", "그대로 골라 두고 알림", $"{Combo(c, "Table_Storage").SelectedItem}",
            Combo(c, "Table_Storage").SelectedItem as string == L.T("FormDialog_NotInList", "old-nas"));
        c.Check("필수 고르기", "첫 항목을 대신 고르지 않음", $"{Combo(c, "Table_Node").SelectedItem ?? "없음"}", Combo(c, "Table_Node").SelectedItem is null);
        c.Check("필요 없는 칸", "보이지 않음", FieldOrNull(c, "Table_Address") is null ? "숨김" : "보임", FieldOrNull(c, "Table_Address") is null);

        Combo(c, "Table_Mode").SelectedIndex = 1;
        c.Pump(200);
        Type(c, Field(c, "NodePower_MaxWorkers"), "4a2");
        Click(c, "Common_Ok");
        c.Shot("form-problems");
        c.Check("확인하면", "빈 칸과 범위를 벗어난 수를 모두 알림", string.Join(" / ", SheetErrors(c)),
            SheetErrors(c).SequenceEqual([L.T("FormDialog_Required", L.T("Table_Address")), L.T("FormDialog_RequiredPick", L.T("Table_Node")),
                L.T("FormDialog_NumberRange", 1, 10)]) && Field(c, "NodePower_MaxWorkers").Text == "42");

        var count = Field(c, "NodePower_MaxWorkers");
        Type(c, count, "9");
        for (var i = 0; i < 3; i++) Key(c, PhysicalKey.ArrowUp);
        c.Check("위 화살표", "끝에서 멈춤", $"{count.Text}", count.Text == "10");
        Type(c, Field(c, "Table_Address"), "10.0.0.5");
        Combo(c, "Table_Node").SelectedIndex = 1;
        Combo(c, "Table_Mode").SelectedIndex = 0;
        c.Pump(200);
        Click(c, "Common_Ok");
        await c.Wait(form);
        c.Check("돌려준 값", "숨은 칸은 비어 있음", string.Join(" ", (form.Result ?? new Dictionary<string, string>()).Select(p => $"{p.Key}={p.Value}")),
            form.Result is { } v && v["address"] == "" && v["storage"] == "old-nas" && v["node"] == "pve2" && v["count"] == "10");
    }

    /// <summary>게스트 여럿 고르기 — 찾기·상태 거르기를 바꿔도 고른 것이 남고, 찾는 칸의 Enter 는 보내지 않는다.</summary>
    private static async Task GuestsAsync(CheckContext c)
    {
        var guests = c.Cluster.Guests.OrderBy(g => g.VmId).ToList();
        var form = FormDialog.ShowAsync("게스트", new List<FormField>
        {
            new()
            {
                Key = "vms", LabelKey = "NodePower_Guests", Kind = FormFieldKind.MultiChoice, Required = true, Guests = guests,
                Choices = guests.Select(g => ($"{g.VmId}", $"{g.VmId}  {g.Name}")).ToList()
            }
        });
        c.Pump(300);
        var picker = Visible<CheckPicker>(c).Single();
        var search = picker.GetVisualDescendants().OfType<TextBox>().First();
        Type(c, search, "dns");
        Key(c, PhysicalKey.Enter);
        var open = Dialogs.Sheet is not null;
        Click(c, "Picker_All");
        c.Shot("form-guests-search");
        c.Check("찾아서 고르기", "보이는 것만 고르고 Enter 로 보내지 않음", $"열림 {open} · {picker.Value}", open && picker.Value == "200");

        search.Clear();
        Click(c, "Cluster_FilterRunning");
        Click(c, "Picker_All");
        c.Shot("form-guests");
        var running = string.Join(",", guests.Where(g => g.IsRunning).Select(g => g.VmId));
        c.Check("실행 중 모두", "켜진 게스트만 번호 순", $"{picker.Value} (켜진 것 {running})", picker.Value == running);

        Click(c, "Cluster_FilterStopped");
        c.Shot("form-guests-hidden");
        c.Check("다른 것을 보는 동안", "고른 것이 남고 안 보이는 수를 알림", string.Join(" / ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("개") == true)),
            picker.Value == running && HasText(c, "Picker_CountHidden", 3, guests.Count, 3));
        Click(c, "Common_Ok");
        await c.Wait(form);
        c.Check("돌려준 게스트", running, form.Result?["vms"] ?? "취소됨", form.Result?["vms"] == running);
    }

    /// <summary>눕힌 휴대폰에 키보드가 뜨면 남는 높이가 단추 몇 줄뿐이다 — 그래도 적는 칸은 다 보인다.</summary>
    private static async Task LyingAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage!;
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().Single();
        var cut = new List<string>();
        Write("검색", home);
        foreach (var box in Visible<TextBox>(c)) box.Clear();

        var asked = Dialogs.PromptAsync("pve1", L.T("Connect_PasswordPrompt", "root@pam"), isPassword: true, checkLabel: L.T("Profile_RememberSecret"));
        c.Pump(300);
        Write("비밀번호", c.Window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "DialogCard"));
        Dialogs.HandleBack();
        await c.Wait(asked);

        await GuestChecks.OpenWizardAsync(c, "create-vm");
        Write("마법사", c.Nav.CurrentPage!);
        var left = AppServices.Navigator.PopAsync();
        Confirm(c); // 적은 것을 버릴지 묻는다
        await c.Wait(left);
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Users");
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Write("입력 창", Dialogs.Sheet!, () => Click(c, "Action_Add"));
        var refused = SheetErrors(c).Count;
        Click(c, "Common_Cancel");
        await HomeAsync(c, home);
        c.Check("눕힌 휴대폰에서 적기", "키보드가 떠도 적는 칸이 다 보이고, 입력 창의 [추가]도 누를 수 있음", $"잘린 칸 [{string.Join(", ", cut)}] · 붉은 글 {refused}개", cut.Count == 0 && refused > 0);

        void Write(string name, Visual root, Action? then = null)
        {
            var (width, height) = (c.Window.Width, c.Window.Height);
            foreach (var (wide, low, keyboard) in new[] { (844, 390, 200), (780, 360, 190) })
            {
                (c.Window.Width, c.Window.Height) = (wide, low);
                shell.ApplyKeyboardInset(keyboard);
                c.Pump(300);
                foreach (var (i, box) in root.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible).ToList().Index())
                {
                    Type(c, box, "1");
                    c.Pump(100);
                    if (!IsWhole(box)) cut.Add($"{name} {i + 1} {wide}x{low}");
                }

                c.Shot($"lying-{wide}-{name}");
            }

            then?.Invoke();
            shell.ApplyKeyboardInset(0);
            (c.Window.Width, c.Window.Height) = (width, height);
            c.Pump(300);
        }
    }

    /// <summary>좁은 휴대폰에서 글자를 키운 확인 창과 작업 시트 — 단추가 창 밖으로 나가면 답할 수 없고, 글자가 끊기면 켜기와 끄기가 같아 보인다.</summary>
    private static async Task NarrowAsync(CheckContext c)
    {
        var (home, width) = (c.Nav.CurrentPage!, c.Window.Width);
        c.Window.Width = 360;
        var cut = new List<string>();
        var asked = Dialogs.ConfirmAsync(L.T("Cert_NewTitle"), "pve1", L.T("Cert_Trust"));
        foreach (var percent in new[] { 100, 130, 170 })
        {
            TextScale.UserPercent = percent;
            c.Pump(300);
            cut.AddRange(c.Window.GetVisualDescendants().OfType<Button>().Where(b => b is { Name: "CancelButton" or "ConfirmButton" } && !IsWhole(b)).Select(b => $"{b.Content} {percent}%"));
        }

        c.Shot("ask-large-text");
        Dialogs.HandleBack();
        await c.Wait(asked);
        c.Check("좁은 화면의 확인 창", "글자를 키워도 두 단추가 다 보임", $"잘린 단추 [{string.Join(", ", cut)}]", cut.Count == 0);

        cut.Clear();
        await OpenAsync(c, 100, "backup");
        LookAt("web-01 주간");
        await HomeAsync(c, home);
        await OpenDatacenterAsync(c, "DcTab_Users");
        LookAt("root@pam");
        await HomeAsync(c, home);
        await OpenDatacenterAsync(c, "DcTab_Tfa");
        Click(c, "DcTfa_AddTotp");
        c.WaitFor(() => Dialogs.Sheet is not null);
        LookAt(null);
        Dialogs.HandleBack();
        await HomeAsync(c, home);
        await OpenAsync(c, 100, "firewall");
        Click(c, "DcFirewall_Log");
        LookAt(null);
        await HomeAsync(c, home);
        TextScale.UserPercent = 100;
        c.Window.Width = width;
        c.Check("좁은 화면의 작업 시트와 로그", "글자를 키워도 단추의 이름이 다 보임", $"끊긴 글자 [{string.Join(", ", cut)}]", cut.Count == 0);

        void LookAt(string? row)
        {
            TextScale.UserPercent = 100;
            c.Pump(300);
            if (row is not null) SelectRow(c, row);
            foreach (var percent in new[] { 100, 130, 170 })
            {
                TextScale.UserPercent = percent;
                c.Pump(300);
                cut.AddRange(DisplayAudit.CutLabels(c.Window).Select(x => $"{x} {percent}%"));
                c.Shot($"large-text-{percent}");
            }

            if (row is not null) Dialogs.HandleBack();
            c.Pump(300);
        }
    }

    private static DialogService Dialogs => AppServices.Dialogs;

    private static List<string?> DialogTexts(CheckContext c) =>
        [.. c.Window.GetVisualDescendants().OfType<SelectableTextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)];

    private static void Key(CheckContext c, PhysicalKey key)
    {
        c.Window.KeyPressQwerty(key, RawInputModifiers.None);
        c.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        c.Pump(100);
    }
}
