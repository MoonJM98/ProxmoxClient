using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    /// <summary>PCI 매핑 — 빠진 값은 노드에서 읽어 채우고, 실제와 맞지 않으면 저장하기 전에 묻는다.</summary>
    private static async Task MappingAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Mappings");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "gpu-rtx"));
        c.Pump(300);

        Click(c, "Action_Add");
        Type(c, Field(c, "Table_Name"), "gpu-new");
        Field(c, "DcMapping_Map").Text = "node=pve1,path=0000:01:00.1";
        c.Pump(100);
        c.Shot("mapping-add");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("PCI 매핑 — 빠진 값", "노드와 경로만 적어도 네 값이 모두 감", $"{Status(c)} | {Sent(c)}",
            Sent(c).Contains("map=node=pve1,path=0000:01:00.1,id=10de:0fb9,subsystem-id=1462:8c96,iommugroup=16"));

        var wrong = AskAfterEdit(c, "node=pve1,path=0000:99:00.0\nnode=pve1,path=0000:01:00.0,id=10de:2684\nnode=pve1,path=0000:41:00");
        c.Shot("mapping-wrong");
        Refuse(c);
        c.Check("PCI 매핑 — 실제와 다름", "없는 장치·다른 ID·mdev 를 알리고, 취소하면 보내지 않으며 창이 남음", wrong.Replace("\n", " / "),
            wrong.Contains("0000:99:00.0") && wrong.Contains("10de:1c82") && wrong.Contains("0000:41:00:") && Sent(c).Length == 0 &&
            FieldOrNull(c, "DcMapping_Map") is not null);
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);

        var rare = AskAfterEdit(c, "node=pve1,path=0000:3d:00.0");
        Refuse(c);
        c.Check("PCI 매핑 — 보조 프로세서", "서버가 보통 목록에서 빼는 종류도 '없는 장치'라고 하지 않음", rare.Replace("\n", " / "),
            !rare.Contains(L.T("Dc2_PciMissing", "pve1 0000:3d:00.0")));
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);

        c.Fake("node_off=pve2");
        var unknown = AskAfterEdit(c, "node=pve2,path=0000:01:00.0");
        c.Shot("mapping-unknown");
        Confirm(c);
        c.WaitFor(() => Status(c) == L.T("DcMapping_Updated"));
        c.Check("PCI 매핑 — 꺼진 노드", "확인하지 못했다고 알리고, 그래도 저장할 수 있음", $"{unknown.Split('\n')[0]} | {Sent(c)}",
            unknown.StartsWith(L.T("Dc2_PciUnknown", "pve2", "").Trim()) && Sent(c).Contains("map=node=pve2,path=0000:01:00.0"));
        c.Fake("node_off=-");
    }

    private static string AskAfterEdit(CheckContext c, string map)
    {
        SelectRow(c, "gpu-rtx");
        ClearRequests(c);
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "DcMapping_Map") is not null);
        Field(c, "DcMapping_Map").Text = map;
        c.Pump(100);
        Click(c, "Common_Ok");
        return Asked(c);
    }
}
