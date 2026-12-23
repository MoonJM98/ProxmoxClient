using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    /// <summary>클러스터·노드의 게스트 일괄 작업 창.</summary>
    private static async Task BulkAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await UseVersionAsync(c, "9.3.1");
        await BulkMigrateAsync(c);
        await HomeAsync(c, home);
        await BulkOnNodeAsync(c);
        await HomeAsync(c, home);
        await UseVersionAsync(c, "8.4.1");
        await NodeChecks.ShowNodeAsync(c, "pve2");
        c.WaitFor(() => HasText(c, "NodePower_BulkMenu"));
        ChooseIn(c, "NodePower_BulkMenu", "NodePower_StartAll");
        c.WaitFor(() => HasText(c, "NodePower_Guests"));
        c.Check("9.1 전의 일괄 시작", "동시 작업 수 칸도 고급도 없음", "", !HasCheck(c, "FormDialog_Advanced") && !HasText(c, "NodePower_MaxWorkers"));
        AppServices.Dialogs.CloseSheet();
        await UseVersionAsync(c, "9.0.10");
    }

    /// <summary>게스트 고르기에서 이것들만 고른다.</summary>
    private static void PickGuests(CheckContext c, params string[] ids)
    {
        var picker = Visible<CheckPicker>(c).First();
        foreach (var item in picker.GetVisualDescendants().OfType<ItemsControl>().First().ItemsSource!.Cast<PickItem>())
            item.IsChecked = ids.Contains(item.Value);
        c.Pump(300);
    }

    private static async Task BulkMigrateAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Search");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "dns"));
        ClickTool(c, "DcBulk_Migrate");
        c.WaitFor(() => HasText(c, "NodePower_Guests"));
        c.Pump(300);
        c.Check("클러스터 일괄 이전 — 처음", "로컬 디스크 이전이 켜져 있고, 고른 것이 없으니 경고도 없음", "",
            CheckBoxOf(c, "NodePower_LocalDisks").IsChecked == true && !Visible<NoticeBar>(c).Any());

        PickGuests(c, "101", "200");
        Pick(c, "Table_Target", "pve1");
        var warning = L.T("Dc2_CtRestartNames", 1, "200 dns");
        c.Shot("bulk-migrate");
        c.Check("켜진 컨테이너를 고름", "껐다 켜며 옮긴다는 경고와 이름", Visible<NoticeBar>(c).FirstOrDefault()?.Text ?? "",
            Visible<NoticeBar>(c).Any(n => n.Text == warning));
        Pick(c, "Table_Target", "pve2");
        c.Check("이미 그 노드에 있는 컨테이너", "옮기지 않으니 경고도 없음", "", !Visible<NoticeBar>(c).Any());
        Pick(c, "Table_Target", "pve1");
        ClickAt(c, CheckBoxOf(c, "GuestLife_Online"));
        c.Check("켠 채로 옮기지 않음", "컨테이너도 재시작하지 않으니 경고가 없고, 켜진 게스트는 못 옮긴다는 안내", "",
            !Visible<NoticeBar>(c).Any() && HasText(c, "Dc2_OnlineHint"));
        ClickAt(c, CheckBoxOf(c, "GuestLife_Online"));

        ClearRequests(c);
        Click(c, "Common_Ok");
        var asked = Asked(c);
        c.Shot("bulk-migrate-confirm");
        c.Check("일괄 이전 — 확인 창", "경고가 확인 글에도 있음", asked, asked.Contains(warning));
        Confirm(c);
        c.WaitFor(() => Status(c) == L.T("DcBulk_Started"));
        c.Check("일괄 이전 — 보낸 값", "로컬 디스크 포함", Sent(c),
            Sent(c).Contains("with-local-disks=1") && Sent(c).Contains("target=pve1"));
    }

    private static async Task BulkOnNodeAsync(CheckContext c)
    {
        await NodeChecks.ShowNodeAsync(c, "pve2");
        c.WaitFor(() => HasText(c, "NodePower_BulkMenu"));
        ChooseIn(c, "NodePower_BulkMenu", "NodePower_MigrateAll");
        c.WaitFor(() => HasText(c, "NodePower_Guests"));
        c.Pump(300);
        c.Shot("bulk-node-migrate");
        c.Check("노드 일괄 이전", "처음부터 모두 고른 채라 컨테이너 경고가 보이고, 로컬 디스크 이전이 켜져 있음", "",
            HasText(c, "Dc2_CtRestartNames", 1, "200 dns") && CheckBoxOf(c, "NodePower_LocalDisks").IsChecked == true);
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);

        ChooseIn(c, "NodePower_BulkMenu", "NodePower_StopAll");
        c.WaitFor(() => HasText(c, "NodePower_Guests"));
        Type(c, Field(c, "NodePower_Timeout"), "9000");
        ShowAdvanced(c);
        Type(c, Field(c, "NodePower_MaxWorkers"), "3");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Check("종료 대기 시간", "두 시간을 넘으면 칸 아래에 알리고 보내지 않음", SheetError(c),
            SheetError(c) == L.T("FormDialog_NumberRange", "0", "7200") && Requests(c).Count == 0);
        c.Shot("bulk-node-stop");
        Type(c, Field(c, "NodePower_Timeout"), "60");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs(c) == L.T("Task_Done", TaskTypes.Name("stopall")));
        c.Shot("bulk-node-stop-done");
        c.Check("노드 일괄 정지", "동시 작업 수를 보내고, 끝나면 알림", $"{Sent(c)} · {Dialogs(c)}",
            Sent(c) == "POST /nodes/pve2/stopall vms=200 timeout=60 force-stop=1 max-workers=3" && Dialogs(c) == L.T("Task_Done", TaskTypes.Name("stopall")));
    }

    private static string Dialogs(CheckContext c) => AppServices.Dialogs.ToastText ?? "";
}
