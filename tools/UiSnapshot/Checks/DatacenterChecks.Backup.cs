using System.Globalization;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    private static async Task BackupAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await UseVersionAsync(c, "9.3.1");
        await JobDetailAsync(c);
        await HomeAsync(c, home);
        await RunNowAsync(c);
        await HomeAsync(c, home);
        await EditJobAsync(c);
        await HomeAsync(c, home);
        await UnknownStorageAsync(c);
        await ScheduleAsync(c);
        await HomeAsync(c, home);
        await NotBackedUpAsync(c);
        await UseVersionAsync(c, "9.0.10");
    }

    /// <summary>백업 작업의 일정 — 휴대폰 카드에는 말로 풀려 있다.</summary>
    private static string Weekly(CheckContext c) => c.Desktop ? "sat 02:00"
        : L.T("Dc2_ScheduleAt", CultureInfo.CurrentUICulture.DateTimeFormat.GetDayName(DayOfWeek.Saturday), "02:00");

    internal static string Weekdays(CheckContext c)
    {
        var days = CultureInfo.CurrentUICulture.DateTimeFormat;
        return c.Desktop ? "mon..fri 23:30" : L.T("Dc2_ScheduleAt",
            L.T("Dc2_DayRange", days.GetAbbreviatedDayName(DayOfWeek.Monday), days.GetAbbreviatedDayName(DayOfWeek.Friday)), "23:30");
    }

    private static async Task OpenBackupAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "GuestTab_Backup");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains(Weekly(c)) == true));
        c.Pump(300);
    }

    /// <summary>보존 규칙은 말로 풀어 보이고, 작업 상세는 설정과 실제로 백업할 디스크를 보인다.</summary>
    private static async Task JobDetailAsync(CheckContext c)
    {
        await OpenBackupAsync(c);
        string Keep(string kind, string number) => L.T("Dc2_keep_" + kind, number);
        var retention = $"{Keep("last", "3")} · {Keep("weekly", "4")}";
        SelectRow(c, Weekly(c)); // 휴대폰은 카드의 상세 시트가 열린다
        c.Shot("backup-row");
        c.Check("보존 규칙", "JSON 이 아니라 말로", "", TextBlocks(c).Any(t => t.Text == retention) && !Texts(c).Contains("keep-last"));

        ClickTool(c, "Dc2_JobDetail");
        c.WaitFor(() => HasText(c, "Dc2_JobSettingsHint"));
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == retention));
        c.Pump(300);
        c.Shot("backup-detail");
        c.Check("작업 상세 — 설정", "대상·일정·방식·보존·알림", Texts(c), HasText(c, "DcBackup_AllExcept", "9000") &&
            HasText(c, "BackupMode_Snapshot") && HasText(c, "DcBackup_NotifyAuto") && !HasText(c, "DcBackup_Ionice"));
        Click(c, "DcBackup_Included");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "web-01"));
        c.Pump(300);
        c.Shot("backup-detail-disks");
    }

    private static void OpenEditor(CheckContext c, string row)
    {
        SelectRow(c, row);
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Schedule") is not null);
        c.Pump(800); // 다음 실행 시각까지
    }

    /// <summary>고르는 칸에서 그 글자로 시작하는 것을 고른다.</summary>
    private static void Pick(CheckContext c, string labelKey, string text)
    {
        var combo = Combo(c, labelKey);
        combo.SelectedItem = combo.ItemsSource!.Cast<string>().First(item => item.StartsWith(text, StringComparison.Ordinal));
        c.Pump(300);
    }

    /// <summary>게스트를 고르는 칸에 보이는 것과 고른 것.</summary>
    private static (string Shown, string Picked) Guests(CheckContext c)
    {
        var picker = Visible<CheckPicker>(c).First();
        picker.BringIntoView(); // 화면 밖의 줄은 만들어져 있지 않다
        c.Pump(200);
        var shown = picker.GetVisualDescendants().OfType<ItemsControl>().First().ItemsSource!.Cast<PickItem>().Select(i => i.Value);
        return (string.Join(",", shown.Order()), picker.Value);
    }

    /// <summary>백업 작업 편집 — 고른 방식에 필요한 칸만 보이고, 게스트는 이름으로 고른다.</summary>
    private static async Task EditJobAsync(CheckContext c)
    {
        await OpenBackupAsync(c);
        OpenEditor(c, Weekly(c));
        c.Shot("backup-edit-exclude");
        c.Check("백업 작업 — 일부만 빼고 모두", "빼는 게스트가 체크된 채 보이고 풀·대상 칸은 없음", Guests(c).Picked,
            Guests(c).Picked == "9000" && HasText(c, "DcBackup_Exclude") && !HasText(c, "DcBackup_Guests") && !HasText(c, "Table_Pool"));
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);

        OpenEditor(c, "21:00");
        c.Shot("backup-edit-guests");
        var (shown, picked) = Guests(c);
        c.Check("백업 작업 — 고른 노드의 게스트만", "pve1 의 게스트와, 이미 고른 없는 번호 999", $"{shown} | {picked}",
            picked == "101,999" && shown.Contains("100") && !shown.Contains("200") && HasText(c, "Dc2_GuestMissing", "999"));
        Pick(c, "Table_Node", "pve2");
        (shown, picked) = Guests(c);
        c.Shot("backup-edit-elsewhere");
        c.Check("백업 작업 — 노드를 바꿈", "이미 고른 다른 노드의 게스트를 빼지 않고, 백업되지 않는다고 알림", $"{shown} | {picked}",
            picked == "101,999" && shown.Contains("200") && HasText(c, "Dc2_BackupElsewhere"));

        Pick(c, "Table_Node", L.T("DcBackup_AllNodes"));
        Pick(c, "Table_Storage", "pbs-main");
        c.Check("백업 작업 — PBS 저장소", "압축은 고를 것이 없어 숨김", "", !HasText(c, "DcBackup_Compress"));
        Click(c, "StorageField_KeepAll");
        c.Check("백업 작업 — 모두 보관", "개수 칸을 숨김", "", !HasText(c, "StorageField_keep_last"));
        Type(c, Field(c, "DcBackup_NotesTemplate"), "{{guestname}}\n\\nas");
        ShowAdvanced(c);
        ClickAt(c, CheckBoxOf(c, "DcBackup_Fleecing"));
        c.Pump(300);
        c.Shot("backup-edit-advanced");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Check("백업 작업 — 플리싱 저장소를 안 고름", "보내지 않고 고르라고 알림", SheetError(c),
            SheetError(c) == L.T("FormDialog_RequiredPick", L.T("DcBackup_FleecingStorage")) && Sent(c).Length == 0);
        Pick(c, "DcBackup_FleecingStorage", "local-lvm");
        Click(c, "Common_Ok");
        var asked = Asked(c);
        c.Shot("backup-edit-confirm");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("백업 작업 — 저장", "PBS 는 zstd · 모두 보관 · 메모는 한 줄로 · 플리싱 저장소", $"{Sent(c)} | {asked.Replace("\n", " / ")}",
            Sent(c).Contains("compress=zstd") && Sent(c).Contains("prune-backups=keep-all=1") && Sent(c).Contains("vmid=101,999") &&
            Sent(c).Contains(@"notes-template={{guestname}}\n\\nas") && Sent(c).Contains("fleecing=enabled=1,storage=local-lvm") &&
            Status(c) == L.T("DcBackup_Updated"));
    }

    /// <summary>저장소가 꺼졌거나 볼 수 없어도, 메모만 고치면 백업 서버 설정과 메일 주소를 지우지 않는다.</summary>
    private static async Task UnknownStorageAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        foreach (var state in new[] { "off", "hidden" })
        {
            c.Fake("pbs_storage=" + state);
            await OpenBackupAsync(c);
            OpenEditor(c, Weekdays(c));
            ShowAdvanced(c);
            c.Shot("backup-edit-storage-" + state);
            var storage = $"{Combo(c, "Table_Storage").SelectedItem}";
            Type(c, Field(c, "Table_Comment"), state);
            ClearRequests(c);
            Click(c, "Common_Ok");
            Confirm(c);
            c.WaitFor(() => Status(c).Length > 0);
            var deleted = Requests(c)[^1].GetValueOrDefault("delete", "");
            c.Check($"백업 작업 — 저장소가 {state}", "그 저장소가 골라져 있고, 변경 감지 방식과 메일 주소를 지우지 않음", $"{storage} | {Sent(c)}",
                storage.Contains("pbs-main") && Sent(c).Contains("storage=pbs-main") && !deleted.Contains("pbs-change") && !deleted.Contains("mailto"));
            await HomeAsync(c, home);
        }

        c.Fake("pbs_storage=0");
    }

    /// <summary>일정 칸 — 자주 쓰는 일정에서 고르거나 적고, 다음에 언제 도는지 보인다.</summary>
    private static async Task ScheduleAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenBackupAsync(c);
        OpenEditor(c, "21:00");
        var nextRuns = L.T("Dc2_NextRuns", "").Trim();
        string Below() => TextBlocks(c).Select(t => t.Text ?? "").FirstOrDefault(t => t.StartsWith(nextRuns, StringComparison.Ordinal)) ?? "";
        c.Check("일정 — 처음 열었을 때", "다음 실행 시각 3개", Below(), Below().Split('·').Length == 3 && Below().Contains("21:00"));

        Type(c, Field(c, "Table_Schedule"), "sat 99:00");
        c.WaitFor(() => HasText(c, "Dc2_BadSchedule"));
        c.Shot("schedule-bad");
        c.Check("일정 — 틀린 식", "붉은 글로 알림", SheetError(c), SheetError(c) == L.T("Dc2_BadSchedule") && Below().Length == 0);

        PickFrom(c, "Table_Schedule", "mon..fri 7..18:00/15", "schedule-presets");
        c.WaitFor(() => Below().Length > 0);
        c.Pump(300);
        c.Shot("schedule-picked");
        c.Check("일정 — 자주 쓰는 것", "고르면 식이 적히고 다음 실행이 바뀜", $"{Field(c, "Table_Schedule").Text} | {Below()}",
            Field(c, "Table_Schedule").Text == "mon..fri 7..18:00/15" && Below().Length > 0);
        AppServices.Dialogs.CloseSheet();
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Replication");
        var job = c.Desktop ? "101-0" : "101 db-01";
        c.WaitFor(() => Shows(c, job));
        SelectRow(c, job);
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => Below().Length > 0);
        c.Shot("schedule-replication");
        c.Check("일정 — 정하지 않은 복제 작업", "같은 칸에 서버 기본값", $"{Field(c, "Table_Schedule").Text} | {Below()}",
            Field(c, "Table_Schedule").Text == "*/15" && Below().Length > 0);
        AppServices.Dialogs.CloseSheet();
        await HomeAsync(c, home);

        await OpenAsync(c, 100, "replication");
        c.WaitFor(() => Visible<Button>(c).Any(b => LabelOf(b) == L.T("Action_Add")));
        ClickTool(c, "Action_Add");
        c.WaitFor(() => Below().Length > 0);
        c.Shot("schedule-guest-replication");
        c.Check("일정 — 게스트의 복제 추가", "같은 칸", Below(), Below().Length > 0);
        AppServices.Dialogs.CloseSheet();
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Realms");
        c.WaitFor(() => HasText(c, "DcRealmJob_Tab"));
        ClickAt(c, TextBlocks(c).Last(t => t.Text == L.T("DcRealmJob_Tab")));
        c.WaitFor(() => Visible<Button>(c).Any(b => LabelOf(b) == L.T("Action_Add")));
        Click(c, "Action_Add");
        c.WaitFor(() => Below().Length > 0);
        c.Shot("schedule-realm-sync");
        c.Check("일정 — 영역 동기화", "같은 칸", Below(), Below().Length > 0);
        AppServices.Dialogs.CloseSheet();
    }

    /// <summary>[지금 실행] — 꺼진 노드는 먼저 알리고, 한 노드가 거절해도 나머지는 시작한다.</summary>
    private static async Task RunNowAsync(CheckContext c)
    {
        FakeNode(c, "node=pve3&status=offline&type=node&id=node/pve3");
        c.Fake("vzdump_fail=pve1");
        await OpenDatacenterAsync(c, "GuestTab_Backup");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains(Weekly(c)) == true));
        SelectRow(c, Weekly(c));
        ClearRequests(c);
        Click(c, "DcBackup_RunNow");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("backup-run-now");
        var question = AppServices.Dialogs.Current!.Message;
        c.Check("백업 지금 실행 — 묻기", "꺼진 노드의 이름과 백업되지 않는다는 말", question.Replace("\n", " / "),
            question.Contains(L.T("Dc2_BackupNodesOff", "pve3")));
        Confirm(c);
        c.WaitFor(() => Status(c).Contains("pve1"));
        c.Pump(300);
        c.Shot("backup-run-now-partial");
        var sent = Requests(c).Where(r => r["path"].EndsWith("/vzdump")).Select(r => r["path"].Split('/')[2]).ToList();
        c.Check("백업 지금 실행 — 한 노드가 거절", "pve1 이 거절해도 pve2 는 시작 · 셋 다 말함", $"{string.Join(",", sent)} · {Status(c)}",
            sent.SequenceEqual(["pve1", "pve2"]) && Status(c).Contains(L.T("Dc2_BackupStarted", 1)) &&
            Status(c).Contains(L.T("Dc2_BackupSkipped", "pve3")) && Status(c).Contains("is not online"));
        c.Fake("vzdump_fail=-");
        FakeNode(c, "node=pve3&status=online");
    }

    /// <summary>백업 작업에 없는 게스트 — 표 위에서 알리고 그 자리에서 넣는다. 없거나 볼 수 없으면 줄을 두지 않는다.</summary>
    private static async Task NotBackedUpAsync(CheckContext c)
    {
        string Banner() => Visible<NoticeBar>(c).FirstOrDefault()?.Text ?? "";
        c.Fake("not_backed_up=4");
        await OpenBackupAsync(c);
        c.Shot("backup-missing");
        c.Check("백업 안 되는 게스트", "표 위에 수와 이름", Banner(), Banner() == L.T("Dc2_NotBackedUp", 4, "100 web-01, 101 db-01, 200 dns…"));

        Click(c, "Dc2_ShowList");
        c.WaitFor(() => HasText(c, "DcBackup_NotBackedUpHint"));
        c.Pump(300);
        c.Shot("backup-missing-list");
        SelectRow(c, "win11-test");
        ClickTool(c, "Dc2_AddToJob");
        c.WaitFor(() => HasText(c, "Dc2_WhichJob"));
        c.Pump(300);
        c.Shot("backup-add-to-job");
        Pick(c, "Dc2_WhichJob", "backup-db-daily");
        Click(c, "Common_Ok");
        c.WaitFor(() => FieldOrNull(c, "Table_Schedule") is not null);
        c.Pump(500);
        c.Check("백업 작업에 넣기", "그 작업의 편집 창이 게스트를 더 고른 채로 열림", Guests(c).Picked, Guests(c).Picked == "101,102,999");
        c.Shot("backup-add-to-job-edit");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("백업 작업에 넣기 — 저장", "게스트가 더해진 채 보냄", Sent(c), Sent(c).Contains("vmid=101,102,999"));
        c.Fake("not_backed_up=0");
        await BackAsync(c);
        c.WaitFor(() => Banner().Length == 0);
        c.Check("모두 백업됨", "돌아오면 줄이 사라짐", Banner(), Banner().Length == 0);

        c.Fake("not_backed_up=2");
        await c.Wait(Visible<TableTab>(c).First().ReloadAsync());
        c.Pump(300);
        Click(c, "Dc2_AddToJob");
        c.WaitFor(() => HasText(c, "Dc2_WhichJob"));
        Click(c, "Common_Ok");
        c.WaitFor(() => FieldOrNull(c, "Table_Schedule") is not null);
        c.Pump(500);
        c.Check("새 백업 작업", "알린 게스트를 모두 고른 채로 추가 창이 열림", Guests(c).Picked, Guests(c).Picked == "100,101" && HasText(c, "DcBackup_AddTitle"));
        AppServices.Dialogs.CloseSheet();
        c.Fake("not_backed_up=denied");
        await c.Wait(Visible<TableTab>(c).First().ReloadAsync());
        c.Pump(300);
        c.Check("볼 권한이 없음", "목록만 보이고 줄은 없음", Banner(), Banner().Length == 0 && TextBlocks(c).Any(t => t.Text?.Contains(Weekly(c)) == true));
        c.Fake("not_backed_up=-");
    }
}
