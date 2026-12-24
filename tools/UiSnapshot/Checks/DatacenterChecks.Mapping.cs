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

        // 형식을 외우지 않고 고른다
        var pci = PickDevices(c, "gpu-pick", null, "0000:01:00 ", "0000:3d:00.0 ");
        c.Check("PCI 매핑 — 골라서 적기", "노드와 장치를 고를 때마다 한 줄이 생기고 고른 것은 비워짐, 나머지 값은 저장할 때 채움", pci,
            pci.StartsWith("node=pve1,path=0000:01:00 + node=pve1,path=0000:3d:00.0 | 비움 | ")
            && pci.Contains("map=node=pve1,path=0000:01:00,id=10de:1c82,subsystem-id=1462:8c96,iommugroup=16")
            && pci.Contains("node=pve1,path=0000:3d:00.0,id=8086:37c8") && !pci.Contains("_node"));
        var usb = PickDevices(c, "dongle", "DcMapping_Usb", "046d:c52b ");
        c.Check("USB 매핑 — 골라서 적기", "그 노드에 꽂힌 장치에서 고르고, 허브는 없음", usb,
            usb.StartsWith("node=pve1,id=046d:c52b | 비움 | ") && !usb.Contains("1d6b:0002") && usb.Contains("map=node=pve1,id=046d:c52b"));
        var dir = PickDevices(c, "share", "DcMapping_Dir");
        c.Check("디렉터리 매핑 — 노드 고르기", "노드를 고르면 줄이 생겨 경로만 이어 적음", dir,
            dir.StartsWith("node=pve1,path=/mnt/share | 비움 | ") && dir.Contains("map=node=pve1,path=/mnt/share"));
    }

    /// <summary>[추가] 창에서 노드와 장치를 골라 저장한다 — "생긴 줄들 | 고른 것이 비워졌나 | 고를 수 있던 장치 | 보낸 것".</summary>
    private static string PickDevices(CheckContext c, string name, string? tabKey, params string[] devices)
    {
        if (tabKey is not null)
        {
            Click(c, tabKey);
            c.Pump(500);
        }

        Click(c, "Action_Add");
        c.WaitFor(() => FieldOrNull(c, "DcMapping_Map") is not null);
        if (!Fields().Exists(f => f.LabelKey == "Table_Node"))
        {
            AppServices.Dialogs.CloseSheet();
            c.Pump(300);
            return "고르는 칸이 없음";
        }

        Type(c, Field(c, "Table_Name"), name);
        var offered = "";
        if (devices.Length == 0) PickItem(c, "Table_Node", "pve1");
        foreach (var device in devices)
        {
            PickItem(c, "Table_Node", "pve1");
            var box = Combo(c, "Table_Device");
            c.WaitFor(() => box.Items.Count > 1);
            offered = string.Join(", ", box.Items);
            PickItem(c, "Table_Device", device, $"mapping-pick-{name}");
        }

        if (devices.Length == 0) Field(c, "DcMapping_Map").Text += "/mnt/share";
        var lines = $"{Field(c, "DcMapping_Map").Text}".Replace("\n", " + ");
        var cleared = $"{Combo(c, "Table_Node").SelectedItem}" == L.T("FormDialog_Pick");
        c.Shot($"mapping-picked-{name}");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Sheet is null);
        c.Pump(300);
        return $"{lines} | {(cleared ? "비움" : "남음")} | {offered} | {Sent(c)}";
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
