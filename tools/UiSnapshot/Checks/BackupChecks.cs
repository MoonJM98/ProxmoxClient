using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     백업·복원·삭제·이전·복제·가져오기 — 데이터를 지울 수 있는 작업이라 가짜 서버가 받은 요청 내용까지 본다.
///     환경 변수 ONLY=now,delete 처럼 쉼표로 일부만 돌릴 수 있다.
/// </summary>
public static class BackupChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Task>)[]
                 {
                     ("lists", ListsAsync), ("now", NowAsync), ("late", LateDefaultsAsync), ("kinds", OtherKindAsync), ("pbs", BackupToPbsAsync), ("restore", RestoreAsync),
                     ("stopped", StoppedAsync), ("limited", LimitedAsync), ("import", ImportAsync),
                     ("notes", NotesAsync), ("leave", LeaveAsync),
                     ("clone", CloneAsync), ("migrate", MigrateAsync), ("delete", DeleteAsync) // 게스트가 옮겨지거나 사라지므로 맨 뒤에
                 })
        {
            if (only is not null && !only.Contains(name)) continue;

            foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.Close();
            try
            {
                await check(c);
            }
            catch (Exception ex) // 한 묶음이 막혀도 나머지는 본다
            {
                c.Shot("stuck-" + name);
                Console.WriteLine(ex.StackTrace);
                c.Check(name, "끝까지 진행", $"{ex.GetType().Name}: {ex.Message}", false);
                while (AppServices.Dialogs.HandleBack()) c.Pump(200);
            }

            await HomeAsync(c, home);
        }
    }

    private static string Notice(CheckContext c) => Visible<NoticeBar>(c).FirstOrDefault()?.Text ?? string.Empty;

    /// <summary>줄을 골라 작업을 누른다 — PC 는 단추나 [더 보기] 메뉴, 휴대폰은 줄을 누르면 열리는 시트.</summary>
    private static void Act(CheckContext c, string row, string labelKey)
    {
        SelectRow(c, row);
        if (Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T(labelKey)) is { } button) ClickAt(c, button);
        else ClickMenu(c, "GuestLife_MoreMenu", labelKey);
    }

    /// <summary>화면을 거치지 않고 작업 하나를 끝까지 한다.</summary>
    private static async Task DoAsync(CheckContext c, Func<ProxmoxApiClient, Task<string>> start)
    {
        using var flow = WriteConfirmation.Begin("test", confirmed: true);
        var upid = start(c.Session.Api);
        await c.Wait(upid);
        await c.Wait(c.Session.Api.WaitTaskAsync(await upid));
        await c.Wait(c.Cluster.RefreshAsync(false));
    }

    // ---------------------------------------------------------------- 지금 백업

    private static async Task NowAsync(CheckContext c)
    {
        c.Fake("node=pve1&storage=pbs-main&type=pbs&content=backup", "storage");
        await OpenBackupNowAsync(c, 100);
        c.WaitFor(() => CanPrune(c));
        var rules = $"{L.T("StorageField_keep_last")} 3 · {L.T("StorageField_keep_weekly")} 2";
        c.Shot("now");
        c.Check("보관 규칙", "정리는 꺼진 채 저장소의 규칙을 보임", PruneHint(c),
            CheckBoxOf(c, "Bk_Prune").IsChecked == false && PruneHint(c) == L.T("Bk_PruneHint", rules) && Notice(c).Length == 0);

        var sent = Start(c, "now-confirm");
        c.Check("정리하지 않는 백업", "remove=0", sent, sent.Contains(" remove=0") && sent.Contains("storage=local "));

        ClickAt(c, CheckBoxOf(c, "Bk_Prune"));
        sent = Start(c, "now-prune-confirm", asked: rules);
        c.Check("정리하는 백업", "무엇이 지워지는지 묻고 remove=1", sent, sent.Contains(" remove=1"));

        Combo(c, "BackupWindow_03").SelectedIndex = 1;
        c.WaitFor(() => !CanPrune(c));
        c.Pump(300);
        sent = Start(c, "now-keep-all");
        c.Check("규칙이 없는 저장소로 바꿈", "정리 칸이 없고 remove=0", sent,
            !CanPrune(c) && sent.Contains(" remove=0") && sent.Contains("storage=pbs-main "));
        Combo(c, "BackupWindow_03").SelectedIndex = 0;
        c.WaitFor(() => CanPrune(c));
        c.Check("돌아오면", "정리는 다시 꺼져 있음", $"{CheckBoxOf(c, "Bk_Prune").IsChecked}", CheckBoxOf(c, "Bk_Prune").IsChecked == false);
        await BackAsync(c);

        c.Fake("bk_prune=keep-last%3D1");
        await OpenBackupNowAsync(c, 100);
        c.WaitFor(() => Notice(c).Length > 0);
        c.Shot("now-limit");
        var full = Notice(c);
        ClickAt(c, CheckBoxOf(c, "DcBackup_Protected"));
        var whenProtected = Notice(c);
        ClickAt(c, CheckBoxOf(c, "DcBackup_Protected"));
        ClickAt(c, CheckBoxOf(c, "Bk_Prune"));
        c.Check("보관 한도", "찼으면 알리고, 보호하거나 정리를 켜면 사라짐", $"{full} / '{whenProtected}' / '{Notice(c)}'",
            full == L.T("Bk_BackupLimit", 1) && whenProtected.Length == 0 && Notice(c).Length == 0);
        c.Fake("bk_prune=0");
    }

    /// <summary>느린 연결 — 늦게 온 기본값이 적어 둔 것을 덮지 않는다.</summary>
    private static async Task LateDefaultsAsync(CheckContext c)
    {
        c.Fake("bk_defaults_delay=3");
        await OpenBackupNowAsync(c, 100);
        var notes = Field(c, "DcBackup_NotesTemplate");
        Type(c, notes, "업그레이드 전 백업");
        c.Shot("late-defaults");
        var early = notes.Text;
        c.WaitFor(() => CanPrune(c), 10000);
        c.Fake("bk_defaults_delay=0");
        var late = notes.Text;
        Type(c, notes, "업그레이드 전 백업");
        c.Shot("late-defaults-read");
        c.Check("늦게 온 기본값", "적은 것이 저절로 바뀌지 않고, 다 읽으면 적을 수 있음", $"'{early}' → '{late}' → '{notes.Text}'",
            early == late && notes.Text == "업그레이드 전 백업");
        await BackAsync(c);
    }

    /// <summary>지운 CT 의 번호를 VM 이 다시 씀 — 남아 있는 CT 의 백업은 이 VM 의 백업이 아니다.</summary>
    private static async Task OtherKindAsync(CheckContext c)
    {
        var yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        var rest = $"&content=backup&vmid=101&size=324000000&ctime={yesterday.ToUnixTimeSeconds()}&notes=old-ct";
        c.Fake("node=pve1&storage=pbs-main&type=pbs&content=backup", "storage");
        c.Fake($"volid=local:backup/vzdump-lxc-101-{yesterday:yyyy_MM_dd-HH_mm_ss}.tar.zst&format=tar.zst{rest}", "volume");
        c.Fake($"volid=pbs-main:backup/ct/101/{yesterday:yyyy-MM-ddTHH:mm:ssZ}&format=pbs-ct{rest}", "volume");
        c.Fake("bk_prune=keep-last%3D2");
        await OpenAsync(c, 101, "backup");
        c.WaitFor(() => Notice(c).Length > 0);
        c.Shot("kinds");
        c.Check("같은 번호를 쓰던 CT 의 백업", "목록에 섞이지 않고 마지막 백업이 오래됐다고 알림", $"{Notice(c)} · {Rows(c).Count}줄",
            Notice(c).Contains(L.T("Guest2_BackupStale", 8)) && Rows(c).Count == 1 && !Shows(c, "old-ct"));
        Click(c, "BackupList_Now");
        c.WaitFor(() => CanPrune(c));
        c.Pump(500);
        var full = Shows(c, L.T("Bk_BackupLimit", 2));
        c.Check("CT 의 백업과 보관 한도", "서버처럼 이 VM 의 백업만 세어, 다 찼다고 하지 않음", $"백업 1개, 한도 2개, 다 찼다고 알림 {full}", !full);
        c.Fake("bk_prune=0");
        await BackAsync(c);

        // 저장소의 목록에는 함께 나온다 — 지금 VM 의 이름을 붙이지 않고, 정리할 때도 섞지 않는다
        c.Fake($"volid=local:backup/vzdump-lxc-101-2026_10_01-02_00_00.tar.zst&format=tar.zst&content=backup&vmid=101&size=324000000&ctime={DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeSeconds()}", "volume");
        c.Fake($"volid=local:backup/vzdump-qemu-101-2026_10_01-02_00_00.vma.zst&format=vma.zst&content=backup&vmid=101&size=8000000000&ctime={DateTimeOffset.UtcNow.AddDays(-31).ToUnixTimeSeconds()}", "volume");
        await OpenStorageAsync(c, "local", "GuestTab_Backup");
        c.WaitFor(() => Shows(c, "old-ct"));
        c.Shot("kinds-storage");
        var guests = Rows(c).Select(row => row.Source).Where(row => row["vmid"] == "101").Select(row => $"{row["volid"].Split('-')[1]} {row["guest"]}").Order().ToList();
        var gone = $"lxc 101 · {L.T("Bk_GuestNotListed")}";
        c.Check("저장소 목록의 게스트", "VM 의 백업에만 지금 이름, 지운 CT 의 백업은 목록에 없는 게스트", string.Join(" / ", guests),
            guests.SequenceEqual([gone, gone, "qemu 101 · db-01", "qemu 101 · db-01"]));
        Act(c, "db 백업", "Prune_Action");
        Type(c, Field(c, "StorageField_keep_last"), "1");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("kinds-prune");
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        var sent = Text(Requests(c).Single());
        c.Check("정리", "고른 백업과 같은 종류만 지운다", $"{asked.Replace("\n", " / ")} · {sent}",
            asked.Contains("vzdump-qemu-101-2026_10_01") && !asked.Contains("lxc") && sent.Contains(" vmid=101") && sent.Contains(" type=qemu"));
        await BackAsync(c);
    }

    /// <summary>백업 서버(PBS)로 지금 백업하기와 알림.</summary>
    private static async Task BackupToPbsAsync(CheckContext c)
    {
        c.Fake("node=pve1&storage=pbs-main&type=pbs&content=backup", "storage");
        c.Fake("node=pve2&storage=pbs-main&type=pbs&content=backup", "storage");
        c.Fake("bk_mailto=ops%40example.com");
        await OpenBackupNowAsync(c, 100);
        Combo(c, "BackupWindow_03").SelectedIndex = 1;
        c.WaitFor(() => !CanPrune(c));
        c.Check("9.3 전 서버의 VM", "압축은 잠기고, 변경 감지와 '보내지 않음'은 없음", Shown(c, "BackupWindow_09"),
            Shown(c, "BackupWindow_09") == L.T("BackupTab_CompressZstd") && !Combo(c, "BackupWindow_09").IsEnabled
            && !HasText(c, "DcBackup_PbsDetection") && Combo(c, "DcBackup_NotifyMode").ItemCount == 3);
        await BackAsync(c);

        c.Fake("bk_version=9.3.1");
        await c.Wait(c.Session.Api.GetVersionAsync());
        await OpenBackupNowAsync(c, 200);
        c.WaitFor(() => CanPrune(c));
        Combo(c, "BackupWindow_09").SelectedIndex = 3;
        Combo(c, "BackupWindow_03").SelectedIndex = 1;
        c.WaitFor(() => !CanPrune(c));
        Combo(c, "DcBackup_PbsDetection").SelectedIndex = 2;
        Combo(c, "DcBackup_NotifyMode").SelectedIndex = 3;
        c.Pump(300);
        c.Shot("pbs-ct");
        var sent = Start(c, "pbs-confirm");
        c.Check("CT 를 PBS 로", "zstd, 변경 감지, 알림 끔", sent,
            sent.Contains("storage=pbs-main ") && sent.Contains(" compress=zstd ") && sent.Contains(" pbs-change-detection-mode=metadata ")
            && sent.Contains(" notification-mode=none ") && !sent.Contains("mailto"));

        Combo(c, "BackupWindow_03").SelectedIndex = 0;
        c.WaitFor(() => CanPrune(c));
        Combo(c, "DcBackup_NotifyMode").SelectedIndex = 2;
        c.Pump(300);
        c.Shot("pbs-mail");
        c.Check("다른 저장소로 바꿈", "고른 압축으로 돌아오고, 메일이면 기본 주소가 채워짐", $"{Shown(c, "BackupWindow_09")} · {Field(c, "DcNotify_MailTo").Text}",
            Shown(c, "BackupWindow_09") == L.T("BackupTab_CompressGzip") && Combo(c, "BackupWindow_09").IsEnabled
            && Field(c, "DcNotify_MailTo").Text == "ops@example.com" && !HasText(c, "DcBackup_PbsDetection"));
        Type(c, Field(c, "DcNotify_MailTo"), "me@example.com");
        sent = Start(c, "pbs-mail-confirm");
        c.Check("메일로 알림", "받을 주소를 보내고 변경 감지는 보내지 않음", sent,
            sent.Contains(" compress=gzip ") && sent.Contains(" notification-mode=legacy-sendmail mailto=me@example.com ") && !sent.Contains("detection"));
        c.Fake("bk_version=9.0.10");
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    private static string Shown(CheckContext c, string labelKey) => (Combo(c, labelKey).SelectedItem as ComboBoxItem)?.Content as string ?? string.Empty;

    private static async Task OpenBackupNowAsync(CheckContext c, int vmid)
    {
        await OpenAsync(c, vmid, "backup");
        Click(c, "BackupList_Now");
        c.WaitFor(() => Combo(c, "BackupWindow_03").ItemCount > 0);
    }

    private static bool CanPrune(CheckContext c) => Visible<CheckBox>(c).Any(b => b.Content as string == L.T("Bk_Prune"));

    private static string PruneHint(CheckContext c) => ((TextBlock)((Panel)CheckBoxOf(c, "Bk_Prune").Parent!).Children[^1]).Text ?? string.Empty;

    /// <summary>백업을 시작해 끝까지 기다리고, 보낸 요청을 돌려준다. asked 는 확인 창에 있어야 할 글.</summary>
    private static string Start(CheckContext c, string shot, string? asked = null)
    {
        ClearRequests(c);
        Click(c, "BackupWindow_12");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot(shot);
        var message = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => HasText(c, "Guest2_BackupDone"), 15000);
        return asked is null || message.Contains(asked) ? Text(Requests(c).Single()) + " " : $"확인 글에 '{asked}' 이(가) 없음: {message}";
    }

    // ---------------------------------------------------------------- 백업 목록

    private const string KeyId = "64:d3:ff:3a:50:38:53:5a";

    private static async Task ListsAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Tab");
        c.WaitFor(() => Shows(c, FirstLine));
        c.Shot("lists-files");
        c.Check("파일 백업만 있으면", "검증·암호화 열이 없음", "", !Shows(c, L.T("Bk_Verification")) && !Shows(c, L.T("Bk_Encryption")));
        await BackAsync(c);

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        c.Fake("node=pve1&storage=pbs-main&type=pbs&content=backup", "storage");
        FakePbs(c, 100, now - 180000, null);
        FakePbs(c, 100, now - 7200, "failed", $"&encrypted={KeyId}:51:2b:80");
        FakePbs(c, 100, now - 93600, "ok", "&encrypted=1&protected=1");
        FakePbs(c, 150, now - 3600, "ok");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Tab");
        c.WaitFor(() => Shows(c, "pbs-failed"));
        c.Shot("lists-guest");
        c.Check("백업 서버의 백업", "검증 결과가 셋으로 나뉘어 보임", "",
            HasText(c, "Bk_Verify_ok") && HasText(c, "Bk_Verify_failed") && HasText(c, "Bk_Verify_none") && (!c.Desktop || HasText(c, "Bk_Encryption")));
        var details = new[]
        {
            L.T("Bk_VerifiedAt", L.T("Bk_Verify_failed"), TableFormats.EpochMinutes($"{now - 7200 + 600}")), L.T("Bk_EncryptedWith", KeyId)
        };
        c.Check("자세한 값", c.Desktop ? "툴팁에 검증한 시각과 키" : "시트에 검증한 시각과 키", string.Join(" / ", details), ShowsDetails(c, details));

        OpenRestore(c, "pbs-failed");
        c.Shot("lists-restore-failed");
        c.Check("검증에 실패한 백업 복원", "창 위에 경고", "", Shows(c, L.T("Bk_VerifyFailedText")));
        AppServices.Dialogs.HandleBack();
        OpenRestore(c, "pbs-ok");
        c.Check("검증된 백업 복원", "경고 없음", "", !Shows(c, L.T("Bk_VerifyFailedText")));
        AppServices.Dialogs.HandleBack();
        await BackAsync(c);

        foreach (var storage in new[] { "local", "pbs-main" })
        {
            await OpenStorageAsync(c, storage, "GuestTab_Backup");
            c.WaitFor(() => Rows(c).Count > 0);
            c.Pump(300);
            c.Shot("lists-storage-" + storage);
            var times = Rows(c).Select(row => row.Source["ctime"]).ToList();
            c.Check($"저장소 {storage} 의 백업", "최신순이고 게스트 이름이 보임", string.Join(", ", Rows(c).Select(row => $"{row["ctime"]} {row["guest"]}")),
                times.SequenceEqual(times.OrderByDescending(long.Parse)) && Shows(c, "100 · web-01") && Shows(c, "150 · " + L.T("Bk_GuestNotListed")));
            await BackAsync(c);
        }

        c.Fake("bk_guests_fail=1");
        await OpenStorageAsync(c, "pbs-main", "GuestTab_Backup");
        c.WaitFor(() => Rows(c).Count > 0);
        c.Check("게스트 목록을 읽지 못함", "번호만", string.Join(", ", Rows(c).Select(row => row["guest"])), Rows(c).All(row => row["guest"] == row.Source["vmid"]));
        c.Fake("bk_guests_fail=0");
        await BackAsync(c);
        await c.Wait(c.Cluster.RefreshAsync(false));
    }

    /// <summary>백업 서버의 백업 하나 — 만든 뒤 10분에 검증했다.</summary>
    private static void FakePbs(CheckContext c, int vmid, long time, string? state, string more = "")
    {
        var verification = state is null ? "" : "&verification=" + Uri.EscapeDataString(
            $$"""{"state": "{{state}}", "upid": "UPID:pbs:00000A3B:00000C4D:00000002:{{time + 600:X8}}:verificationjob:main:root@pam:"}""");
        c.Fake($"volid=pbs-main:backup/vm/{vmid}/{DateTimeOffset.FromUnixTimeSeconds(time):yyyy-MM-ddTHH:mm:ssZ}&content=backup&format=pbs-vm" +
               $"&vmid={vmid}&size=34359738368&ctime={time}&notes=pbs-{state ?? "none"}{verification}{more}", "volume");
    }

    private static List<TableRow> Rows(CheckContext c)
    {
        var items = c.Desktop ? Visible<DataGrid>(c).First().ItemsSource : Visible<ListBox>(c).First(list => list.Classes.Contains("cards")).ItemsSource;
        return [.. items!.OfType<TableRow>()];
    }

    /// <summary>검증 실패 줄의 자세한 값 — PC 는 칸에 마우스를 올리고, 휴대폰은 시트를 연다.</summary>
    private static bool ShowsDetails(CheckContext c, string[] details)
    {
        if (!c.Desktop)
        {
            SelectRow(c, "pbs-failed");
            c.Shot("lists-details");
            var shown = details.All(detail => TextBlocks(c).Any(t => t.Text == detail));
            AppServices.Dialogs.HandleBack();
            c.Pump(300);
            return shown;
        }

        var row = Visible<DataGridRow>(c).First(r => (r.DataContext as TableRow)?["notes"] == "pbs-failed");
        return new[] { "Bk_Verify_failed", "Bk_Encrypted" }.Zip(details).All(cell =>
        {
            var text = row.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == L.T(cell.First));
            c.Window.MouseMove(text.TranslatePoint(new Point(4, 4), c.Window)!.Value);
            c.Pump(700);
            c.Shot("lists-details-" + cell.First);
            return ToolTip.GetTip(text) as string == cell.Second;
        });
    }

    // ---------------------------------------------------------------- 메모·보호·백업 삭제

    private const string FirstLine = "web-01 주간";
    private const string Notes = FirstLine + "\n디스크를 바꾸기 전에 만든 백업\n\n12월까지 지우지 말 것";

    private static async Task NotesAsync(CheckContext c)
    {
        const string volume = "/content/local:backup/vzdump-qemu-100-2026_11_03-02_00_00.vma.zst ";
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Tab");
        c.WaitFor(() => Shows(c, FirstLine));
        ClearRequests(c);
        OpenNotes(c, "notes");
        Click(c, "Common_Ok");
        c.Pump(500);
        c.Check("그대로 두고 확인", "아무것도 보내지 않음", $"{Requests(c).Count}건", Requests(c).Count == 0 && AppServices.Dialogs.Current is null);

        var sent = SaveNotes(c, Notes + "\n다른 건물에도 있음");
        c.Check("메모 고치기", "여러 줄 그대로, 보호는 보내지 않음", sent, sent.EndsWith(volume + "notes=" + Notes + "\n다른 건물에도 있음"));

        Allows(c, "보호된 백업", FirstLine, "Action_Delete", "Bk_DeleteBlocked", "notes-protected");
        sent = Toggle(c, "Bk_ProtectOff", "notes-unprotect");
        c.Check("보호 끄기", "protected 만 보냄", sent, sent.EndsWith(volume + "protected=0"));
        Allows(c, "보호를 끈 백업", FirstLine, "Action_Delete", null, "notes-unprotected");
        sent = Toggle(c, "Bk_ProtectOn", "notes-protect");
        c.Check("보호 켜기", "protected 만 보냄", sent, sent.EndsWith(volume + "protected=1"));

        c.Fake("bk_volume_fail=1");
        Act(c, FirstLine, "NodeTab_Notes");
        c.WaitFor(() => Shows(c, "connection refused"));
        c.Shot("notes-unread");
        c.Check("메모를 읽지 못함", "창을 열지 않고 까닭을 보임", "", !AppServices.Dialogs.IsSheetOpen && Shows(c, "connection refused"));
        c.Fake("bk_volume_fail=0");

        sent = SaveNotes(c, string.Empty);
        c.Check("메모 지우기", "빈 메모를 보냄", sent, sent.EndsWith(volume + "notes="));
        await BackAsync(c);

        // 저장소 화면의 목록도 같다
        await OpenStorageAsync(c, "local", "GuestTab_Backup");
        c.WaitFor(() => Shows(c, "db 백업"));
        sent = Toggle(c, "Bk_ProtectOn", "notes-storage-protect", "db 백업");
        c.Check("저장소 화면에서 보호", "protected 만 보냄", sent, sent.EndsWith("vzdump-qemu-101-2026_10_28-02_00_00.vma.zst protected=1"));
        Allows(c, "보호된 백업", "db 백업", "Action_Delete", "Bk_DeleteBlocked", "notes-storage");
        Toggle(c, "Bk_ProtectOff", "notes-storage-unprotect", "db 백업");
        ClearRequests(c);
        Act(c, "db 백업", "Action_Delete");
        Confirm(c);
        c.WaitFor(() => HasText(c, "BackupList_Deleted"), 15000);
        c.Check("백업 삭제", "지운 백업이 목록에서 빠짐", string.Join(" → ", Requests(c).Select(Text)),
            Requests(c).Single()["method"] == "DELETE" && !Shows(c, "db 백업"));
        await BackAsync(c);
    }

    private static void OpenNotes(CheckContext c, string shot)
    {
        Act(c, FirstLine, "NodeTab_Notes");
        c.WaitFor(() => FieldOrNull(c, "NodeTab_Notes") is not null);
        c.Shot(shot);
        var text = Field(c, "NodeTab_Notes").Text ?? string.Empty;
        c.Check("메모 창", "첫 줄이 아니라 전체를 보임", text.Replace("\n", " / "), text == Notes);
    }

    private static string SaveNotes(CheckContext c, string text)
    {
        ClearRequests(c);
        Act(c, FirstLine, "NodeTab_Notes");
        c.WaitFor(() => FieldOrNull(c, "NodeTab_Notes") is not null);
        Field(c, "NodeTab_Notes").Text = text;
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasText(c, "BackupList_Saved"));
        return Text(Requests(c).Single());
    }

    private static string Toggle(CheckContext c, string labelKey, string shot, string row = FirstLine)
    {
        ClearRequests(c);
        Act(c, row, labelKey);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot(shot);
        Confirm(c);
        c.WaitFor(() => HasText(c, labelKey + "Done"));
        return Text(Requests(c).Single());
    }

    /// <summary>고른 줄에 할 수 있는 작업인지 — 못 하면(blocked) 단추가 꺼져 있고 까닭이 보인다. 휴대폰은 시트에 단추가 없다.</summary>
    private static void Allows(CheckContext c, string name, string row, string action, string? blocked, string shot)
    {
        SelectRow(c, row);
        c.Shot(shot);
        var button = Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T(action));
        var tip = button is null ? null : ToolTip.GetTip(button) as string;
        c.Check(name, $"[{L.T(action)}] {(blocked is null ? "할 수 있음" : "할 수 없음")}", $"{button?.IsEnabled} · {tip}",
            blocked is null ? button is { IsEnabled: true } : c.Desktop ? button is { IsEnabled: false } && tip == L.T(blocked) : button is null);
        if (!c.Desktop) AppServices.Dialogs.HandleBack();
        c.Pump(300);
    }

    // ---------------------------------------------------------------- 복원

    private static async Task RestoreAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Tab");
        OpenRestore(c, FirstLine);
        c.Shot("restore-vm");
        c.Check("VM 저장소", "백업 당시 저장소가 이름과 함께 기본", $"{Picked(c)}", Picked(c) == L.T("Bk_OriginalStorages", "local-lvm"));
        AppServices.Dialogs.HandleBack();

        c.Fake("bk_config_storage=old-ssd");
        c.Fake("node=pve1&storage=new-ssd&type=zfspool&content=images,rootdir", "storage");
        OpenRestore(c, FirstLine);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("restore-vm-gone");
        c.Check("없어진 저장소", "이름을 알리고 고르기 전에는 보내지 않음", $"{Picked(c)} · {string.Join(" / ", SheetErrors(c))}",
            HasText(c, "Bk_OriginalStorageGone", "old-ssd") && Picked(c) is null && HasText(c, "FormDialog_RequiredPick", L.T("Table_Storage")));
        Combo(c, "Table_Storage").SelectedIndex = 0;
        var sent = Restored(c);
        c.Check("골라서 복원", "고른 저장소를 보냄", sent, sent.Contains("/pve1/qemu ") && sent.Contains(" storage=local-lvm"));
        await BackAsync(c);

        c.Fake("bk_config_storage=local-lvm");
        c.Fake("bk_config_fail=1");
        OpenRestore(c, FirstLine);
        c.Check("백업 안의 설정을 읽지 못함", "그대로 복원할 수 있음", $"{Picked(c)}", Picked(c) == L.T("BackupList_OriginalStorage"));
        sent = Restored(c);
        c.Check("백업 당시 저장소로", "storage 를 보내지 않음", sent, !sent.Contains("storage="));
        await BackAsync(c);
        c.Fake("bk_config_fail=0");

        c.Fake("bk_hidden_vmid=150");
        OpenRestore(c, FirstLine);
        Type(c, Field(c, "BackupList_TargetId"), "150");
        ClickAt(c, CheckBoxOf(c, "BackupList_StartAfter"));
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("restore-id-in-use");
        c.Check("보이지 않는 게스트의 번호", "보내지 않고 창에 알리며 고른 값이 남음", $"{SheetError(c)} · 요청 {Requests(c).Count}건",
            SheetError(c).Contains("150") && Requests(c).Count == 0 && CheckBoxOf(c, "BackupList_StartAfter").IsChecked == true);
        AppServices.Dialogs.HandleBack();
        c.Pump(400);
        await BackAsync(c);

        // 복원하면서 바꾸기
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Tab");
        OpenRestore(c, FirstLine);
        ShowAdvanced(c);
        c.Pump(200);
        c.Shot("restore-changes");
        var kept = Placeholders(c, "MainWindow_40", "HwEd_Cores", "HwEd_Sockets", "HwEd_MemoryMiB");
        Type(c, Field(c, "MainWindow_40"), "web_copy");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Check("백업에 든 값", "칸 안에 흐리게 보이고, 틀린 이름은 보내지 않음", $"{kept} · 요청 {Requests(c).Count}건",
            kept == "web-01, 4, 1, 4096" && Requests(c).Count == 0 && HasText(c, "Guest2_BadName"));
        Type(c, Field(c, "MainWindow_40"), "web-copy");
        Type(c, Field(c, "HwEd_Cores"), "2");
        Type(c, Field(c, "HwEd_MemoryMiB"), "2048");
        ClickAt(c, CheckBoxOf(c, "Bk_AddToHa"));
        sent = Restored(c);
        c.Check("바꿔서 복원", "적은 것과 ha-managed 만 보냄", sent,
            sent.EndsWith(" name=web-copy cores=2 memory=2048 ha-managed=1") && !sent.Contains("sockets") && !sent.Contains("identity"));
        await BackAsync(c);
        await BackAsync(c);

        // CT — 저장소를 비우면 서버가 local 에 만들려 한다
        c.Fake($"volid=nas:backup/vzdump-lxc-200-2026_11_05-02_00_00.tar.zst&content=backup&vmid=200&size=512000000&format=tar.zst&notes=ct-last&ctime={DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3600}", "volume");
        await OpenAsync(c, 200, "backup");
        Click(c, "BackupList_Tab");
        OpenRestore(c, "ct-last");
        c.Shot("restore-ct");
        c.Check("CT 저장소", "루트 디스크가 있던 저장소가 골라져 있음", $"{Picked(c)}", Picked(c)?.StartsWith("local-lvm (") == true && HasText(c, "Bk_RestoreCtStorageHint"));
        kept = Placeholders(c, "Wz_Hostname", "HwEd_Cores", "HwEd_MemoryMiB");
        c.Check("CT 백업에 든 값", "호스트 이름·코어·메모리, 소켓은 없음", kept, kept == "dns, 1, 512" && FieldOrNull(c, "HwEd_Sockets") is null);

        FakeConfig(c, 200, "mp2=/mnt/bind,mp=/bind");
        Type(c, Field(c, "BackupList_TargetId"), "200");
        var warning = Overwrite(c, "restore-ct-overwrite");
        c.Check("CT 덮어쓰기", "지워질 마운트 지점을 보이고, 호스트 폴더는 뺌", warning.Replace("\n", " / "),
            warning.Contains(L.T("Bk_OverwriteMounts") + "\nmp0 · nas:200/vm-200-disk-1.raw · /mnt/data\nmp1 · local-lvm:vm-200-disk-2 · /srv/logs") && !warning.Contains("/bind"));
        c.Fake("bk_guest_config_fail=200");
        Click(c, "Common_Ok");
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("restore-ct-overwrite-unread");
        c.Check("CT 설정을 읽지 못함", "무엇이 지워질지 몰라 묻지 않고 까닭을 알림", SheetError(c),
            SheetError(c).Contains("Permission check failed") && FieldOrNull(c, "Action_TypeToConfirm") is null);
        c.Fake("bk_guest_config_fail=0");

        OpenOverwrite(c);
        c.Check("9.3 전 서버", "고유 ID 를 묻지 않음", "", !HasCheckBox(c, "Bk_AllowOtherGuest"));
        sent = Overwritten(c);
        c.Check("CT 덮어써서 복원", "저장소를 늘 보냄", sent,
            sent.Contains("/pve2/lxc ") && sent.Contains(" storage=local-lvm") && sent.Contains(" restore=1") && sent.Contains(" force=1") && !sent.Contains("unique") && !sent.Contains("identity"));
        await BackAsync(c);

        // 9.3 — 다른 게스트의 백업이면 허용한다고 알려야 덮어쓴다
        c.Fake("bk_version=9.3.1");
        await c.Wait(c.Session.Api.GetVersionAsync());
        c.Fake("vmid=200&uid=fail", "uid");
        OpenRestore(c, "ct-last");
        Type(c, Field(c, "BackupList_TargetId"), "200");
        OpenOverwrite(c);
        c.Check("고유 ID 를 읽지 못함", "허용 칸만 꺼진 채 보임", "", CheckBoxOf(c, "Bk_AllowOtherGuest").IsChecked == false && !HasText(c, "Bk_OtherGuest"));
        Click(c, "Common_Cancel");
        c.WaitFor(() => FieldOrNull(c, "BackupList_TargetId") is not null);

        c.Fake("vmid=200&uid=11111111-2222-4333-8444-555555555555", "uid");
        OpenOverwrite(c);
        ClearRequests(c);
        Type(c, Field(c, "Action_TypeToConfirm"), "dns");
        Submit(c);
        c.Pump(300);
        c.Shot("restore-other-guest");
        c.Check("다른 게스트의 백업", "까닭을 알리고, 허용하기 전에는 보내지 않음", $"{SheetError(c)} · 요청 {Requests(c).Count}건",
            Shows(c, L.T("Bk_OtherGuestText")) && SheetError(c) == L.T("Bk_AllowOtherGuestNeeded") && Requests(c).Count == 0);
        ClickAt(c, CheckBoxOf(c, "Bk_AllowOtherGuest"));
        sent = Overwritten(c);
        c.Check("허용하고 복원", "allow-identity-mismatch=1", sent, sent.Contains(" force=1") && sent.EndsWith(" allow-identity-mismatch=1"));
        await BackAsync(c);

        c.Fake($"vmid=200&uid={CtBackupUid}", "uid");
        OpenRestore(c, "ct-last");
        Type(c, Field(c, "BackupList_TargetId"), "200");
        OpenOverwrite(c);
        c.Check("같은 게스트의 백업", "묻지 않음", "", !HasCheckBox(c, "Bk_AllowOtherGuest"));
        sent = Overwritten(c);
        c.Check("같은 게스트로 복원", "allow-identity-mismatch 를 보내지 않음", sent, sent.Contains(" force=1") && !sent.Contains("identity"));
        await BackAsync(c);
        c.Fake("bk_version=9.0.10");
        await c.Wait(c.Session.Api.GetVersionAsync());
        await DoAsync(c, api => api.StartGuestAsync("pve2", ResourceKind.Lxc, 200)); // 덮어쓰느라 껐다
    }

    private const string CtBackupUid = "9b3c0f3e-5f0a-4d2b-8a3e-2f6f8d1c7a11"; // 가짜 서버의 CT 백업에 든 값

    private static string Placeholders(CheckContext c, params string[] labelKeys) => string.Join(", ", labelKeys.Select(key => Field(c, key).PlaceholderText));

    private static void OpenOverwrite(CheckContext c)
    {
        Click(c, "Common_Ok");
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
    }

    /// <summary>이름을 적고 덮어쓴다 — 보낸 복원 요청을 돌려준다(앞에 끄기 요청이 있을 수 있다).</summary>
    private static string Overwritten(CheckContext c)
    {
        ClearRequests(c);
        Type(c, Field(c, "Action_TypeToConfirm"), "dns");
        Submit(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel, 15000);
        return Text(Requests(c).Last());
    }

    private static void OpenRestore(CheckContext c, string row)
    {
        c.WaitFor(() => Shows(c, row));
        Act(c, row, "BackupList_Restore");
        c.WaitFor(() => FieldOrNull(c, "BackupList_TargetId") is not null);
    }

    private static string? Picked(CheckContext c) => Combo(c, "Table_Storage").SelectedItem as string;

    /// <summary>복원을 시작하고 보낸 요청을 돌려준다 — 진행 로그가 열린다.</summary>
    private static string Restored(CheckContext c)
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        return Text(Requests(c).Single());
    }

    /// <summary>덮어쓰기 확인 창의 경고 — 읽고 취소한다.</summary>
    private static string Overwrite(CheckContext c, string shot)
    {
        OpenOverwrite(c);
        c.Shot(shot);
        var warning = TextBlocks(c).First(t => t.Text?.Contains(L.T("Guest2_OverwriteText")) == true).Text!;
        Click(c, "Common_Cancel");
        c.WaitFor(() => FieldOrNull(c, "BackupList_TargetId") is not null);
        return warning;
    }

    // ---------------------------------------------------------------- 끄고 나서 거절

    /// <summary>켜진 게스트를 덮어쓰거나 지울 때 — 보호됐으면 끄기 전에 알리고, 끈 뒤에 거절되면 꺼져 있다고 알린다.</summary>
    private static async Task StoppedAsync(CheckContext c)
    {
        FakeConfig(c, 100, "protection=1");
        var isProtected = L.T("Bk_GuestProtected", 100, "web-01");
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Tab");
        OpenRestore(c, FirstLine);
        Type(c, Field(c, "BackupList_TargetId"), "100");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => SheetError(c).Length > 0 || FieldOrNull(c, "Action_TypeToConfirm") is not null);
        c.Shot("protected-restore");
        c.Check("보호된 게스트 덮어쓰기", "묻지도 끄지도 않고 까닭을 알림", $"{SheetError(c)} · 요청 {Requests(c).Count}건",
            SheetError(c) == isProtected && Requests(c).Count == 0 && FieldOrNull(c, "Action_TypeToConfirm") is null);
        while (AppServices.Dialogs.IsSheetOpen && AppServices.Dialogs.HandleBack()) c.Pump(300);
        await BackAsync(c);

        await OpenAsync(c, 100, "summary");
        ClickMenu(c, "GuestLife_MoreMenu", "GuestLife_Delete");
        c.Pump(500);
        c.Shot("protected-delete");
        c.Check("보호된 게스트 삭제", "끌지 묻지 않고 까닭을 알림", $"{AppServices.Dialogs.Current?.Message}", AppServices.Dialogs.Current is null && Shows(c, isProtected));
        AppServices.Dialogs.HandleBack();
        await BackAsync(c);
        FakeConfig(c, 100, "protection=0");

        c.Fake("bk_refuse=100");
        await OpenDeleteAsync(c, 100);
        Type(c, Field(c, "Action_TypeToConfirm"), "web-01");
        ClearRequests(c);
        Submit(c);
        c.WaitFor(() => SheetError(c).Length > 0, 15000);
        c.Shot("stopped-refused");
        c.Check("끈 뒤에 거절", "까닭과 함께 꺼져 있다고 알림", $"{SheetError(c).Replace("\n", " / ")} · {string.Join(" → ", Requests(c).Select(r => r["path"]))}",
            SheetError(c).Contains("VM is locked (backup)") && SheetError(c).EndsWith(L.T("Bk_LeftStopped", 100, "web-01")) && Requests(c).Count == 2);
        AppServices.Dialogs.HandleBack();
        c.Fake("bk_refuse=0");
        await BackAsync(c);
        await DoAsync(c, api => api.StartGuestAsync("pve1", ResourceKind.Qemu, 100));
    }

    /// <summary>권한이 모자란 사용자 — 서버는 볼 수 없는 백업을 알리지 않고 뺀다. 새로 만들 수 없어도 원래 게스트에는 덮어쓸 수 있다.</summary>
    private static async Task LimitedAsync(CheckContext c)
    {
        await Restore2Checks.UsePrivilegesAsync(c, "VM.Audit,VM.Backup,Datastore.Audit");
        var unknown = $"{L.T("Common_Unknown")} · {L.T("Rs_NeedsPrivilege", "Datastore.AllocateSpace")}";
        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => Shows(c, L.T("Common_Unknown")) || Shows(c, L.T("Common_None")));
        c.Shot("limited-summary");
        CheckUnknown("요약의 마지막 백업");
        await BackAsync(c);
        await OpenAsync(c, 100, "backup");
        c.Pump(800);
        c.Shot("limited-list");
        CheckUnknown("백업 화면");
        c.Check("백업 화면의 알림", "백업이 없다고 하지 않음", Notice(c), Notice(c).Length == 0);
        await BackAsync(c);
        if (!c.Desktop)
        {
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
            c.WaitFor(() => Shows(c, L.T("Common_Unknown")) || Shows(c, L.T("Common_None")));
            c.Shot("limited-detail");
            c.Check("휴대폰 상세의 마지막 백업", "알 수 없음과 필요한 권한", "", HasText(c, "Common_Unknown") && HasText(c, "Rs_NeedsPrivilege", "Datastore.AllocateSpace"));
            await BackAsync(c);
        }

        await Restore2Checks.UsePrivilegesAsync(c, "VM.Audit,VM.Backup,VM.PowerMgmt,Datastore.Audit,Datastore.AllocateSpace");
        await OpenAsync(c, 100, "backup");
        c.WaitFor(() => Shows(c, FirstLine));
        Act(c, FirstLine, "BackupList_Restore");
        c.WaitFor(() => HasText(c, "BackupList_TargetId"));
        c.Shot("limited-restore");
        c.Check("새로 만들 권한이 없음", "원래 게스트로만 복원하고 까닭을 보임", $"{Combo(c, "BackupList_TargetId").SelectedItem}",
            $"{Combo(c, "BackupList_TargetId").SelectedItem}" == "100 · web-01" && HasText(c, "Bk_RestoreOverOnly"));
        OpenOverwrite(c);
        ClearRequests(c);
        Type(c, Field(c, "Action_TypeToConfirm"), "web-01");
        Submit(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel, 15000);
        var sent = Text(Requests(c).Last());
        c.Check("원래 게스트에 덮어쓰기", "끄고 나서 force", sent, Requests(c).Count == 2 && sent.Contains(" vmid=100") && sent.Contains(" force=1"));
        await BackAsync(c);
        await BackAsync(c);

        await OpenStorageAsync(c, "local", "GuestTab_Backup");
        c.WaitFor(() => Shows(c, "old-mail"));
        Act(c, "old-mail", "BackupList_Restore");
        c.WaitFor(() => Shows(c, L.T("Bk_RestoreNeedsAllocate", 150)));
        c.Shot("limited-restore-gone");
        c.Check("지워진 게스트", "되살릴 수 없는 까닭을 알림", "", Shows(c, L.T("Bk_RestoreNeedsAllocate", 150)) && !AppServices.Dialogs.IsSheetOpen);
        await BackAsync(c);
        await Restore2Checks.UsePrivilegesAsync(c, "0");
        await DoAsync(c, api => api.StartGuestAsync("pve1", ResourceKind.Qemu, 100));

        void CheckUnknown(string name)
        {
            var shown = TextBlocks(c).FirstOrDefault(t => t.Text?.Contains(unknown) == true);
            c.Check(name, "알 수 없음과 필요한 권한을 경고색 없이", shown?.Text ?? "그런 글이 없음",
                shown is not null && !ReferenceEquals(shown.Foreground, Application.Current!.FindResource("BrushWarn")));
        }
    }

    // ---------------------------------------------------------------- 가져오기

    private static async Task ImportAsync(CheckContext c)
    {
        c.Fake("node=pve1&storage=esxi&type=esxi&content=import", "storage");
        c.Fake("volid=esxi:ha-datacenter/ds1/web-01/web-01.vmx&content=import&format=vmx&size=34359738368", "volume");
        c.Fake("node=pve1&storage=ova&type=nfs&content=import", "storage");
        c.Fake("volid=ova:import/legacy.ova&content=import&format=ova&size=2100000000", "volume");
        c.Fake("volid=ova:import/legacy-db.qcow2&content=import&format=qcow2&size=9800000000", "volume");
        await c.Wait(c.Cluster.RefreshAsync(false));

        await OpenImportAsync(c, "esxi", "web-01.vmx");
        c.Shot("import-esxi");
        c.Check("디스크", "원본 볼륨과 크기, 옮기지 못하는 efidisk0 은 뺌", "",
            HasText(c, "Import_Disks", "scsi0: esxi:ha-datacenter/ds1/web-01/web-01.vmdk (32 GiB)"));
        var warnings = string.Join('\n', $"bios: {L.T("Bk_ImportWarn_efi-state-lost")}", $"ide0: {L.T("Bk_ImportWarn_cdrom-image-ignored")}",
            L.T("Bk_ImportWarn_guest-is-running"), "tpmstate0: tpm-state-lost v2.0");
        c.Check("알려진 문제", "한 줄에 하나씩 문장으로, 모르는 것은 그대로", warnings.Replace("\n", " / "), Shows(c, warnings));

        ClearRequests(c);
        var free = Field(c, "Table_Id").Text!;
        Type(c, Field(c, "Table_Id"), "100");
        Type(c, Field(c, "Table_Name"), "web-new");
        Click(c, "Common_Ok");
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("import-id-in-use");
        c.Check("쓰는 번호", "보내지 않고 창에 알리며 적은 값이 남음", $"{SheetError(c)} · 요청 {Requests(c).Count}건",
            SheetError(c) == L.T("Guest2_VmIdInUse", 100, free) && Requests(c).Count == 0 && Field(c, "Table_Name").Text == "web-new");
        Type(c, Field(c, "Table_Id"), free);
        var sent = Imported(c);
        c.Check("ESXi 가져오기", "디스크는 볼륨에서 복사, EFI 디스크는 새로, CPU 종류를 밝힘", sent,
            sent.Contains(" cpu=x86-64-v2-AES ") &&
            sent.Contains(" scsi0=local-lvm:0,import-from=esxi:ha-datacenter/ds1/web-01/web-01.vmdk ") && sent.Contains(" efidisk0=local-lvm:1,efitype=4m ")
            && sent.Contains(" name=web-new ") && sent.Contains(" net0=vmxnet3=00:50:56:AA:BB:CC,bridge=vmbr0 ") && !sent.Contains("import-working-storage"));
        await BackAsync(c);

        await OpenStorageAsync(c, "ova", "StorageContent_ImportTab");
        c.WaitFor(() => Shows(c, "legacy.ova"));
        Allows(c, "디스크 이미지", "legacy-db.qcow2", "Import_Action", "Import_NotGuest", "import-not-guest");
        Act(c, "legacy.ova", "Import_Action");
        var needed = L.T("TableTab_ActionFailed", L.T("Bk_ImportNoWorkingStorage", "pve1"));
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == needed));
        c.Shot("import-ova-no-storage");
        c.Check("OVA 를 풀 저장소가 없음", "창을 열지 않고 무엇이 필요한지 알림", needed, !AppServices.Dialogs.IsSheetOpen && TextBlocks(c).Any(t => t.Text == needed));
        await BackAsync(c);
        c.Fake("node=pve1&storage=files&type=dir&content=images", "storage");
        c.Fake("node=pve1&storage=files2&type=nfs&content=images", "storage");

        await OpenImportAsync(c, "ova", "legacy.ova");
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("import-ova");
        var places = Combo(c, "Bk_ImportWorkingStorage").Items.OfType<string>().ToList();
        c.Check("OVA 를 풀 저장소", "파일 저장소만 보이고, 여럿이면 고르게 함", string.Join(", ", places),
            places.Count == 2 && places.All(p => p.StartsWith("files")) && HasText(c, "FormDialog_RequiredPick", L.T("Bk_ImportWorkingStorage")));
        Combo(c, "Bk_ImportWorkingStorage").SelectedIndex = 0;
        sent = Imported(c);
        c.Check("OVA 가져오기", "풀 저장소와, 스냅숏이 되는 디스크 형식을 보냄", sent,
            sent.Contains(" scsi0=files:0,import-from=ova:import/legacy.ova/legacy-disk1.vmdk,format=qcow2 ") && sent.Contains(" import-working-storage=files "));
        await BackAsync(c);
    }

    private static async Task OpenImportAsync(CheckContext c, string storage, string file)
    {
        await OpenStorageAsync(c, storage, "StorageContent_ImportTab");
        c.WaitFor(() => Shows(c, file));
        Act(c, file, "Import_Action");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen && FieldOrNull(c, "Table_Name") is not null);
    }

    private static string Imported(CheckContext c)
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Import_Done"), 15000);
        return Text(Requests(c).Single()) + " ";
    }

    // ---------------------------------------------------------------- 시작한 뒤 화면에 묶이지 않기

    private static async Task LeaveAsync(CheckContext c)
    {
        c.Fake("guest_task_ms=4000");
        await StartVmAsync(c, 130);
        c.Shot("leave-creating");
        c.Check("만드는 동안", "작업 줄과 [뒤에서 계속]", string.Join(" · ", Visible<Button>(c).Where(b => b.IsEffectivelyEnabled).Select(LabelOf)),
            HasText(c, "Guest2_TaskRunning", TaskTypes.Name("qmcreate")) && Leave(c) is { IsEffectivelyEnabled: true });
        using (WriteConfirmation.Begin("test", confirmed: true)) await c.Wait(c.Session.Api.RebootGuestAsync("pve1", ResourceKind.Qemu, 100));
        c.WaitFor(() => c.Session.Tasks.Items.Any(task => task.Type == "qmreboot"));
        c.Pump(400);
        c.Check("그 사이 다른 게스트에서 시작한 작업", "이 화면의 작업 줄은 그대로", "",
            HasText(c, "Guest2_TaskRunning", TaskTypes.Name("qmcreate")) && !HasText(c, "Guest2_TaskRunning", TaskTypes.Name("qmreboot")));
        Click(c, "Guest2_TaskLog");
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        c.WaitFor(() => !c.Session.Tasks.HasRunning, 15000);
        c.Pump(2500);
        c.Shot("leave-log");
        await BackAsync(c);
        c.Shot("leave-created");
        Click(c, "Phone_OpenGuest");
        c.WaitFor(() => c.Nav.CurrentPage?.Header as string == "130 · bg-130", 5000);
        c.Check("로그를 보는 사이 만들어짐", "돌아와 [게스트 열기]", $"{c.Nav.CurrentPage?.Header}", c.Nav.CurrentPage?.Header as string == "130 · bg-130");
        await BackAsync(c);

        await StartVmAsync(c, 131);
        ClickAt(c, Leave(c)!);
        c.Pump(600);
        var left = AppServices.Dialogs.Current is null && !Visible<Button>(c).Any(b => LabelOf(b) == L.T("Wizard_Finish"));
        c.WaitFor(() => AppServices.Dialogs.ToastText?.Contains("131") == true, 15000);
        c.Shot("leave-toast");
        await c.Wait(c.Cluster.RefreshAsync(false));
        c.Check("[뒤에서 계속]", "묻지 않고 나가며, 끝나면 알리기만 함", $"{AppServices.Dialogs.ToastText} · {c.Nav.CurrentPage?.Header}",
            left && c.Nav.CurrentPage?.Header as string != "131 · bg-131" && Guest(c, 131).Name == "bg-131");

        c.Fake("guest_task_fail=qmcreate");
        await StartVmAsync(c, 132);
        c.WaitFor(() => Shows(c, "unexpected status"), 15000);
        c.WaitFor(() => Visible<Button>(c).Any(b => LabelOf(b) == L.T("Wizard_Finish") && b.IsEffectivelyEnabled));
        c.Shot("leave-failed");
        c.Check("만들기 실패", "까닭은 한 번만 보이고 다시 만들 수 있음", "",
            TextBlocks(c).Count(t => t.Text?.Contains("unexpected status") == true) == 1 && Visible<Button>(c).Any(b => LabelOf(b) == L.T("Wizard_Finish") && b.IsEffectivelyEnabled));
        c.Fake("guest_task_fail=none");
        CancelPage(c);
        Confirm(c);
        c.Pump(600);
        foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.Close();

        // 표에서 시작한 작업 — 상태 줄에서 로그를 열고, 나가도 결과를 알린다
        c.Fake("node=pve1&storage=esxi&type=esxi&content=import", "storage");
        c.Fake("volid=esxi:ha-datacenter/ds1/web-01/web-01.vmx&content=import&format=vmx&size=34359738368", "volume");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenImportAsync(c, "esxi", "web-01.vmx");
        var id = Field(c, "Table_Id").Text!;
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Visible<Button>(c).Any(b => LabelOf(b) == L.T("TaskNotice_OpenLog")));
        c.Pump(1500);
        c.Shot("leave-import");
        Click(c, "TaskNotice_OpenLog");
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        c.Check("가져오는 동안", "상태 줄에서 로그를 엶", $"{c.Nav.CurrentPage?.Header}", c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        await BackAsync(c);
        await BackAsync(c);
        c.WaitFor(() => AppServices.Dialogs.ToastText?.Contains(id) == true, 15000);
        c.Check("가져오는 동안 나감", "끝나면 알림", $"{AppServices.Dialogs.ToastText}", AppServices.Dialogs.ToastText?.Contains(id) == true);
        c.Fake("guest_task_ms=600");
    }

    private static Button? Leave(CheckContext c) => Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T("Bk_KeepInBackground"));

    /// <summary>마법사로 VM 을 만들기 시작한다 — 서버가 작업을 시작할 때까지.</summary>
    private static async Task StartVmAsync(CheckContext c, int vmid)
    {
        await GuestChecks.OpenWizardAsync(c, "create-vm");
        Type(c, Field(c, "Wz_VmId"), $"{vmid}");
        Type(c, Field(c, "Table_Name"), $"bg-{vmid}");
        GuestChecks.NextTo(c, "Wz_Os");
        c.WaitFor(() => AllOf(c, "DeviceTable_Iso").Count > 0);
        PickFrom(c, "DeviceTable_Iso", AllOf(c, "DeviceTable_Iso")[0]);
        GuestChecks.NextTo(c, "Wz_Confirm");
        Click(c, "Wizard_Finish");
        Confirm(c);
        c.WaitFor(() => Leave(c) is not null);
    }

    // ---------------------------------------------------------------- 복제

    private static async Task CloneAsync(CheckContext c)
    {
        c.Fake("node=pve3&status=offline&maxmem=68719476736", "node");
        foreach (var node in new[] { "pve1", "pve2" })
        {
            c.Fake($"node={node}&storage=ceph&type=rbd&content=images,rootdir", "storage");
            c.Fake($"node={node}&storage=nfs-fast&type=nfs&content=images,rootdir", "storage");
        }

        await OpenCloneAsync(c, 100);
        c.Shot("clone-local");
        c.Check("디스크가 로컬 저장소에 있는 VM", "이 노드로만 복제하고 까닭을 알림", Items(c, "CloneWindow_08"),
            Items(c, "CloneWindow_08") == L.T("CloneWindow_M01", "pve1") && HasText(c, "Bk_CloneLocalDisks") && Items(c, "CloneWindow_09").Contains("local-lvm"));
        c.Check("시점", "지금 상태가 기본이고 최근 스냅숏부터", Items(c, "Bk_CloneFrom"),
            Combo(c, "Bk_CloneFrom").SelectedIndex == 0 && Items(c, "Bk_CloneFrom").StartsWith($"{L.T("Bk_CloneNow")} | before-upgrade · {DateTime.Now.AddDays(-2):yyyy}-"));
        await BackAsync(c);

        // 스냅숏 목록에서 연다 — 디스크를 함께 쓰는 노드가 있다
        c.Fake("bk_shared_disks=100");
        await OpenAsync(c, 100, "snapshots");
        c.Shot("clone-snapshots");
        Act(c, "before-upgrade", "Bk_CloneFromHere");
        c.WaitFor(() => Items(c, "CloneWindow_08").Contains("pve2"));
        c.Check("대상 노드", "켜져 있고 디스크를 볼 수 있는 노드만", Items(c, "CloneWindow_08"),
            Combo(c, "CloneWindow_08").ItemCount == 2 && Picked(c, "Bk_CloneFrom").StartsWith("before-upgrade"));
        Combo(c, "CloneWindow_08").SelectedIndex = 1;
        c.WaitFor(() => !Items(c, "CloneWindow_09").Contains("local-lvm"));
        c.Check("다른 노드로 복제할 저장소", "두 노드가 함께 쓰는 것만", Items(c, "CloneWindow_09"),
            Combo(c, "CloneWindow_09").ItemCount == 3 && Items(c, "CloneWindow_09").Contains("ceph") && Items(c, "CloneWindow_09").Contains("nfs-fast"));
        ShowAdvanced(c);
        var closed = !Combo(c, "HwEd_Format").IsEnabled;
        Combo(c, "CloneWindow_09").SelectedIndex = 2;
        c.Pump(200);
        c.Check("디스크 형식", "파일 저장소를 골라야 고를 수 있음", $"{Picked(c, "CloneWindow_09")}", closed && Combo(c, "HwEd_Format").IsEnabled);
        Combo(c, "HwEd_Format").SelectedIndex = 1; // 스냅숏이 되는 qcow2 가 먼저다
        Combo(c, "Table_Pool").SelectedIndex = 1;
        c.Pump(200);
        c.Shot("clone-snapshot");
        var sent = Cloned(c, 160);
        c.Check("스냅숏에서 복제", "snapname·storage·format·pool", sent,
            sent == "POST /nodes/pve1/qemu/100/clone newid=160 full=1 target=pve2 storage=nfs-fast snapname=before-upgrade pool=prod format=qcow2");
        c.Shot("clone-done");
        await BackAsync(c);
        c.Check("복제한 뒤", "스냅숏 목록으로 돌아옴", "", Shows(c, "weekly-2026-10"));

        await OpenCloneAsync(c, 100);
        Combo(c, "CloneWindow_09").SelectedIndex = 3;
        c.Pump(200);
        Combo(c, "HwEd_Format").SelectedIndex = 1;
        Combo(c, "CloneWindow_09").SelectedIndex = 1;
        c.Pump(200);
        sent = Cloned(c, 161);
        c.Check("형식을 고른 뒤 저장소를 바꿈", "담을 수 없는 형식은 보내지 않음", sent, sent == "POST /nodes/pve1/qemu/100/clone newid=161 full=1 storage=ceph");
        await BackAsync(c);

        // 켜진 CT — 스냅숏에서만 복제할 수 있다
        await OpenCloneAsync(c, 200);
        c.Shot("clone-ct");
        ClearRequests(c);
        Click(c, "CloneWindow_11");
        Confirm(c);
        c.WaitFor(() => Shows(c, "Full clone of a running container"));
        c.Check("켜진 CT", "끄거나 스냅숏을 고르라고 알리고, 보내면 서버의 까닭을 보임", "",
            HasText(c, "Bk_CloneRunningCt") && Shows(c, "Full clone of a running container") && !Shows(c, L.T("HwEd_Format")));
        await BackAsync(c);
        await DoAsync(c, api => api.CreateSnapshotAsync("pve2", ResourceKind.Lxc, 200, "nightly", null, false));
        await OpenCloneAsync(c, 200);
        Combo(c, "Bk_CloneFrom").SelectedIndex = 1;
        Type(c, Field(c, "MainWindow_40"), "dns-copy");
        c.Pump(300);
        sent = Cloned(c, 162);
        c.Check("CT 를 스냅숏에서 복제", "hostname 과 snapname", sent, sent == "POST /nodes/pve2/lxc/200/clone newid=162 full=1 hostname=dns-copy snapname=nightly");
        await BackAsync(c);

        // 템플릿 — 연결 복제가 기본이고 저장소·형식은 고르지 않는다
        await OpenCloneAsync(c, 9000);
        c.Shot("clone-template");
        c.Check("템플릿", "시점은 묻지 않고 저장소는 잠김", "", !Shows(c, L.T("Bk_CloneFrom")) && !Combo(c, "CloneWindow_09").IsEnabled && !Combo(c, "HwEd_Format").IsEnabled);
        sent = Cloned(c, 163);
        c.Check("연결 복제", "full=0 만", sent, sent == "POST /nodes/pve1/qemu/9000/clone newid=163 full=0");
        await BackAsync(c);
    }

    private static async Task OpenCloneAsync(CheckContext c, int vmid)
    {
        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("CloneWindow_01"), new CloneWindow(c.Session.Api, Guest(c, vmid))));
        c.WaitFor(() => Combo(c, "CloneWindow_09").ItemCount > 1);
        ShowAdvanced(c);
        c.Pump(300);
    }

    private static string Items(CheckContext c, string labelKey) => string.Join(" | ", Combo(c, labelKey).Items);

    private static string Picked(CheckContext c, string labelKey) => $"{Combo(c, labelKey).SelectedItem}";

    /// <summary>[고급] 은 켠 것을 다음 창이 기억한다 — 꺼져 있을 때만 누른다.</summary>
    private static void ShowAdvanced(CheckContext c)
    {
        if (!IsChecked(c, "FormDialog_Advanced")) ClickAt(c, CheckBoxOf(c, "FormDialog_Advanced"));
    }

    private static string Cloned(CheckContext c, int newId)
    {
        ClearRequests(c);
        Type(c, Field(c, "CloneWindow_03"), $"{newId}");
        Click(c, "CloneWindow_11");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Guest2_Cloned", newId), 15000);
        return Text(Requests(c).Single());
    }

    // ---------------------------------------------------------------- 이전

    private static async Task MigrateAsync(CheckContext c)
    {
        foreach (var node in new[] { "pve3", "pve4", "pve5" })
            c.Fake($"node={node}&status=online&maxmem=68719476736&mem=20000000000&cpu=0.3&maxcpu=8", "node");
        c.Fake("node=pve2&storage=local-lvm&type=lvmthin&content=images,rootdir", "storage");
        c.Fake("node=pve3&storage=ssd&type=zfspool&content=images,rootdir", "storage");
        c.Fake("node=pve3&storage=nvme&type=lvmthin&content=images,rootdir", "storage");
        c.Fake("bk_old_nodes=pve3");

        // 켜진 VM — 저장소만 없는 노드로는 저장소를 바꿔 옮길 수 있다
        FakeCheck(c, 101, """
            {"not_allowed_nodes": {"pve2": {}, "pve3": {"unavailable_storages": ["local-lvm"]},
              "pve4": {"blocking-ha-resources": [{"sid": "vm:100", "cause": "resource-affinity"}],
                       "guest-identity-unsupported": {"version": "9.0.10", "required-version": "9.3"}},
              "pve5": {"unavailable_storages": ["nfs-fast"], "unavailable-resources": ["hostpci0:gpu"]}},
             "local_disks": [{"volid": "local-lvm:vm-101-disk-0", "size": 107374182400}, {"volid": "local-lvm:vm-101-disk-1", "size": 8589934592, "is_unused": 1},
                             {"volid": "local-lvm:vm-101-cloudinit", "cdrom": 1}],
             "dependent-ha-resources": ["vm:102"]}
            """);
        await OpenMigrateAsync(c, 101);
        c.Shot("migrate-vm");
        c.Check("켜진 VM 이 갈 수 있는 노드", "저장소만 없는 노드는 남기고, 까닭이 있는 노드는 뺌", Targets(c), Targets(c) == "pve2, pve3");
        c.Check("막힌 까닭", "종류마다 문장으로", "", HasText(c, "Migrate_Blocked", string.Join('\n',
            "pve4 · " + L.T("Bk_HaApart", "vm:100"), "pve4 · " + L.T("Bk_OldNode", "9.0.10", "9.3"),
            "pve5 · " + L.T("Bk_NoStorage", "nfs-fast"), "pve5 · " + L.T("Bk_NoMapping", "hostpci0:gpu"))));
        var mode = string.Join('\n', L.T("Bk_MigrateOnline"), L.T("Bk_MigrateTogether", "vm:102"),
            L.T("Migrate_LocalDisks", $"local-lvm:vm-101-disk-0 (100 GiB)\nlocal-lvm:vm-101-disk-1 (8 GiB, {L.T("Bk_UnusedDisk")})"));
        c.Check("이전 방식", "켜진 채로, 함께 가는 HA 자원과 디스크(Cloud-Init 은 뺌)", "", TextBlocks(c).Any(t => t.Text == mode));

        PickTarget(c, "pve3");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("migrate-vm-storage");
        c.Check("저장소가 없는 노드", "골라야 보내고, 연결이 끊길 수 있음을 알림", $"요청 {Requests(c).Count}건",
            Requests(c).Count == 0 && HasText(c, "Bk_TargetStorageMissing", "pve3", "local-lvm") && HasText(c, "FormDialog_RequiredPick", L.T("Import_TargetStorage"))
            && HasText(c, "Bk_ConnectionsLost") && !HasCheckBox(c, "Bk_KeepConnections"));
        Combo(c, "Import_TargetStorage").SelectedIndex = 0;
        var sent = Migrated(c, 101);
        c.Check("저장소를 바꿔 이전", "targetstorage 를 보내고 연결 정보는 보내지 않음", sent,
            sent == "POST /nodes/pve1/qemu/101/migrate target=pve3 online=1 with-local-disks=1 targetstorage=ssd");

        await OpenMigrateAsync(c, 101);
        PickTarget(c, "pve2");
        c.Shot("migrate-vm-same");
        c.Check("같은 저장소", "골라져 있고 연결 유지가 켜져 있음", $"{Combo(c, "Import_TargetStorage").SelectedItem}",
            Combo(c, "Import_TargetStorage").SelectedItem as string == L.T("Bk_SameStorage", "local-lvm") && CheckBoxOf(c, "Bk_KeepConnections").IsChecked == true);
        sent = Migrated(c, 101);
        c.Check("그대로 이전", "저장소는 보내지 않고 연결 정보를 함께", sent,
            sent == "POST /nodes/pve3/qemu/101/migrate target=pve2 online=1 with-local-disks=1 with-conntrack-state=1");

        FakeCheck(c, 101, """{"local_disks": [{"volid": "local:iso/debian-12.iso", "cdrom": 1}]}""");
        await OpenSummaryAsync(c, 101);
        Click(c, "GuestLife_Migrate");
        var blocked = L.T("Bk_MigrateBlocked", L.T("Bk_MigrateLocalCd", "local:iso/debian-12.iso"));
        c.WaitFor(() => Shows(c, blocked));
        c.Shot("migrate-blocked");
        var why = string.Join(" ", LookChecks.Results(c));
        c.Check("로컬 CD", "창을 열지 않고 무엇을 할지 실패 색으로 알림", why.Replace("\n", " / "), !AppServices.Dialogs.IsSheetOpen && why.StartsWith("Error:") && why.Contains(blocked));

        // 꺼진 VM — 저장소를 바꿀 수 없다
        FakeCheck(c, 102, """{"not_allowed_nodes": {"pve1": {}, "pve3": {"unavailable_storages": ["local-lvm"]}, "pve4": {}, "pve5": {}}, "local_resources": ["hostpci0"]}""");
        await OpenMigrateAsync(c, 102);
        PickTarget(c, "pve1");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("migrate-off");
        c.Check("꺼진 VM 의 로컬 자원", "강제로 옮기기를 켜야 보냄", $"{Targets(c)} · {SheetError(c)}",
            Requests(c).Count == 0 && Targets(c) == "pve1, pve4, pve5" && SheetError(c) == L.T("Bk_MigrateForceNeeded")
            && HasText(c, "Migrate_Blocked", "pve3 · " + L.T("Bk_NoStorage", "local-lvm") + "\n" + L.T("Bk_MoveOnline")));
        ClickAt(c, CheckBoxOf(c, "Bk_MigrateForce"));
        sent = Migrated(c, 102);
        c.Check("강제로 이전", "force=1", sent, sent == "POST /nodes/pve2/qemu/102/migrate target=pve1 with-local-disks=1 force=1");

        // CT — 이름이 하이픈인 응답
        FakeCheck(c, 200, """{"not-allowed-nodes": {"pve1": {}, "pve3": {"blocking-ha-resources": [{"sid": "ct:200", "cause": "node-affinity"}]}, "pve4": {}, "pve5": {}}, "dependent-ha-resources": ["ct:201"]}""");
        c.Fake("bk_version=9.3.1");
        await c.Wait(c.Session.Api.GetVersionAsync());
        await OpenMigrateAsync(c, 200);
        PickTarget(c, "pve1");
        ShowAdvanced(c);
        ClickAt(c, CheckBoxOf(c, "Bk_SkipConfigCheck"));
        c.Shot("migrate-ct");
        mode = L.T("Bk_MigrateRestart") + "\n" + L.T("Bk_MigrateTogether", "ct:201");
        c.Check("CT 이전 창", "막힌 노드와 까닭, 멈춘다는 안내", Targets(c),
            Targets(c) == "pve1, pve4, pve5" && HasText(c, "Migrate_Blocked", "pve3 · " + L.T("Bk_HaNode", "ct:200")) && TextBlocks(c).Any(t => t.Text == mode));
        c.Fake("bk_ha=200");
        sent = Migrated(c, 200, "Bk_HaMigrating");
        c.Check("CT 이전", "restart 와 설정 검사 건너뛰기, HA 에 맡겼음을 알림", sent, sent == "POST /nodes/pve2/lxc/200/migrate target=pve1 restart=1 skip-config-check=1");
        c.Fake("bk_version=9.0.10");
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    private static void FakeCheck(CheckContext c, int vmid, string json) => c.Fake($"vmid={vmid}&data={Uri.EscapeDataString(json)}", "migrate");

    private static async Task OpenSummaryAsync(CheckContext c, int vmid)
    {
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenAsync(c, vmid, "summary");
    }

    private static async Task OpenMigrateAsync(CheckContext c, int vmid)
    {
        await OpenSummaryAsync(c, vmid);
        Click(c, "GuestLife_Migrate");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
    }

    private static string Targets(CheckContext c) =>
        string.Join(", ", Combo(c, "CloneWindow_08").Items.OfType<string>().Select(text => text.Split(' ')[0]));

    private static void PickTarget(CheckContext c, string node)
    {
        var combo = Combo(c, "CloneWindow_08");
        combo.SelectedIndex = combo.Items.OfType<string>().ToList().FindIndex(text => text.StartsWith(node));
        c.Pump(200);
    }

    private static bool HasCheckBox(CheckContext c, string labelKey) => Visible<CheckBox>(c).Any(b => b.Content as string == L.T(labelKey));

    /// <summary>보내고 끝날 때까지 기다린 뒤, 보낸 요청을 돌려준다.</summary>
    private static string Migrated(CheckContext c, int vmid, string doneKey = "Hw_TaskDone")
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasText(c, doneKey), 15000);
        c.Shot($"migrate-done-{vmid}");
        AppServices.Navigator.PopAsync();
        c.Pump(500);
        return Text(Requests(c).Single());
    }

    // ---------------------------------------------------------------- 삭제

    private static async Task DeleteAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        c.Fake("volid=local-lvm:vm-100-disk-9&content=images&vmid=100&size=10737418240", "volume");
        c.Fake("volid=local-lvm:vm-100-state-weekly-2026-10&content=images&vmid=100&size=4294967296", "volume"); // 스냅숏의 메모리
        await OpenDeleteAsync(c, 100);
        c.Shot("delete");
        c.Check("삭제 창", "두 확인란이 꺼져 있고 무엇이 남는지 알림", $"{IsChecked(c, "GuestLife_Purge")} · {IsChecked(c, "GuestLife_DestroyUnreferenced")}",
            !IsChecked(c, "GuestLife_Purge") && !IsChecked(c, "GuestLife_DestroyUnreferenced")
            && HasText(c, "Bk_DeleteNote") && HasText(c, "Bk_PurgeHint") && HasText(c, "Bk_UnreferencedHint"));

        // 남은 디스크를 지우기 전에 목록을 보인다. 그만두면 게스트를 끄지도 않는다
        ClearRequests(c);
        ClickAt(c, CheckBoxOf(c, "GuestLife_DestroyUnreferenced"));
        Type(c, Field(c, "Action_TypeToConfirm"), "web-01");
        Submit(c);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("delete-leftovers");
        var asked = AppServices.Dialogs.Current?.Message ?? string.Empty;
        AppServices.Dialogs.HandleBack();
        c.Pump(500);
        c.Check("남은 디스크", "설정과 스냅숏에 없는 것만 크기와 함께 보이고, 취소하면 아무것도 보내지 않음", $"{asked.Replace("\n", " / ")} · 요청 {Requests(c).Count}건",
            asked == L.T("Bk_LeftoverDisks", 1) + "\n\nlocal-lvm:vm-100-disk-9 · 10 GiB" && Requests(c).Count == 0
            && Field(c, "Action_TypeToConfirm").Text == "web-01");

        ClickAt(c, CheckBoxOf(c, "GuestLife_DestroyUnreferenced"));
        Submit(c);
        var sent = Deleted(c);
        c.Check("끈 채 삭제", "purge=0, destroy-unreferenced-disks=0", sent, sent.EndsWith("/qemu/100 purge=0 destroy-unreferenced-disks=0"));
        c.WaitFor(() => c.Nav.CurrentPage == home, 15000);
        c.Pump(800); // 화면이 넘어가는 동안에는 새 화면을 열 수 없다

        ClearRequests(c);
        await OpenDeleteAsync(c, 101);
        ClickAt(c, CheckBoxOf(c, "GuestLife_Purge"));
        ClickAt(c, CheckBoxOf(c, "GuestLife_DestroyUnreferenced"));
        Type(c, Field(c, "Action_TypeToConfirm"), "db-01");
        c.Fake("guest_storage_down=local-lvm");
        Submit(c);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        asked = AppServices.Dialogs.Current?.Message ?? string.Empty;
        c.Check("읽지 못한 저장소", "이름을 알리고 묻는다", asked, asked == L.T("Bk_LeftoverUnread", "local-lvm"));
        c.Fake("guest_storage_down=none");
        Confirm(c);
        sent = Deleted(c);
        c.Check("모두 켜고 삭제", "purge=1, destroy-unreferenced-disks=1", sent, sent.EndsWith("/qemu/101 purge=1 destroy-unreferenced-disks=1"));
        c.WaitFor(() => c.Nav.CurrentPage == home, 15000);
    }

    private static async Task OpenDeleteAsync(CheckContext c, int vmid)
    {
        await OpenAsync(c, vmid, "summary");
        ClickMenu(c, "GuestLife_MoreMenu", "GuestLife_Delete");
        c.WaitFor(() => AppServices.Dialogs.Current is not null || FieldOrNull(c, "Action_TypeToConfirm") is not null);
        if (AppServices.Dialogs.Current is not null) Confirm(c); // 켜져 있으면 먼저 끄고 지울지 묻는다
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
    }

    /// <summary>삭제 요청이 갈 때까지 기다리고, 보낸 것을 차례로 돌려준다.</summary>
    private static string Deleted(CheckContext c)
    {
        c.WaitFor(() => Requests(c).Any(r => r["method"] == "DELETE"), 15000);
        return string.Join(" → ", Requests(c).Select(Text));
    }

    private static bool IsChecked(CheckContext c, string labelKey) => CheckBoxOf(c, labelKey).IsChecked == true;
}
