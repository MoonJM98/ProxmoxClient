using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     파일 복원 · 게스트의 복제 작업 · CT 템플릿 고르기 · PBS 암호화 키 · API 토큰 · 권한에 따라 꺼지는 단추.
///     환경 변수 ONLY=files,tokens 처럼 쉼표로 일부만 돌릴 수 있다.
/// </summary>
public static partial class Restore2Checks
{
    private static DialogService Dialogs => AppServices.Dialogs;

    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Task>)[]
                 {
                     ("files", FilesAsync), ("replication", ReplicationAsync), ("templates", TemplatesAsync), ("tokens", TokensAsync),
                     ("keys", KeysAsync), ("roles", RolesAsync)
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
                for (var i = 0; i < 5 && Dialogs.HandleBack(); i++) c.Pump(200);
            }

            await HomeAsync(c, home);
        }
    }

    // ---------------------------------------------------------------- 파일 복원

    /// <summary>게스트의 백업 목록에서 파일 복원 — 준비되는 동안 기다리고, 폴더를 tar.zst 로 받고, 받다 멈추고, 파일 하나를 받는다.</summary>
    private static async Task FilesAsync(CheckContext c)
    {
        SavedFile.Use(c.Window);
        c.Fake("node=pve1&storage=pbs-main&type=pbs&content=backup", "storage");
        await OpenAsync(c, 100, "backup");
        c.WaitFor(() => Shows(c, "pbs-main"));
        SelectRow(c, "nas (pve2)");
        c.Shot("files-vzdump");
        c.Check("PBS 가 아닌 백업", "PC 는 꺼지고 까닭, 휴대폰은 단추가 없음", WhyOff(c, "FileRestore_Action"),
            WhyOff(c, "FileRestore_Action") == (c.Desktop ? L.T("FileRestore_PbsOnly") : "없음"));
        Dialogs.HandleBack();
        c.Pump(300);

        c.Fake("restore_busy=2");
        SelectRow(c, "pbs-main");
        Click(c, "FileRestore_Action");
        c.WaitFor(() => HasText(c, "Rs_Preparing", 1, 10));
        c.Shot("files-preparing");
        c.Check("복원 환경 준비 중(503)", "오류 대신 몇 번째인지", SheetError(c), HasText(c, "Rs_Preparing", 1, 10) && SheetError(c).Length == 0);
        c.WaitFor(() => Shows(c, "drive-scsi0"), 12000);
        c.Shot("files-disks");
        c.Check("준비되면", "저절로 목록이 나오고 기다리던 글은 사라짐", $"요청 {ListCalls()}번", Shows(c, "drive-scsi0") && !Shows(c, "(2/10)") && ListCalls() == 3);

        SelectRow(c, "drive-scsi0");
        if (c.Desktop)
            c.Check("디스크 자체", "바로 받을 수 없다고 알림", WhyOff(c, "FileRestore_Download"), WhyOff(c, "FileRestore_Download") == L.T("Rs_NotDownloadable"));
        foreach (var folder in new[] { "drive-scsi0", "part", "1" })
        {
            if (c.Desktop || folder != "drive-scsi0") OpenRow(c, folder); // 휴대폰은 위에서 누른 것으로 들어갔다
            c.WaitFor(() => !TextBlocks(c).Any(t => t.Text?.StartsWith(folder, StringComparison.Ordinal) == true));
        }

        c.WaitFor(() => Shows(c, "hosts"));
        c.Shot("files-folders");
        var place = L.T("FileRestore_Location", "/drive-scsi0.img.fidx/part/1");
        c.Check("들어간 폴더", place, string.Join(" / ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("/part") == true)), Shows(c, place));

        // 폴더 — 형식을 고르고 받는 동안 양과 속도가 보인다
        c.Fake("restore_ms=60");
        Download(c, "etc");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        c.Shot("files-format");
        Combo(c, "Rs_ArchiveFormat").SelectedIndex = 1;
        c.Pump(200);
        Click(c, "FileRestore_Download");
        c.WaitFor(() => Shows(c, "/s"));
        c.Pump(600);
        c.Shot("files-receiving");
        c.Check("폴더를 받는 동안", "받은 양과 속도, 비율은 모름", Progress(c), Progress(c).Contains("iB") && Progress(c).Contains("/s") && !Progress(c).Contains('%'));
        c.WaitFor(() => Dialogs.Sheet is null, 15000);
        c.WaitFor(() => Shows(c, "3 MiB"));
        c.Shot("files-saved");
        var asked = ServerLog("REQ").Last(line => line.Contains("/file-restore/download"));
        c.Check("tar.zst 로 받기", "tar=1 로 묻고 이름도 .tar.zst, 다 받은 뒤 그 파일만 남음", $"{Path.GetFileName(SavedFile.Last)} · {Size(SavedFile.Last)} · {asked}",
            asked.Contains("tar=1") && SavedFile.Last!.EndsWith("/etc.tar.zst", StringComparison.Ordinal) && Size(SavedFile.Last) == 48 * 65536 && NoLeftover());

        // zip 으로 받다가 멈춘다
        File.Delete(SavedFile.Last!);
        Download(c, "etc");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Click(c, "FileRestore_Download");
        c.WaitFor(() => Shows(c, "/s"));
        Click(c, "Common_Cancel");
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Pump(300);
        asked = ServerLog("REQ").Last(line => line.Contains("/file-restore/download"));
        c.Check("받다가 [취소]", "창이 닫히고 받던 파일을 남기지 않음(zip 은 tar 를 보내지 않음)", $"{Path.GetFileName(SavedFile.Last)} {Size(SavedFile.Last)}",
            SavedFile.Last!.EndsWith("/etc.zip", StringComparison.Ordinal) && !File.Exists(SavedFile.Last) && NoLeftover() && !asked.Contains("tar="));

        // 파일 하나 — 형식을 묻지 않고 바로, 경로가 없는 곳(안드로이드)에도
        SavedFile.HasPath = false;
        Download(c, "hosts");
        c.WaitFor(() => Shows(c, "240 B"));
        c.Shot("files-one");
        c.Check("파일 하나", "내용 그대로", $"{SavedFile.Last} · {Size(SavedFile.Last)}",
            Dialogs.Sheet is null && File.Exists(SavedFile.Last) && File.ReadAllText(SavedFile.Last).StartsWith("127.0.0.1 localhost", StringComparison.Ordinal));
        SavedFile.HasPath = true;

        c.Fake("restore_fail=1");
        Download(c, "hosts");
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("files-refused");
        c.Check("받기 실패", "까닭을 보이고 다시 받을 수 있음", SheetError(c), SheetError(c).Contains("error opening file"));
        c.Fake("restore_fail=0");
        Click(c, "FileRestore_Download");
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Check("다시 받기", "저장됨", $"{Size(SavedFile.Last)}", Size(SavedFile.Last) == 240);

        // 꺼내다 실패하면 서버는 오류 없이 보내다 만다
        c.Fake("restore_fail=cut");
        Download(c, "hosts");
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("files-cut");
        c.Check("파일이 덜 옴", "어디서 까닭을 볼지 알리고, 있던 파일은 그대로", $"{SheetError(c)} · {Size(SavedFile.Last)}",
            SheetError(c) == Short("120 B") && Size(SavedFile.Last) == 240 && NoLeftover());
        File.Delete(SavedFile.Last!);
        Dialogs.HandleBack();
        c.Pump(300);
        Download(c, "etc");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Click(c, "FileRestore_Download");
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Check("zip 이 중간까지만 옴", "저장하지 않고 알림", $"{SheetError(c)} · {Path.GetFileName(SavedFile.Last)} {Size(SavedFile.Last)}",
            SheetError(c) == Short("4 KiB") && !File.Exists(SavedFile.Last) && NoLeftover());
        Combo(c, "Rs_ArchiveFormat").SelectedIndex = 1;
        Click(c, "FileRestore_Download");
        c.WaitFor(() => SheetError(c) == Short("9 B"));
        c.Check("빈 tar.zst", "저장하지 않고 알림", $"{SheetError(c)} · {Path.GetFileName(SavedFile.Last)} {Size(SavedFile.Last)}",
            SavedFile.Last!.EndsWith("/etc.tar.zst", StringComparison.Ordinal) && !File.Exists(SavedFile.Last) && NoLeftover());
        c.Fake("restore_fail=0");
        c.Fake("restore_ms=0");
        Combo(c, "Rs_ArchiveFormat").SelectedIndex = 0;
        Click(c, "FileRestore_Download");
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Check("온전한 zip", "저장됨", $"{Path.GetFileName(SavedFile.Last)} {Size(SavedFile.Last)}",
            SavedFile.Last!.EndsWith("/etc.zip", StringComparison.Ordinal) && Size(SavedFile.Last) == 48 * 65536 + 22);
        File.Delete(SavedFile.Last!);

        // 떠난 화면은 더 묻지 않는다
        await BackAsync(c);
        c.Fake("restore_busy=9");
        SelectRow(c, "pbs-main");
        Click(c, "FileRestore_Action");
        c.WaitFor(() => HasText(c, "Rs_Preparing", 1, 10));
        await BackAsync(c);
        var before = ListCalls();
        c.Pump(4000);
        c.Check("기다리다 뒤로", "더 묻지 않음", $"{before} → {ListCalls()}", ListCalls() == before);
        c.Fake("restore_busy=0");

        static int ListCalls() => ServerLog("REQ").Count(line => line.Contains("/file-restore/list"));

        static bool NoLeftover() => Directory.GetFiles(Path.GetDirectoryName(SavedFile.Last)!, "*.part").Length == 0;

        static long Size(string? file) => File.Exists(file) ? new FileInfo(file).Length : -1;

        static string Short(string received) => L.T("Rs_DownloadShort", received, L.T("TaskType_pbs-download"));
    }

    /// <summary>받기 — PC 는 줄을 고르고 단추, 휴대폰은 시트의 단추(폴더는 길게 눌러야 시트가 열린다).</summary>
    private static void Download(CheckContext c, string name)
    {
        if (c.Desktop || name == "hosts") SelectRow(c, name);
        else Hold(c, TextBlocks(c).First(t => t.Text?.StartsWith(name, StringComparison.Ordinal) == true));
        Click(c, "FileRestore_Download");
    }

    // ---------------------------------------------------------------- 복제 작업

    /// <summary>게스트와 노드의 복제 탭에서 고치고 추가한다 — 권한이 없으면 꺼지고 까닭이 보인다.</summary>
    private static async Task ReplicationAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        // 휴대폰 카드의 제목은 작업 번호 대신 '게스트 → 대상'
        var (first, second) = c.Desktop ? ("100-0", "100-1") : ("100 web-01 → pve2", "100 web-01 → pve3");
        await OpenAsync(c, 100, "replication");
        c.WaitFor(() => Shows(c, second));
        c.Shot("replication-guest");
        Choose(c, second, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        c.Shot("replication-edit");
        Type(c, Field(c, "Table_Schedule"), "*/30");
        Type(c, Field(c, "DcReplication_Rate"), "25");
        Type(c, Field(c, "Table_Comment"), "밤에만");
        ClickAt(c, CheckBoxOf(c, "Table_Enabled"));
        var sent = Send(c);
        c.Check("게스트 탭에서 복제 작업 편집", "일정·속도·설명·사용을 함께 보냄", Text(sent),
            Text(sent).StartsWith("PUT /cluster/replication/100-1 ") && Has(sent, "schedule=*/30", "rate=25", "comment=밤에만", "disable=0") && sent["digest"].Length == 40);
        c.WaitFor(() => Shows(c, c.Desktop ? "*/30" : L.T("Dc2_Every30")));

        if (c.Desktop) OpenRow(c, first);
        else Choose(c, first, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        Type(c, Field(c, "Table_Comment"), "");
        c.Window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        ClickAt(c, CheckBoxOf(c, "Table_Enabled"));
        sent = Send(c);
        c.Check("끄고 설명 지우기", "두 번 누르면 편집(휴대폰은 시트), disable=1 과 delete=comment", Text(sent), Has(sent, "disable=1", "delete=rate,comment"));
        c.WaitFor(() => Shows(c, L.T("Mb_NextRunOff")));

        // 추가 — 꺼진 노드는 고를 수 없다
        FakeNode(c, "node=pve3&status=offline&type=node&id=node/pve3");
        Click(c, "Action_Add");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        c.Pump(300);
        c.Shot("replication-add");
        var targets = Combo(c, "Table_Target").ItemsSource!.Cast<object>().Select(o => $"{o}").ToList();
        c.Check("복제할 노드", "켜진 다른 노드만", string.Join(" | ", targets), targets.Exists(t => t.StartsWith("pve2")) && !targets.Exists(t => t.StartsWith("pve1") || t.StartsWith("pve3")));
        Combo(c, "Table_Target").SelectedIndex = targets.FindIndex(t => t.StartsWith("pve2"));
        Type(c, Field(c, "DcReplication_Rate"), "0.5");
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Check("너무 작은 속도", "보내지 않고 알림", SheetError(c), SheetError(c).Length > 0 && Dialogs.Current is null);
        Type(c, Field(c, "DcReplication_Rate"), "10");
        ClickAt(c, CheckBoxOf(c, "Table_Enabled"));
        sent = Send(c);
        c.Check("꺼 둔 채로 추가", "다음 번호로, 게스트를 묻지 않고", Text(sent),
            Text(sent).StartsWith("POST /cluster/replication ") && Has(sent, "id=100-2", "type=local", "target=pve2", "rate=10", "disable=1", "schedule=*/15"));

        FakeNode(c, "node=pve2&status=offline&type=node&id=node/pve2");
        Click(c, "Action_Add");
        c.WaitFor(() => Shows(c, L.T("Rs_ReplicationNoOnlineNode")));
        c.Check("켜진 다른 노드가 없음", "창 대신 까닭", $"{Dialogs.Sheet is null}", Dialogs.Sheet is null && Shows(c, L.T("Rs_ReplicationNoOnlineNode")));
        c.Fake("one_node=1");
        Click(c, "Action_Add");
        c.WaitFor(() => Shows(c, L.T("Rs_ReplicationNeedsTwoNodes")));
        c.Shot("replication-one-node");
        c.Check("노드가 하나뿐", "창 대신 까닭", $"{Dialogs.Sheet is null}", Dialogs.Sheet is null && Shows(c, L.T("Rs_ReplicationNeedsTwoNodes")));
        c.Fake("one_node=0");
        FakeNode(c, "node=pve2&status=online&type=node&id=node/pve2");
        await HomeAsync(c, home);

        await OpenNodeAsync(c, "pve1", "DcTab_Replication");
        var other = c.Desktop ? "101-0" : "101 db-01";
        c.WaitFor(() => Shows(c, other));
        Choose(c, other, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        Type(c, Field(c, "Table_Comment"), "노드에서");
        sent = Send(c);
        c.Check("노드 탭에서 편집", "같은 창", Text(sent), Text(sent).StartsWith("PUT /cluster/replication/101-0 ") && Has(sent, "comment=노드에서", "rate=50", "disable=0"));
        Click(c, "Action_Add");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        var guests = Combo(c, "Table_Guest").ItemsSource!.Cast<object>().Select(o => $"{o}").ToList();
        c.Shot("replication-node-add");
        c.Check("노드 탭의 추가", "이 노드의 게스트만", $"{guests.Count}개 · {guests[0]}", guests.Count > 1 && guests.TrueForAll(g => g.EndsWith("- pve1")));
        Click(c, "Common_Cancel");
        await HomeAsync(c, home);

        await UsePrivilegesAsync(c, "VM.Audit,VM.Config.Options,Sys.Audit");
        await OpenAsync(c, 100, "replication");
        c.WaitFor(() => Shows(c, second));
        SelectRow(c, second);
        c.Shot("replication-lacking");
        var why = L.T("Rs_NeedsPrivilege", "VM.Replicate");
        c.Check("복제 권한이 없으면", "편집·삭제가 꺼지고 필요한 권한 이름", $"{WhyOff(c, "Action_Edit")} | {WhyOff(c, "Action_Delete")} | 로그 {WhyOff(c, "NodeReplication_Log")}",
            (c.Desktop ? WhyOff(c, "Action_Edit") == why && WhyOff(c, "Action_Delete") == why : WhyOff(c, "Action_Edit") != "켜짐" && Shows(c, why)) &&
            WhyOff(c, "NodeReplication_Log") == "켜짐");
        Dialogs.HandleBack();
        await HomeAsync(c, home);

        var allowed = await AtDatacenter("Sys.Audit,VM.Replicate");
        var refused = await AtDatacenter("Sys.Audit,Sys.Modify");
        c.Check("데이터센터 탭", "복제 권한이 없으면 [추가]가 꺼지고 필요한 권한 이름", $"VM.Replicate {allowed} | Sys.Modify {refused}", allowed == "켜짐" && refused == why);
        await UsePrivilegesAsync(c, "0");

        async Task<string> AtDatacenter(string privileges)
        {
            await UsePrivilegesAsync(c, privileges);
            await OpenDatacenterAsync(c, "DcTab_Replication");
            c.WaitFor(() => Shows(c, "101-0"));
            var add = WhyOff(c, "Action_Add");
            await HomeAsync(c, home);
            return add;
        }
    }

    // ---------------------------------------------------------------- CT 템플릿

    /// <summary>공식 템플릿 — 분류와 찾기로 좁혀 고르고, 이미 받은 것과 다른 CPU 용을 알아볼 수 있다.</summary>
    private static async Task TemplatesAsync(CheckContext c)
    {
        await OpenStorageAsync(c, "local", "StorageContent_Templates");
        ClearRequests(c);
        Click(c, "StorageTemplates_Button"); // 휴대폰에서도 '더 보기'에 숨지 않는다
        c.WaitFor(() => Shows(c, "debian-13-standard"));
        var filter = Visible<TextBox>(c).First(t => t.PlaceholderText == L.T("TableTab_Filter"));
        c.Check("찾기 칸", "PC 는 바로 적을 수 있고, 손가락 화면은 키보드가 올라오지 않음", $"{filter.IsFocused}", filter.IsFocused != PlatformInfo.IsTouch);
        c.Shot("templates-list");
        var versions = TextBlocks(c).Where(t => t.Text?.StartsWith("12.", StringComparison.Ordinal) == true)
            .OrderBy(t => t.TranslatePoint(default, c.Window)!.Value.Y).Select(t => t.Text!).ToList();
        c.Check("템플릿 목록", "이 노드의 CPU 용만, 받은 것은 표시, 새 버전 먼저", $"{Rows(c)}개 · {string.Join(", ", versions)}",
            Rows(c) == 8 && Shows(c, L.T("Rs_TemplateHave")) && versions is [var first, _] && first.StartsWith("12.12", StringComparison.Ordinal));
        SelectRow(c, "ubuntu-24.04-standard");
        var why = WhyOff(c, "FileRestore_Download");
        c.Check("이미 있는 템플릿", "받지 않고 까닭(휴대폰은 단추가 없음)", why, why == (c.Desktop ? L.T("Rs_TemplateHere") : "없음"));
        Dialogs.HandleBack();
        c.Pump(300);

        Chip(c, "Rs_SectionTurnkey");
        c.Shot("templates-turnkey");
        c.Check("분류", "그 분류만", $"{Rows(c)}개", Rows(c) == 2 && Shows(c, "wordpress") && !Shows(c, "alpine"));
        Chip(c, "Rs_SectionMail");
        c.Check("메일", "하나", $"{Rows(c)}개", Rows(c) == 1 && Shows(c, "proxmox-mail-gateway"));
        Chip(c, "Cluster_FilterAll");

        ClickAt(c, CheckBoxOf(c, "Rs_AllArchitectures"));
        c.Pump(300);
        SelectRow(c, "arm64");
        Click(c, "FileRestore_Download");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("templates-foreign");
        c.Check("다른 CPU 용", "받기 전에 바로 돌지 않는다고 알림", Dialogs.Current!.Message, Dialogs.Current!.Message.Contains(L.T("Rs_TemplateForeign", "arm64", "amd64")));
        Dialogs.HandleBack();
        c.Pump(300);
        c.Check("그만두면", "목록에 그대로, 보낸 것 없음", $"{Requests(c).Count}", Requests(c).Count == 0 && Shows(c, "alpine"));

        Type(c, Visible<TextBox>(c).First(t => t.PlaceholderText == L.T("TableTab_Filter")), "wordpress");
        c.Pump(300);
        c.Shot("templates-find");
        SelectRow(c, "wordpress");
        Click(c, "FileRestore_Download");
        Confirm(c);
        c.WaitFor(() => Shows(c, L.T("StorageTemplates_Done")), 15000);
        c.Shot("templates-done");
        var sent = Requests(c);
        c.Check("찾아서 받기", "한 번 묻고, 목록이 닫힌 뒤 저장소에 나타남", string.Join(" + ", sent.Select(Text)),
            sent.Count == 1 && Text(sent[0]) == "POST /nodes/pve1/aplinfo storage=local template=debian-12-turnkey-wordpress_18.2-1_amd64.tar.gz" &&
            Dialogs.Current is null && Shows(c, "debian-12-turnkey-wordpress_18.2-1") && Shows(c, L.T("StorageTemplates_Done")));

        // 고르지 않고 돌아와도 다시 할 수 있다
        Click(c, "StorageTemplates_Button"); // 휴대폰에서도 '더 보기'에 숨지 않는다
        c.WaitFor(() => Shows(c, "debian-13-standard"));
        await BackAsync(c);
        c.Pump(300);
        c.Check("고르지 않고 뒤로", "단추가 다시 켜짐", WhyOff(c, "StorageTemplates_Button"), WhyOff(c, "StorageTemplates_Button") == "켜짐" && Requests(c).Count == 1);
    }

    private static int Rows(CheckContext c) =>
        c.Desktop ? Visible<DataGrid>(c).First().ItemsSource.Cast<object>().Count() : Visible<ListBox>(c).First(l => l.Classes.Contains("cards")).ItemCount;

    private static void Chip(CheckContext c, string labelKey)
    {
        ClickAt(c, Visible<RadioButton>(c).First(b => b.Content as string == L.T(labelKey)));
        c.Pump(300);
    }

    // ---------------------------------------------------------------- API 토큰

    /// <summary>모든 사용자의 토큰 — 만료가 급한 것부터 보이고, 줄의 사용자에게 고치고 지운다.</summary>
    private static async Task TokensAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        c.Fake("all_tokens=1");
        c.Fake("version=9.2.31");
        await c.Wait(c.Session.Api.GetVersionAsync());
        await OpenDatacenterAsync(c, "DcTokens_Button");
        c.WaitFor(() => Shows(c, "terraform"));
        c.Shot("tokens-list");
        var order = InOrder(c, "backup-old", "terraform", "monitor", "ci", "report");
        string expired = L.T("Tables_State_expired"), soon = L.T("Tables_State_expiring");
        c.Check("모든 사용자의 토큰", "만료된 것 → 곧 만료 → 나머지, 만료 없는 것은 뒤에", $"{Rows(c)}개 · {order}", Rows(c) == 5 && order == "backup-old terraform monitor ci report");
        c.Check("만료됨·곧 만료", "하나씩, 빨강과 노랑", $"{ColorOf(c, expired)} · {ColorOf(c, soon)}",
            ColorOf(c, expired) == StatusChip.BrushOf(StatusLevel.Error) && ColorOf(c, soon) == StatusChip.BrushOf(StatusLevel.Warning));
        c.Check("토큰에 없는 값", "사용자의 만료·설명이 섞이지 않음", $"만료 없음 {TextBlocks(c).Count(t => t.Text?.Contains(L.T("Rs_NeverExpires")) == true)}줄",
            TextBlocks(c).Count(t => t.Text?.Contains(L.T("Rs_NeverExpires")) == true) == 2 && !Shows(c, "사용자 설명"));
        if (c.Desktop)
        {
            var id = await CopyFromMenuAsync(c, TextBlocks(c).First(t => t.Text == "ci"), "Tables_CopyValue", "tokens-menu");
            c.Check("토큰 칸의 [값 복사]", "사용자까지 붙은 전체 이름", id ?? "없음", id == "alice@pve!ci");
        }

        Choose(c, Name("root@pam", "terraform"), "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Expires") is not null);
        c.Shot("tokens-edit");
        var next = DateTime.Now.AddDays(400).Date;
        Type(c, Field(c, "Table_Expires"), $"{next:yyyy-MM-dd}");
        var sent = Send(c);
        c.WaitFor(() => !Shows(c, soon));
        c.Check("만료 늦추기", "그 사용자의 토큰에 만료만 보내고, 다시 읽으면 색이 없음", Text(sent),
            Text(sent) == $"PUT /access/users/root@pam/token/terraform expire={new DateTimeOffset(next).ToUnixTimeSeconds()}" && !Shows(c, soon));

        Click(c, "Action_Add");
        c.WaitFor(() => FieldOrNull(c, "Table_Name") is not null);
        c.Pump(200);
        c.Shot("tokens-add");
        var users = Combo(c, "Mb_AclUser");
        var first = $"{users.SelectedItem}";
        users.SelectedIndex = users.ItemsSource!.Cast<object>().Select(o => $"{o}").ToList().IndexOf("bob@pve");
        Type(c, Field(c, "Table_Name"), "deploy");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        Confirm(c);
        c.WaitFor(() => HasText(c, "Sec_SecretOnce"));
        var secret = Visible<TextBox>(c).Any(t => t.Text == "bob@pve!deploy");
        CloseSecret(c);
        c.WaitFor(() => Shows(c, "deploy"));
        sent = Requests(c).Single();
        c.Check("토큰 추가", "사용자를 고르고(처음은 나), 비밀 값은 그 토큰 이름으로 한 번", $"{first} | {Text(sent)} | {secret}",
            first == "root@pam" && secret && Text(sent) == "POST /access/users/bob@pve/token/deploy privsep=1" && Rows(c) == 6);

        ClearRequests(c);
        Choose(c, Name("alice@pve", "ci"), "DcTokens_Regenerate");
        c.WaitFor(() => Dialogs.Current is not null);
        var asked = Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => HasText(c, "Sec_SecretOnce"));
        c.Shot("tokens-secret");
        CloseSecret(c);
        c.Check("비밀 새로 만들기", "누구의 토큰인지 묻고 그 토큰만", $"{asked} | {Text(Requests(c).Single())}",
            asked.Contains("alice@pve!ci") && Text(Requests(c).Single()) == "PUT /access/users/alice@pve/token/ci regenerate=1");

        ClearRequests(c);
        Choose(c, Name("root@pam", "backup-old"), "Action_Delete");
        c.WaitFor(() => Dialogs.Current is not null);
        asked = Dialogs.Current!.Message;
        c.Shot("tokens-delete");
        Confirm(c);
        c.WaitFor(() => !Shows(c, "backup-old") && Dialogs.Current is null);
        c.Check("토큰 삭제", "누구의 토큰인지 묻고 줄이 사라짐", $"{asked} | {Text(Requests(c).Single())}",
            asked.Contains("root@pam!backup-old") && Text(Requests(c).Single()) == "DELETE /access/users/root@pam/token/backup-old" && Rows(c) == 5);
        await HomeAsync(c, home);

        // User.Modify 가 없으면 내 것만 고친다
        await UsePrivilegesAsync(c, "VM.Audit,Sys.Audit");
        await OpenDatacenterAsync(c, "DcTokens_Button");
        c.WaitFor(() => Shows(c, "terraform"));
        SelectRow(c, Name("alice@pve", "ci"));
        c.Shot("tokens-lacking");
        var why = L.T("Rs_NeedsPrivilege", "User.Modify");
        c.Check("남의 토큰", "꺼지고 필요한 권한 이름, 삭제도 꺼진 색", $"{WhyOff(c, "Action_Edit")} | {WhyOff(c, "Action_Delete")}",
            ButtonOf(c, "Action_Delete").Foreground == ButtonOf(c, "Action_Edit").Foreground &&
            (c.Desktop ? WhyOff(c, "Action_Edit") == why && WhyOff(c, "Action_Delete") == why && WhyOff(c, "Action_Add") == "켜짐"
                : WhyOff(c, "Action_Edit") != "켜짐" && WhyOff(c, "Action_Delete") != "켜짐" && Shows(c, why)));
        Dialogs.HandleBack();
        c.Pump(300);
        SelectRow(c, Name("root@pam", "terraform"));
        c.Check("내 토큰", "고칠 수 있음", $"{WhyOff(c, "Action_Edit")} | {WhyOff(c, "Action_Delete")}", WhyOff(c, "Action_Edit") == "켜짐" && WhyOff(c, "Action_Delete") == "켜짐");
        Dialogs.HandleBack();
        c.Pump(300);
        Click(c, "Action_Add");
        c.WaitFor(() => FieldOrNull(c, "Table_Name") is not null);
        c.Check("추가", "사용자를 묻지 않고 내 토큰으로", Dialogs.Sheet!.GetVisualDescendants().OfType<TextBlock>().First().Text ?? "",
            HasText(c, "DcTokens_AddTitle", "root@pam") && !Visible<ComboBox>(c).Any(b => b.FindAncestorOfType<FormSheet>() is not null));
        Dialogs.HandleBack();
        await HomeAsync(c, home);
        await UsePrivilegesAsync(c, "0");
        c.Fake("all_tokens=0");
        c.Fake("version=0");
        await c.Wait(c.Session.Api.GetVersionAsync());

        // 휴대폰 카드의 제목은 토큰의 전체 이름이다
        string Name(string user, string token) => c.Desktop ? token : $"{user}!{token}";

        static string InOrder(CheckContext c, params string[] names) => string.Join(' ', TextBlocks(c)
            .Select(t => (Name: names.FirstOrDefault(n => t.Text == n || t.Text?.EndsWith("!" + n, StringComparison.Ordinal) == true), At: t))
            .Where(t => t.Name is not null).OrderBy(t => t.At.TranslatePoint(default, c.Window)!.Value.Y).Select(t => t.Name));

        static object? ColorOf(CheckContext c, string text) => TextBlocks(c).Single(t => t.Text == text).Foreground;

        static void CloseSecret(CheckContext c)
        {
            ClickAt(c, Visible<Button>(c).Where(b => LabelOf(b) == L.T("Common_Copy")).ElementAt(1));
            Click(c, "Common_Close");
            c.WaitFor(() => Dialogs.Sheet is null);
            c.Pump(500);
        }
    }

    // ---------------------------------------------------------------- 백업 서버 저장소의 암호화 키

    /// <summary>만든 키는 보관해야 닫히고, 있는 키를 바꾸거나 지우려면 잃는 것을 알리고 이름을 적게 한다. 앱에는 키가 남지 않는다.</summary>
    private static async Task KeysAsync(CheckContext c)
    {
        const string keyFile = """{"kdf":null,"data":"b3duLWtleS1maWxl","fingerprint":"0a:1b:2c:3d:4e:5f:60:71:82:93:a4:b5:c6:d7:e8:f9:0a:1b:2c:3d:4e:5f:60:71:82:93:a4:b5:c6:d7:e8:f9"}""";
        SavedFile.Use(c.Window);
        await OpenDatacenterAsync(c, "DcTab_Storage");
        c.WaitFor(() => Shows(c, "pbs-main"));

        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is not null);
        var chooser = Dialogs.Sheet;
        Combo(c, "Table_Type").SelectedItem = L.T("StorageType_Pbs");
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Sheet is not null && Dialogs.Sheet != chooser);
        c.Pump(300);
        foreach (var (label, value) in new[]
                 {
                     ("Table_Id", "pbs-safe"), ("DcStorage_Server", "10.0.0.7"), ("DcUsers_UserName", "backup@pbs"),
                     ("DcStorage_Password", "pw-1"), ("DcStorage_Datastore", "main")
                 }) Type(c, Field(c, label), value);
        ChooseKey(c, 1);
        c.Shot("keys-add");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("keys-add-confirm");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Rs_KeyTitle"));
        c.Shot("keys-made");
        var sent = Requests(c).Single();
        var made = Visible<TextBox>(c).Single().Text!;
        c.Check("저장소를 만들며 키도 만들기", "autogen 으로 보내고 서버가 만든 키를 보임", $"{Text(sent)} → {made[..40]}…",
            Text(sent).StartsWith("POST /storage ") && Has(sent, "storage=pbs-safe", "encryption-key=autogen", "type=pbs") && !sent.Keys.Any(k => k.StartsWith('_')) &&
            made.Contains("\"data\""));

        c.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        c.Pump(300);
        var toast = Dialogs.ToastText;
        Dialogs.HandleBack();
        c.Pump(300);
        c.Shot("keys-made-esc");
        c.Check("보관하지 않고 닫기", "Esc 와 뒤로로 닫히지 않고 까닭을 알림, [닫기]는 꺼짐", $"{toast} · [닫기] {WhyOff(c, "Common_Close")}",
            HasText(c, "Rs_KeyTitle") && toast == L.T("Rs_KeyKeepFirst") && WhyOff(c, "Common_Close") != "켜짐");
        Click(c, "Rs_KeySave");
        c.WaitFor(() => WhyOff(c, "Common_Close") == "켜짐");
        c.Shot("keys-saved");
        c.Check("파일로 저장", "받은 키 그대로, 저장하면 [닫기]가 켜짐", $"{Path.GetFileName(SavedFile.Last)} · [닫기] {WhyOff(c, "Common_Close")}",
            Path.GetFileName(SavedFile.Last) == $"pve-{c.Session.Api.Profile.Host}-storage-pbs-safe.enc" && File.ReadAllText(SavedFile.Last!) == made &&
            WhyOff(c, "Common_Close") == "켜짐" && !HasText(c, "Rs_KeyKeepFirst"));
        File.Delete(SavedFile.Last!);
        Click(c, "Common_Close");
        c.WaitFor(() => Dialogs.Sheet is null && Shows(c, "pbs-safe"));

        // 바꾸기 — 잃는 것을 알리고 이름을 적어야 보낸다. 이름을 적었으면 다시 묻지 않는다
        Choose(c, "pbs-safe", "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "DcStorage_Password") is not null);
        c.Pump(300);
        var print = Fingerprint(made)[..23];
        TextBlocks(c).First(t => t.Text?.Contains(print) == true).BringIntoView();
        c.Pump(200);
        c.Shot("keys-edit");
        c.Check("키가 있는 저장소", "지문의 앞부분, 고르기 전에는 이름을 묻지 않음", print,
            Shows(c, L.T("Rs_KeyNow", print)) && !Shows(c, L.T("Rs_KeyLoss", "pbs-safe")) && NameBox(c) is null);
        ChooseKey(c, 1);
        c.Shot("keys-replace");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(300);
        Type(c, NameBox(c)!, "pbs-main");
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("keys-replace-name");
        c.Check("이름을 적지 않거나 다르게", "보내지 않음", string.Join(" / ", SheetErrors(c)),
            Requests(c).Count == 0 && Dialogs.Current is null && SheetErrors(c).Contains(L.T("Action_TypeToConfirmMismatch", "pbs-safe")));
        Type(c, NameBox(c)!, "pbs-safe");
        Click(c, "Common_Ok");
        c.WaitFor(() => HasText(c, "Rs_KeyTitle"));
        sent = Requests(c).Single();
        var second = Visible<TextBox>(c).Single().Text!;
        c.Check("이름을 적으면", "한 번 더 묻지 않고 보내며 새 키를 보임", Text(sent),
            Text(sent).StartsWith("PUT /storage/pbs-safe ") && Has(sent, "encryption-key=autogen") && sent.Keys.Except(["method", "path", "encryption-key", "digest"]).Count() == 0 &&
            second != made);
        if (c.Desktop)
        {
            Visible<TextBox>(c).Single().Focus();
            c.Window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
            c.Window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
            c.Pump(200);
        }
        else
        {
            Click(c, "Common_Copy");
        }

        var copied = Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(c.Window.Clipboard!);
        await c.Wait(copied);
        c.Check("복사", "키 그대로(PC 는 Ctrl+A·Ctrl+C), 복사해도 [닫기]가 켜짐", $"[닫기] {WhyOff(c, "Common_Close")}", copied.Result == second && WhyOff(c, "Common_Close") == "켜짐");
        Dialogs.HandleBack();
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Pump(500);

        // 지우기
        Choose(c, "pbs-safe", "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "DcStorage_Password") is not null);
        c.Pump(300);
        ChooseKey(c, 3);
        Type(c, NameBox(c)!, "pbs-safe");
        c.Shot("keys-remove");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Pump(400);
        sent = Requests(c).Single();
        c.Check("키 지우기", "delete=encryption-key 만", Text(sent), Has(sent, "delete=encryption-key") && sent.Keys.Except(["method", "path", "delete", "digest"]).Count() == 0);

        // 가지고 있는 키 파일 — 키가 없는 저장소라 이름은 묻지 않는다
        Choose(c, "pbs-safe", "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "DcStorage_Password") is not null);
        c.Pump(300);
        ChooseKey(c, 2);
        ClearRequests(c);
        var wrong = new List<string>();
        foreach (var text in new[] { "", "ssh-ed25519 AAAA", """{"kdf":{"Scrypt":{"n":65536}},"data":"AA"}""" })
        {
            Type(c, Field(c, "Rs_KeyFileText"), text);
            if (text.Length == 0) c.Window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
            Click(c, "Common_Ok");
            c.Pump(200);
            wrong.Add(string.Join(" ", SheetErrors(c)));
            if (text.Contains("Scrypt")) c.Shot("keys-file-password");
        }

        c.Check("쓸 수 없는 키 파일", "빈 칸·다른 파일·암호가 걸린 키는 보내기 전에 알림", string.Join(" / ", wrong),
            Requests(c).Count == 0 && wrong[0].Length > 0 && wrong[1].Contains(L.T("Rs_KeyNotKey")) && wrong[2].Contains(L.T("Rs_KeyHasPassword")) && NameBox(c) is null);
        Type(c, Field(c, "Rs_KeyFileText"), keyFile);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("keys-file-confirm");
        var asked = string.Join(" ", c.Window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Pump(400);
        sent = Requests(c).Single();
        c.Check("키 파일 넣기", "내용 그대로 보내고, 확인 창에는 키를 적지 않으며, 다시 보여 주지 않음", Text(sent)[..60],
            Has(sent, "encryption-key=" + keyFile) && !asked.Contains("b3duLWtleS1maWxl") && Dialogs.Sheet is null);
        Choose(c, "pbs-safe", "Action_Edit");
        c.WaitFor(() => Shows(c, L.T("Rs_KeyNow", "0a:1b:2c:3d:4e:5f:60:71")));
        c.Check("넣은 키의 지문", "저장소 설정에 보임", "", Shows(c, L.T("Rs_KeyNow", "0a:1b:2c:3d:4e:5f:60:71")));
        Dialogs.HandleBack();
        c.Pump(300);

        var folder = Path.GetDirectoryName(ProxmoxClient.Core.Settings.JsonSettingsStore<object>.InAppData("any"))!;
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : [];
        var kept = files.Select(File.ReadAllText).Append(AppLog.ReadAll()).ToList();
        var secrets = new[] { made, second, keyFile }.Select(key => System.Text.Json.Nodes.JsonNode.Parse(key)!["data"]!.GetValue<string>()).ToList();
        c.Check("앱에 남은 키", "설정·기록에 없음", $"설정 파일 {files.Length}개와 앱 기록", !kept.Exists(text => secrets.Exists(text.Contains)));

        static string Fingerprint(string key) => System.Text.Json.Nodes.JsonNode.Parse(key)!["fingerprint"]!.GetValue<string>();

        static TextBox? NameBox(CheckContext c) => FieldOrNull(c, AskName("pbs-safe"));

        static void ChooseKey(CheckContext c, int index)
        {
            var mode = Combo(c, "Rs_EncryptionKey");
            mode.SelectedIndex = index;
            c.Pump(200);
            (NameBox(c) as Control ?? mode).BringIntoView();
            c.Pump(200);
        }
    }

    // ---------------------------------------------------------------- 도우미

    /// <summary>줄을 골라 작업을 누른다 — 휴대폰은 카드를 눌러 연 시트에서.</summary>
    private static void Choose(CheckContext c, string row, string actionKey)
    {
        SelectRow(c, row);
        Click(c, actionKey);
    }

    /// <summary>입력 창을 보내고(확인까지) 서버가 받은 요청 하나.</summary>
    private static IReadOnlyDictionary<string, string> Send(CheckContext c)
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Pump(400);
        return Requests(c).Single();
    }

    private static bool Has(IReadOnlyDictionary<string, string> request, params string[] pairs) =>
        pairs.All(pair => request.GetValueOrDefault(pair.Split('=', 2)[0]) == pair.Split('=', 2)[1]);

    /// <summary>이 권한만 가진 사용자로 다시 로그인한 것처럼. "0" 이면 관리자로 돌아간다.</summary>
    internal static async Task UsePrivilegesAsync(CheckContext c, string privileges)
    {
        c.Fake("privs=" + privileges);
        var read = c.Session.Api.GetPermissionsSummaryAsync();
        await c.Wait(read);
        typeof(ServerSession).GetProperty(nameof(ServerSession.Permissions))!.SetValue(c.Session, read.Result);
    }

    /// <summary>그 작업을 할 수 없는 까닭 — 꺼진 단추의 툴팁, 켜져 있으면 "켜짐", 없으면 "없음".</summary>
    private static string WhyOff(CheckContext c, string labelKey)
    {
        var button = Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T(labelKey));
        return button is null ? "없음" : button.IsEnabled ? "켜짐" : ToolTip.GetTip(button) as string ?? "까닭 없음";
    }

    /// <summary>줄을 연다 — PC 는 두 번 누르기, 휴대폰은 카드 누르기.</summary>
    private static void OpenRow(CheckContext c, string text)
    {
        c.Pump(600); // 앞 클릭과 묶이지 않게
        var cell = TextBlocks(c).First(t => t.Text?.StartsWith(text, StringComparison.Ordinal) == true
                                            && (t.FindAncestorOfType<DataGridRow>() is not null || t.FindAncestorOfType<ListBoxItem>() is not null));
        var at = cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(at);
        for (var i = 0; i < (c.Desktop ? 2 : 1); i++)
        {
            c.Window.MouseDown(at, MouseButton.Left);
            c.Window.MouseUp(at, MouseButton.Left);
        }

        c.Pump(400);
    }

    /// <summary>휴대폰의 길게 누르기 — 오른쪽 단추와 같은 신호다.</summary>
    private static void Hold(CheckContext c, Control target)
    {
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseDown(at, MouseButton.Right);
        c.Window.MouseUp(at, MouseButton.Right);
        c.Pump(400);
    }

    private static string Progress(CheckContext c) =>
        Dialogs.Sheet?.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Text?.Contains("/s") == true)?.Text ?? "-";

    private static List<string> ServerLog(string prefix)
    {
        var args = Environment.GetCommandLineArgs();
        using var file = new FileStream(args[Array.IndexOf(args, "--serverlog") + 1], FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return [.. new StreamReader(file).ReadToEnd().Split('\n').Where(line => line.StartsWith(prefix, StringComparison.Ordinal))];
    }
}

