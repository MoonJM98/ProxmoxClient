using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    private static async Task NotifyAsync(CheckContext c)
    {
        await UseVersionAsync(c, "9.3.1");
        await MatchersAsync(c);
        await TargetsAsync(c);
        await UseVersionAsync(c, "9.0.10");
    }

    private static async Task OpenNotifyAsync(CheckContext c, string tabKey, string row)
    {
        await OpenDatacenterAsync(c, "DcTab_Notifications");
        c.WaitFor(() => HasText(c, tabKey));
        ClickAt(c, TextBlocks(c).Last(t => t.Text == L.T(tabKey)));
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == row));
        c.Pump(400);
    }

    private static void Edit(CheckContext c, string row)
    {
        SelectRow(c, row);
        ClearRequests(c);
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => HasText(c, "Table_Comment") && FieldOrNull(c, "Table_Comment") is not null);
        c.Pump(300);
    }

    /// <summary>알림 규칙 — 웹이 만든 조건은 문장으로 보이고 저장해도 남는다. 옛 방식은 골라서 고친다.</summary>
    private static async Task MatchersAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenNotifyAsync(c, "DcNotify_MatchersTab", "backup-hours");
        c.Shot("notify-matchers");
        const string condition = "(월~금 09:00-17:00 또는 심각도 경고·오류) 그리고 유형 = 백업";
        c.Check("알림 규칙 — 조건", "웹(9.3)에서 만든 조건이 문장으로 보임", string.Join(" · ", RowText(c, "backup-hours")),
            !IsKorean || RowText(c, "backup-hours").Exists(t => t.Contains(condition)));

        Edit(c, "backup-hours");
        c.Shot("notify-matcher-expression");
        Type(c, Field(c, "Table_Comment"), "x");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("알림 규칙 — 웹에서 만든 규칙 고치기", "조건 칸을 보내지 않아 저장되고 조건이 남음", $"{Status(c)} | {Sent(c)}",
            Status(c) == L.T("DcNotify_Updated") && !Sent(c).Contains("invert-match") && !Sent(c).Contains("mode=") && Sent(c).Contains("comment=x"));

        Edit(c, "nightly");
        c.Shot("notify-matcher-edit");
        ClickAt(c, Visible<CheckBox>(c).First(b => b.Content as string == (IsKorean ? "토" : "Sat")));
        Type(c, Field(c, "Dc2_TimeRange"), "25-26");
        Click(c, "Common_Ok");
        c.Check("알림 규칙 — 시간대 형식", "보내기 전에 칸 아래에서 알림", SheetError(c), SheetError(c) == L.T("Dc2_BadTimeRange"));
        Type(c, Field(c, "Dc2_TimeRange"), "21:00-23:30");
        Visible<CheckPicker>(c).First().BringIntoView(); // 화면 밖의 줄은 만들어져 있지 않다
        c.Pump(200);
        ClickAt(c, Visible<CheckBox>(c).First(b => (b.Content as string ?? LabelOf(b)).Contains(L.T("Dc2_NotifyType_fencing"))));
        c.Shot("notify-matcher-edited");
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("notify-matcher-confirm");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("알림 규칙 — 고르기로 고친 조건", "필드와 일정이 서버 형식으로 감", $"{Status(c)} | {Sent(c)}",
            Sent(c).Contains("match-field=exact:type=fencing,replication,vzdump\nregex:hostname=^pve")
            && Sent(c).Contains("match-calendar=mon..sat 21:00-23:30"));

        SelectRow(c, "default-matcher");
        c.Shot("notify-matcher-builtin");
        ClickTool(c, "Dc2_ResetBuiltIn");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("notify-matcher-reset");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("알림 규칙 — 되돌리기", "'삭제했습니다'가 아니라 되돌렸다고 알림", Status(c), Status(c) == L.T("Dc2_ResetDone"));
        await HomeAsync(c, home);
    }

    /// <summary>알림 대상 — 받는 사람 고르기, Webhook 비밀 값, 그사이 바뀐 설정.</summary>
    private static async Task TargetsAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenNotifyAsync(c, "DcNotify_TargetsTab", "mail-admin");
        c.Shot("notify-targets");

        Edit(c, "mail-admin");
        c.Shot("notify-target-mail");
        Type(c, Field(c, "Dc2_MailTo"), "a@example.com, b@example.com");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("알림 대상 — 받는 주소", "쉼표로 적어도 주소마다 하나씩 감", $"{Status(c)} | {Sent(c)}",
            Status(c) == L.T("DcNotify_Updated") && Sent(c).Contains("mailto=a@example.com\nb@example.com"));

        Edit(c, "chat-hook");
        c.Shot("notify-target-webhook");
        var secrets = Field(c, "Dc2_Secrets");
        secrets.Text = "token:\nnew:";
        Click(c, "Common_Ok");
        c.Check("Webhook 비밀 값 — 새 이름에 값이 없음", "보내기 전에 알림", SheetError(c), SheetError(c) == L.T("Dc2_SecretsBad"));
        secrets.Text = "token:\nnew: s3cret";
        c.Pump(100);
        c.Shot("notify-target-secrets");
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("notify-target-confirm");
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("Webhook 비밀 값", "그대로 둔 것은 이름만, 새 것은 값과 함께, 지운 것은 빠짐 · 확인 창에 값이 안 보임", Sent(c),
            Sent(c).Contains("secret=name=token\nname=new,value=czNjcmV0") && !asked.Contains("s3cret"));

        c.Fake("digest=stale");
        Edit(c, "chat-hook");
        Type(c, Field(c, "Table_Comment"), "x");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("notify-target-stale");
        c.Check("알림 대상 — 그사이 바뀐 설정", "덮어쓰지 않고, 적은 값을 둔 채 알림", SheetError(c), SheetError(c) == L.T("FormDialog_Outdated"));
        AppServices.Dialogs.CloseSheet();
        c.Fake("digest=-");
        await HomeAsync(c, home);
    }

    /// <summary>메트릭 서버 — 고른 프로토콜에 쓰는 칸만 보인다.</summary>
    private static async Task MetricsAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Metrics");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "influx1"));
        Click(c, "Action_Add");
        c.WaitFor(() => HasText(c, "DcMetrics_AddTitle"));
        Click(c, "Common_Ok");
        c.WaitFor(() => FieldOrNull(c, "DcRealms_Port") is not null);
        c.Pump(300);
        ShowAdvanced(c);
        c.Shot("metrics-udp");
        c.Check("InfluxDB — UDP", "MTU 만 보이고 조직·토큰·제한 시간은 없음", "",
            HasText(c, "NodeNetwork_Mtu") && !HasText(c, "DcMetrics_Organization") && !HasText(c, "DcMetrics_Token") &&
            !HasText(c, "DcMetrics_Timeout") && !HasCheck(c, "DcRealms_Verify"));
        Pick(c, "DcMetrics_Protocol", "HTTPS");
        c.Shot("metrics-https");
        c.Check("InfluxDB — HTTPS", "조직·버킷·토큰·제한 시간·인증서 확인이 보이고 MTU 는 없음", "",
            !HasText(c, "NodeNetwork_Mtu") && HasText(c, "DcMetrics_Organization") && HasText(c, "DcMetrics_Token") &&
            HasText(c, "DcMetrics_Timeout") && CheckBoxOf(c, "DcRealms_Verify").IsChecked == true);
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);

        SelectRow(c, "influx1");
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "DcRealms_Port") is not null);
        c.Pump(300);
        Pick(c, "DcMetrics_Protocol", "UDP");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("InfluxDB — UDP 로 바꿈", "쓰지 않는 값과 '인증서 확인 안 함'을 지움", Sent(c),
            Sent(c).Contains("influxdbproto=udp") && Sent(c).Contains("delete=organization,bucket,api-path-prefix,max-body-size,verify-certificate"));

        SelectRow(c, "graphite1");
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "DcRealms_Port") is not null);
        c.Pump(300);
        var udp = HasText(c, "NodeNetwork_Mtu") && !HasText(c, "DcMetrics_Timeout");
        Pick(c, "DcMetrics_Protocol", "TCP");
        c.Check("Graphite", "UDP 는 MTU, TCP 는 제한 시간", "", udp && !HasText(c, "NodeNetwork_Mtu") && HasText(c, "DcMetrics_Timeout"));
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);
    }
}
