using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    private static async Task HaAsync(CheckContext c)
    {
        await UseVersionAsync(c, "9.3.1");
        await ResourcesAsync(c);
        await MoveAsync(c);
        await RulesAsync(c);
        await DisarmedAsync(c);
        await ArmAsync(c);
        await RemoveAsync(c);
        await AddAsync(c);
        await MaintenanceAsync(c);
        await UseVersionAsync(c, "9.0.10");
    }

    /// <summary>노드 유지 보수 — 노드 줄에서만 되고, 요청한 때부터 상태에 보인다.</summary>
    private static async Task MaintenanceAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenHaAsync(c, "DcHa_Status");
        c.WaitFor(() => HasText(c, "Dc2_HaNode", "pve2"));
        SelectRow(c, L.T("Dc2_HaNode", "pve2"));
        ClearRequests(c);
        ClickTool(c, "Dc2_MaintenanceOn");
        var asked = Asked(c);
        c.Shot("ha-maintenance-ask");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Tables_State_maintenance_queued"));
        c.Pump(300);
        c.Shot("ha-maintenance-queued");
        c.Check("유지 보수 켜기", "게스트가 옮겨진다는 것과 재부팅해도 유지된다는 것을 말하고, 처리 중이라고 보임", $"{Sent(c)} · {Status(c)}",
            Sent(c) == "PUT /nodes/pve2/maintenance maintenance-mode=enable" && Status(c) == L.T("Dc2_MaintenanceRequested")
            && asked == L.T("Dc2_MaintenanceOnConfirm", "pve2"));

        var reload = Visible<TableTab>(c).First().ReloadAsync();
        c.WaitFor(() => reload.IsCompleted && HasText(c, "Tables_State_maintenance_mode"));
        SelectRow(c, L.T("Dc2_HaNode", "pve2"));
        ClearRequests(c);
        ClickTool(c, "Dc2_MaintenanceOff");
        Confirm(c);
        c.WaitFor(() => Status(c) == L.T("Dc2_MaintenanceEndRequested"));
        c.Check("유지 보수 끄기", "처리되면 끄기만 되고, disable 을 보냄", Sent(c), Sent(c) == "PUT /nodes/pve2/maintenance maintenance-mode=disable");
        await HomeAsync(c, home);

        await UseVersionAsync(c, "9.2.1");
        await OpenHaAsync(c, "DcHa_Status");
        c.WaitFor(() => HasText(c, "Dc2_HaNode", "pve2"));
        SelectRow(c, L.T("Dc2_HaNode", "pve2"));
        c.Check("9.3 전의 HA 상태", "유지 보수 단추가 없음", "", !HasText(c, "Dc2_MaintenanceOn") && !HasText(c, "Dc2_MaintenanceOff"));
        AppServices.Dialogs.CloseSheet(); // 휴대폰은 고른 줄의 상세가 떠 있다
        await HomeAsync(c, home);
    }

    private static async Task OpenHaAsync(CheckContext c, string tabKey)
    {
        await OpenDatacenterAsync(c, "DcTab_Ha");
        c.WaitFor(() => HasText(c, "DcHa_Resources"));
        ClickAt(c, TextBlocks(c).Last(t => t.Text == L.T(tabKey) && t.FindAncestorOfType<DataGrid>() is null)); // 왼쪽 메뉴에도 '상태'가 있다
        c.Pump(500);
    }

    /// <summary>리소스 표 — 요청한 상태가 아니라 실제 상태, 게스트 이름과 지금 있는 노드.</summary>
    private static async Task ResourcesAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        c.Fake("ha_error=101");
        await OpenHaAsync(c, "DcHa_Resources");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "db-01"));
        c.Pump(300);
        c.Shot("ha-resources");
        c.Check("HA 리소스 — 실제 상태", "vm:101 은 요청 상태가 정지여도 '오류'", string.Join(" · ", RowText(c, "db-01")),
            RowText(c, "db-01").Contains(L.T("Tables_State_error")));

        SelectRow(c, "db-01");
        c.Shot("ha-resource-selected");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_MaxRestart") is not null);
        c.Pump(300);
        c.Shot("ha-resource-edit");
        c.Check("HA 리소스 편집", "요청 상태는 실제 상태(오류)가 아니라 정지", $"{Combo(c, "DcHa_Requested").SelectedItem}",
            Combo(c, "DcHa_Requested").SelectedItem as string == L.T("HaState_Stopped") && HasCheck(c, "Dc2_HaRebalance"));
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);

        var row = RowText(c, "web-01");
        SelectRow(c, "web-01");
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_MaxRestart") is not null);
        c.Pump(300);
        c.Shot("ha-resource-defaults");
        var defaults = $"{Field(c, "Table_MaxRestart").Text} · {Field(c, "Table_MaxRelocate").Text} · {Combo(c, "DcHa_Requested").SelectedItem}";
        Type(c, Field(c, "Table_Comment"), "웹 서버(주)");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("HA 리소스 — 기본값으로 만든 것", "서버가 보내지 않는 칸도 기본값으로 보이고, 메모만 고쳐 저장할 수 있음", $"{defaults} | {Status(c)} | {string.Join(" · ", row)}",
            defaults == $"1 · 1 · {L.T("HaState_Started")}" && Status(c) == L.T("DcHa_Updated") && Sent(c).Contains("comment=웹 서버(주)")
            && (!c.Desktop || row.Count(t => t == "1") == 2 && row.Contains(L.T("HaState_Started"))));

        c.Fake("ha_status_fail=1");
        await c.Wait(Visible<TableTab>(c).First().ReloadAsync());
        c.Pump(300);
        c.Check("HA 상태를 못 읽을 때", "목록은 그대로 뜨고 상태는 '알 수 없음'", string.Join(" · ", RowText(c, "db-01")),
            RowText(c, "db-01").Contains(StatusChip.NameOf("unknown")));
        c.Shot("ha-resources-unknown");
        c.Fake("ha_status_fail=0");
        c.Fake("ha_error=0");
        await HomeAsync(c, home);
    }

    /// <summary>옮기기 — 규칙에 막힌 까닭은 창에 두고, 함께 옮겨지는 게스트는 결과 글에.</summary>
    private static async Task MoveAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        c.Fake("ha_error=101");
        c.Fake("ha_block=1");
        await OpenHaAsync(c, "DcHa_Resources");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "db-01"));
        SelectRow(c, "db-01");
        ClearRequests(c);
        ClickTool(c, "DcHa_Migrate");
        c.WaitFor(() => Status(c).Length > 0);
        c.Shot("ha-move-in-error");
        c.Check("오류 상태인 리소스 옮기기", "창을 열지 않고 먼저 할 일을 알림", Status(c),
            Status(c).Contains(L.T("Dc2_HaMoveInError")) && Requests(c).Count == 0);
        c.Fake("ha_error=0");

        SelectRow(c, "web-01");
        ClickTool(c, "DcHa_Migrate");
        c.WaitFor(() => HasText(c, "Table_Target"));
        c.Pump(200);
        Combo(c, "Table_Target").SelectedIndex = 0;
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("ha-move-blocked");
        string blocked = L.T("Dc2_HaMoveBlocked", $"{L.T("Dc2_HaBlockApart", "db-01 (vm:101)")}, {L.T("Dc2_HaBlockNode", "web-01 (vm:100)")}");
        c.Check("규칙에 막힌 이전", "창을 둔 채 막는 게스트와 까닭", SheetError(c), SheetError(c) == blocked);

        c.Fake("ha_block=0");
        c.Fake("ha_comigrate=1");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Contains(L.T("DcHa_MoveRequested")));
        c.Shot("ha-move-together");
        c.Check("함께 옮겨지는 게스트", "결과 글에 이름", Status(c), Status(c).Contains(L.T("Dc2_HaMovedTogether", "dns (ct:200), db-01 (vm:101)")));
        c.Fake("ha_comigrate=0");

        SelectRow(c, "web-01");
        ClickTool(c, "DcHa_Relocate");
        c.WaitFor(() => HasText(c, "Table_Target"));
        c.Pump(200);
        Combo(c, "Table_Target").SelectedIndex = 0;
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("재배치", "막는 것이 없으면 요청했다는 글만", $"{Sent(c)} · {Status(c)}",
            Status(c) == L.T("DcHa_MoveRequested") && Sent(c).StartsWith("POST /cluster/ha/resources/vm:100/relocate node="));
        await HomeAsync(c, home);
    }

    /// <summary>좁은 화면·큰 글자에서도 그림만 남지 않는 단추들.</summary>
    private static void KeepsNames(CheckContext c, params string[] labelKeys)
    {
        var width = c.Window.Width;
        var lost = new List<string>();
        foreach (var (narrow, percent) in new[] { (360, 100), (360, 130), (360, 160), (412, 160) })
        {
            c.Window.Width = narrow;
            TextScale.UserPercent = percent;
            c.Pump(500);
            c.Shot($"names-{narrow}-{percent}");
            lost.AddRange(labelKeys.Where(key => !Visible<Button>(c).Any(b => b.Content as string == L.T(key))).Select(key => $"{L.T(key)}({narrow} · {percent}%)"));
        }

        TextScale.UserPercent = 100;
        c.Window.Width = width;
        c.Pump(300);
        c.Check("추가 단추의 이름", "폭 360 이나 큰 글자에서도 보임", $"잃은 이름 [{string.Join(", ", lost)}]", lost.Count == 0);
    }

    /// <summary>충돌해서 적용되지 않는 규칙 — 상태, 표 위의 안내, 까닭, 저장한 뒤의 결과 글.</summary>
    private static async Task RulesAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        c.Fake("ha_conflict=apart-db");
        await OpenHaAsync(c, "DcTab_HaRules");
        c.WaitFor(() => HasText(c, "Tables_State_conflict"));
        c.Pump(300);
        c.Shot("ha-rules");
        c.Check("HA 규칙 — 충돌", "'충돌 - 적용 안 됨'과 표 위의 안내", string.Join(" · ", RowText(c, "apart-db")),
            RowText(c, "apart-db").Contains(L.T("Tables_State_conflict")) && HasText(c, "Dc2_RuleConflicts", 1) &&
            RowText(c, "pin-web").Contains(L.T("Tables_State_ok")));
        if (!c.Desktop) KeepsNames(c, "DcHaRules_AddNode", "DcHaRules_AddResource");

        Button InBanner() => Visible<NoticeBar>(c).First().GetVisualDescendants().OfType<Button>().First();
        var button = InBanner();
        await c.Wait(Visible<TableTab>(c).First().ReloadAsync());
        c.Pump(300);
        c.Check("HA 규칙 — 새로 고침", "안내가 그대로면 단추도 그대로라 초점을 잃지 않음", "", ReferenceEquals(button, InBanner()));
        ClickAt(c, button);
        c.Pump(500);
        c.Shot("ha-rule-reasons");
        c.Check("HA 규칙 — 까닭", "부딪친 규칙 이름이 보임", Texts(c), Texts(c).Contains("conflicts with rule 'pin-web'"));
        await BackAsync(c);

        SelectRow(c, "apart-db");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        c.Pump(200);
        c.Shot("ha-rule-edit");
        Type(c, Field(c, "Table_Comment"), "x");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Contains(L.T("DcHaRules_Updated")));
        c.Check("HA 규칙 — 저장했지만 충돌", "결과 글에 적용되지 않는다는 말", Status(c), Status(c).Contains(L.T("Dc2_RuleSavedConflict")));

        SelectRow(c, "pin-web");
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => HasText(c, "DcHaRules_Affinity"));
        c.Pump(300);
        c.Shot("ha-rule-node-edit");
        c.Check("HA 노드 규칙 — 관계", "서버가 보내지 않으면 기본값(그 노드에서 돌림)", $"{Combo(c, "DcHaRules_Affinity").SelectedItem}",
            Combo(c, "DcHaRules_Affinity").SelectedItem as string == L.T("Dc2_NodesPrefer"));
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);
        c.Fake("ha_conflict=-");
        await HomeAsync(c, home);
    }

    /// <summary>HA 를 해제해 둔 사실이 상태 표와 요약에 보인다.</summary>
    private static async Task DisarmedAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        c.Fake("ha_armed=disarmed");
        c.Fake("ha_error=101");
        await OpenDatacenterAsync(c, "GuestTab_Summary");
        c.WaitFor(() => Problems(c).Length > 0);
        c.Pump(300);
        c.Shot("ha-disarmed-summary");
        c.Check("해제한 HA — 요약", "문제 목록과 HA 카드에 'HA 해제됨', 오류인 게스트는 이름과 함께", Problems(c),
            Problems(c).Contains(L.T("Dc2_ProblemHa_disarmed")) && HasText(c, "Tables_State_disarmed") && Problems(c).Contains("db-01 (vm:101)"));
        c.Fake("ha_error=0");
        await HomeAsync(c, home);

        await OpenHaAsync(c, "DcHa_Status");
        c.WaitFor(() => HasText(c, "Dc2_HaFencing"));
        c.Pump(300);
        c.Shot("ha-disarmed-status");
        var released = TextBlocks(c).Count(t => t.Text == L.T("Tables_State_disarmed"));
        c.Check("해제한 HA — 상태 표", "펜싱·마스터·노드 줄이 모두 'HA 해제됨'", $"{released}줄", released == 4);
        string[] order = [L.T("Table_Quorate"), L.T("Dc2_HaFencing"), L.T("Dc2_HaMaster", "pve1"), L.T("Dc2_HaNode", "pve1"), L.T("Dc2_HaNode", "pve2")];
        var shown = TextBlocks(c).Where(t => order.Contains(t.Text)).OrderBy(t => t.TranslatePoint(default, c.Window)!.Value.Y).Select(t => t.Text!).ToList();
        c.Check("HA 상태 표의 순서", "서버가 섞어 주어도 쿼럼 → 펜싱 → 마스터 → 노드(이름순) · 게스트 줄은 없음", string.Join(" → ", shown),
            shown.SequenceEqual(order) && !TextBlocks(c).Any(t => t.Text == "vm:100"));
        await HomeAsync(c, home);
    }

    /// <summary>해제·다시 켜기 — 지금 상태에 맞는 것만 되고, 해제 창은 되살리지 않는다는 것을 먼저 말한다.</summary>
    private static async Task ArmAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenHaAsync(c, "DcHa_Resources");
        c.WaitFor(() => HasText(c, "Dc2_ProblemHa_disarmed"));
        c.Pump(300);
        c.Shot("ha-disarmed-banner");
        ClearRequests(c);
        ClickAt(c, Visible<NoticeBar>(c).First().GetVisualDescendants().OfType<Button>().First());
        Confirm(c);
        c.WaitFor(() => !HasText(c, "Dc2_ProblemHa_disarmed"));
        c.Check("HA 다시 켜기", "표 위의 안내에서 바로 — 한 번 묻고, 켜지면 안내가 사라짐", $"{Sent(c)} · {Status(c)}",
            Sent(c) == "POST /cluster/ha/status/arm-ha" && Status(c) == L.T("DcHa_Armed"));
        await HomeAsync(c, home);

        await OpenHaAsync(c, "DcHa_Status");
        c.WaitFor(() => HasText(c, "Dc2_HaFencing"));
        ClearRequests(c);
        ClickTool(c, "DcHa_Arm");
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("켜져 있는데 다시 켜기", "묻지도 보내지도 않고 이미 켜져 있다고 알림", $"{Status(c)} · {Requests(c).Count}건",
            Status(c) == L.T("Dc2_AlreadyArmed") && Requests(c).Count == 0);
        ClickTool(c, "DcHa_Disarm");
        c.WaitFor(() => HasText(c, "Dc2_DisarmNotice"));
        c.Pump(200);
        c.Shot("ha-disarm");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c) == L.T("DcHa_Disarmed"));
        c.Check("HA 해제", "창 첫 줄에 되살리지 않는다는 말 · 결과는 '요청했습니다'", $"{Sent(c)} · {Status(c)}",
            Sent(c) == "POST /cluster/ha/status/disarm-ha resource-mode=freeze");
        ClickTool(c, "DcHa_Disarm");
        c.WaitFor(() => Status(c) == L.T("Dc2_AlreadyDisarmed"));
        c.Fake("ha_armed=armed");
        await HomeAsync(c, home);
    }

    /// <summary>HA 에서 빼기 — 영향받는 규칙을 보이고, 규칙에서도 뺄지 고른 대로 보낸다.</summary>
    private static async Task RemoveAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenHaAsync(c, "DcHa_Resources");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "web-01"));
        SelectRow(c, "web-01");
        ClickTool(c, "Dc2_HaRemove");
        c.WaitFor(() => HasCheck(c, "Dc2_HaPurge"));
        c.Pump(200);
        c.Shot("ha-remove");
        var hint = Texts(c);
        ClickAt(c, CheckBoxOf(c, "Dc2_HaPurge"));
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => Status(c) == L.T("DcHa_Deleted"));
        c.Check("HA 에서 빼기", "함께 지워질 규칙과 하나만 남는 규칙을 말하고, 끄면 purge=0 · 다시 묻지 않음", Sent(c),
            Sent(c) == "DELETE /cluster/ha/resources/vm:100 purge=0" &&
            hint.Contains(L.T("Dc2_HaPurgeAlone", "pin-web")) && hint.Contains(L.T("Dc2_HaPurgePair", "apart-db")));

        SelectRow(c, "dns");
        ClickTool(c, "Dc2_HaRemove");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("ha-remove-plain");
        ClearRequests(c);
        Confirm(c);
        c.WaitFor(() => Status(c) == L.T("DcHa_Deleted"));
        c.Check("규칙에 없는 게스트 빼기", "확인 창 하나로", Sent(c), Sent(c) == "DELETE /cluster/ha/resources/ct:200");

        await HomeAsync(c, home);
    }

    /// <summary>HA 에 넣기 — 요청 상태가 고른 게스트를 따라, 꺼 둔 게스트를 넣어도 켜지지 않는다.</summary>
    private static async Task AddAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenHaAsync(c, "DcHa_Resources");
        ClickTool(c, "Action_Add");
        c.WaitFor(() => HasText(c, "Dc2_FewVotes", 2));
        var running = Pick("web-01");
        Combo(c, "DcHa_Requested").SelectedItem = L.T("HaState_Disabled");
        c.Pump(200);
        c.Shot("ha-resource-add");
        Combo(c, "DcHa_Requested").SelectedItem = L.T("HaState_Disabled");
        c.Pump(200);
        c.Check("HA 추가 창", "투표가 모자란 것과 '비활성'의 뜻", "", HasText(c, "Dc2_HaDisabledNotice"));
        Combo(c, "DcHa_Requested").SelectedItem = L.T("HaState_Started");

        var stopped = Pick("win11-test");
        c.Shot("ha-resource-add-off");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c) == L.T("DcHa_Added"));
        c.Check("꺼 둔 게스트를 HA 에 넣기", "목록에 중지됐다고 보이고, 켜진 것은 '시작'·꺼진 것은 '정지'로", $"{running} | {stopped} | {Sent(c)}",
            running == $"vm:100 (web-01) - pve1 = {L.T("HaState_Started")}" &&
            stopped == $"vm:102 (win11-test) - pve2 · {L.T("Status_Stopped")} = {L.T("HaState_Stopped")}" && Sent(c).Contains(" state=stopped"));
        await HomeAsync(c, home);

        string Pick(string guest)
        {
            var picker = Combo(c, "Table_Guest");
            picker.SelectedItem = picker.Items.First(item => $"{item}".Contains(guest));
            c.WaitFor(() => Combo(c, "DcHa_Requested").SelectedItem is not null);
            return $"{picker.SelectedItem} = {Combo(c, "DcHa_Requested").SelectedItem}";
        }
    }
}