/// <summary>파일 저장 창 흉내 — 권하는 이름 그대로 검사 폴더에 저장한다(헤드리스에는 파일 고르기가 없다).</summary>
public class SavedFile : DispatchProxy
{
    public static string? Last { get; private set; }

    /// <summary>끄면 안드로이드처럼 경로 없는 파일을 준다.</summary>
    public static bool HasPath { get; set; } = true;

    public static void Use(TopLevel top)
    {
        typeof(TopLevel).GetField("_storageProvider", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(top, Create<IStorageProvider, SavedFile>());
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "get_CanSave" or "get_CanOpen":
                return true;
            case nameof(IStorageProvider.SaveFilePickerAsync):
                var folder = Environment.GetCommandLineArgs().SkipWhile(a => a != "--out").ElementAt(1);
                Last = Path.Combine(Path.GetFullPath(folder), ((FilePickerSaveOptions)args![0]!).SuggestedFileName!);
                return Task.FromResult<IStorageFile?>(Create<IStorageFile, SavedFile>());
            case "get_Path":
                return new Uri(HasPath ? Last! : "content://documents/" + Path.GetFileName(Last));
            case "get_Name":
                return Path.GetFileName(Last);
            case nameof(IStorageFile.OpenWriteAsync):
                return Task.FromResult<Stream>(File.Create(Last!));
            default:
                return null;
        }
    }
}
