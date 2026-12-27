using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드 관리의 시스템 화면 — 인증서, 옵션, 복제 작업.</summary>
public static partial class NodeChecks
{
    private static async Task AcmeAsync(CheckContext c)
    {
        c.Fake("acme_staging=1");
        await OpenNodeAsync(c, "pve1", "NodeTab_Certificates");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("pve-ssl.pem") == true));

        OpenAcme(c);
        c.Shot("acme");
        c.Check("ACME 설정 창", "HTTP 도메인을 알리고, 쓰는 도메인과 빈칸 하나만 보임",
            $"HTTP {HasText(c, "Nh_AcmeHttpHint", "a.example.com, b.example.com")} · 도메인 {string.Join(",", Shown())}",
            HasText(c, "Nh_AcmeHttpHint", "a.example.com, b.example.com") && Shown().SequenceEqual([1, 2, 4]));
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Sheet is null);
        c.Check("고치지 않고 확인", "서버에 보내지 않음", $"요청 {Requests(c).Count}개", Requests(c).Count == 0);
        c.Pump(500);

        OpenAcme(c);
        Combo(c, "NodeCert_AcmeAccount").SelectedIndex = 1;
        var sent = Send(c);
        c.Check("계정만 바꾸기", "HTTP 도메인을 남긴 채 acme 만 보냄", Text(sent),
            sent["acme"] == "account=staging,domains=a.example.com;b.example.com" && sent.Keys.All(k => !k.StartsWith("acmedomain")) && sent.ContainsKey("digest"));

        OpenAcme(c);
        Type(c, Field(c, L.T("Nh_AcmeDomain", 1)), "pve9.example.com");
        sent = Send(c);
        c.Check("도메인 하나만 고치기", "그 키만, 플러그인·별칭을 남긴 채 보냄", Text(sent),
            sent["acmedomain0"] == "domain=pve9.example.com,plugin=cf-dns,alias=val.example.net" && !sent.ContainsKey("acme") && !sent.ContainsKey("acmedomain3"));

        OpenAcme(c);
        Type(c, Field(c, L.T("Nh_AcmeDomain", 2)), "bad name");
        Click(c, "Common_Ok");
        c.Check("도메인이 아닌 이름", "칸 아래에 알리고 보내지 않음", SheetError(c), SheetError(c) == L.T("Nh_BadDomain", "bad name"));
        Type(c, Field(c, L.T("Nh_AcmeDomain", 2)), "new.example.com");
        Combo(c, L.T("Nh_AcmePlugin", 2)).SelectedIndex = 1;
        Field(c, L.T("Nh_AcmeDomain", 4)).Clear();
        c.Pump(200);
        c.Shot("acme-edit");
        sent = Send(c);
        c.Check("하나 더하고 하나 비우기", "더한 것은 보내고 비운 것만 지움", Text(sent),
            sent["acmedomain1"] == "domain=new.example.com,plugin=cf-dns" && sent["delete"] == "acmedomain3" && !sent.ContainsKey("acmedomain0"));

        // 창을 연 사이 다른 관리자가 웹에서 고쳤다
        OpenAcme(c);
        c.Fake("acme=account%3Ddefault,domains%3Dc.example.com", "node-config/pve1");
        Type(c, Field(c, L.T("Nh_AcmeDomain", 1)), "late.example.com");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetErrors(c).Count > 0);
        c.Check("그사이 바뀐 설정", "저장하지 않고 알림", SheetError(c), SheetError(c) == L.T("FormDialog_Outdated"));
        Click(c, "Common_Cancel");
        c.WaitFor(() => HasText(c, "Digest_Changed"));
        OpenAcme(c);
        c.Check("다시 열면", "다른 관리자가 넣은 도메인이 보임", $"{HasText(c, "Nh_AcmeHttpHint", "c.example.com")}", HasText(c, "Nh_AcmeHttpHint", "c.example.com"));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);

        IEnumerable<int> Shown() => Enumerable.Range(1, 6).Where(n => FieldOrNull(c, L.T("Nh_AcmeDomain", n)) is not null);
    }

    internal static void OpenAcme(CheckContext c)
    {
        TableAction(c, "NodeCert_AcmeSettings");
        c.WaitFor(() => FieldOrNull(c, L.T("Nh_AcmeDomain", 1)) is not null);
    }

    // ---------------------------------------------------------------- 옵션

    private static async Task OptionsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "GuestTab_Options");
        c.WaitFor(() => HasText(c, "NodeOptions_StartDelay"));

        EditDelay(c, "30");
        var sent = Send(c);
        c.Check("노드 설정 편집", "digest 를 함께 보냄", Text(sent), sent["startall-onboot-delay"] == "30" && sent["digest"].Length == 40);

        EditDelay(c, "60");
        c.Fake("wakeonlan=AA:BB:CC:DD:EE:99", "node-config/pve1");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetErrors(c).Count > 0);
        c.Check("그사이 바뀐 노드 설정", "저장하지 않고 알림", SheetError(c), SheetError(c) == L.T("FormDialog_Outdated"));
        Click(c, "Common_Cancel");
        c.WaitFor(() => Shows(c, "EE:99") && HasText(c, "Digest_Changed"));
        c.Shot("options-outdated");
        c.Check("닫으면", "다시 읽은 값 · 저장하지 않았다는 글은 주의 색", $"{Shows(c, "EE:99")} · 주의 색 {WarnsNotSaved(c)}", Shows(c, "EE:99") && WarnsNotSaved(c));
    }

    private static void EditDelay(CheckContext c, string seconds)
    {
        OpenRow(c, L.T("NodeOptions_StartDelay"));
        c.WaitFor(() => FieldOrNull(c, "NodeOptions_StartDelay") is not null);
        Type(c, Field(c, "NodeOptions_StartDelay"), seconds);
    }

    // ---------------------------------------------------------------- 복제 작업

    private static async Task ReplicationAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenNodeAsync(c, "pve1", "DcTab_Replication");
        c.WaitFor(() => Shows(c, c.Desktop ? "101-0" : "101 db-01"));
        c.Shot("replication");
        if (c.Desktop)
        {
            // 0 ID · 1 게스트 · 2 상태 · 3 대상 · 4 일정 · 5 마지막 · 6 다음
            var rows = RowTexts(c, "100-0", "100-1", "101-0");
            c.Check("복제 상태", "정상 · 꺼짐 · 실패", string.Join(" / ", rows.Select(r => r[2])),
                rows.Select(r => r[2]).SequenceEqual([L.T("Tables_State_ok"), L.T("Tables_State_disabled"), L.T("Tables_State_failed")]));
            c.Check("다음 실행", "꺼 둔 작업은 꺼짐", string.Join(" / ", rows.Select(r => r[6])),
                rows.Select(r => r[6] == L.T("Mb_NextRunOff")).SequenceEqual([false, true, false]) && rows.All(r => r[6] != ""));
            c.Check("일정", "정하지 않은 작업은 서버 기본값", string.Join(" / ", rows.Select(r => r[4])), rows.Select(r => r[4]).SequenceEqual(["*/15", "22:00", "*/15"]));
        }
        else
        {
            var cards = Visible<ListBoxItem>(c).Select(item => string.Join(" ", Texts(item))).ToList();
            c.Check("휴대폰 카드", "'게스트 → 대상'과 상태, 말로 푼 일정", string.Join(" / ", cards), cards[0].StartsWith($"100 web-01 → pve2 {L.T("Tables_State_ok")} {L.T("Dc2_Every15")} · ")
                && cards[1].StartsWith($"100 web-01 → pve3 {L.T("Tables_State_disabled")} {L.T("Dc2_ScheduleAt", L.T("Dc2_EveryDay"), "22:00")} · ")
                && cards[2].StartsWith($"101 db-01 → pve2 {L.T("Tables_State_failed")} {L.T("Dc2_Every15")} · "));
        }

        SelectRow(c, c.Desktop ? "100-1" : "→ pve3");
        var run = Visible<Button>(c).Where(b => LabelOf(b) == L.T("NodeReplication_RunNow")).ToList();
        c.Check("꺼 둔 작업의 [지금 실행]", "누를 수 없음", run.Count == 0 ? "없음" : $"{run[0].IsEffectivelyEnabled} {ToolTip.GetTip(run[0])}",
            run.All(b => !b.IsEffectivelyEnabled));
        c.Shot("replication-off");
        if (!c.Desktop) AppServices.Dialogs.HandleBack();
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Replication");
        c.WaitFor(() => Shows(c, c.Desktop ? "100-0" : "100 web-01"));
        EditReplication(c);
        Type(c, Field(c, "Table_Comment"), "야간 대기용");
        var sent = Send(c);
        c.Check("복제 작업 편집", "digest 를 함께 보냄", Text(sent), sent["comment"] == "야간 대기용" && sent["digest"].Length == 40);

        EditReplication(c);
        c.Fake("rate=10", "replication/100-1");
        Type(c, Field(c, "Table_Comment"), "늦은 편집");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetErrors(c).Count > 0);
        c.Check("그사이 바뀐 복제 작업", "저장하지 않고 알림", SheetError(c), SheetError(c) == L.T("FormDialog_Outdated"));
        Click(c, "Common_Cancel");
        c.WaitFor(() => HasText(c, "Digest_Changed"));
        c.Check("닫으면", "다시 읽었다고 알림", $"{HasText(c, "Digest_Changed")}", HasText(c, "Digest_Changed"));
    }

    private static void EditReplication(CheckContext c)
    {
        SelectRow(c, c.Desktop ? "100-0" : "100 web-01");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
    }
}
