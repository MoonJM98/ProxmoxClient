using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    /// <summary>풀 — 구성원을 열고, 옮겨 넣고, 풀 단위로 일괄 작업을 한다.</summary>
    private static async Task PoolAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await UseVersionAsync(c, "9.3.1");
        c.Fake("pools=1");
        await OpenDatacenterAsync(c, "DcTab_Pools");
        c.WaitFor(() => HasPool(c, "prod"));
        CreatePool(c);
        await PoolWindowsAsync(c);

        SelectRow(c, "운영 게스트"); // prod
        ClickTool(c, "DcPools_Members");
        c.WaitFor(() => HasPool(c, "web-01"));
        c.Pump(300);
        c.Shot("pool-members");
        AddToPool(c);
        await OpenMemberAsync(c);

        await HomeAsync(c, home);
        await UseVersionAsync(c, "8.0.4");
        await OpenDatacenterAsync(c, "DcTab_Pools");
        c.WaitFor(() => HasPool(c, "dev"));
        SelectRow(c, "개발 샌드박스"); // dev
        ClickTool(c, "DcPools_Members");
        c.WaitFor(() => HasPool(c, "nas"));
        ClickTool(c, "DcPools_AddGuests");
        c.WaitFor(() => HasText(c, "NodePower_Guests"));
        var offered = Offered(c);
        c.Check("8.1 전의 게스트 추가", "다른 풀에 있는 게스트는 목록에 없고 까닭이 보임", offered,
            !offered.Contains("web-01") && offered.Contains("debian-12-template") && HasText(c, "Dc2_PoolGuestsElsewhere"));
        AppServices.Dialogs.CloseSheet();
        c.Fake("pools=-");
        await HomeAsync(c, home);
        await UseVersionAsync(c, "9.0.10");
    }

    private static bool HasPool(CheckContext c, string name) => TextBlocks(c).Any(t => t.Text == name);

    /// <summary>고를 수 있는 게스트들 — 이름과 둘째 줄.</summary>
    private static string Offered(CheckContext c) => string.Join(" | ", Visible<CheckPicker>(c).First().GetVisualDescendants()
        .OfType<ItemsControl>().First().ItemsSource!.Cast<PickItem>().Select(item => $"{item.Title} ({item.Detail})"));

    private static void CreatePool(CheckContext c)
    {
        ClickTool(c, "Action_Add");
        c.WaitFor(() => HasText(c, "Dc2_PoolParent"));
        Type(c, Field(c, "Table_Name"), "1 web");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Check("풀 이름", "못 쓰는 글자면 칸 아래에 알리고 보내지 않음", SheetError(c),
            SheetError(c) == L.T("Dc2_PoolName") && Requests(c).Count == 0);
        Type(c, Field(c, "Table_Name"), "web");
        Pick(c, "Dc2_PoolParent", "prod");
        c.Shot("pool-add");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasPool(c, "prod/web"));
        c.Check("풀 안에 풀 만들기", "부모 이름을 앞에 붙여 보냄", Sent(c), Sent(c) == "POST /pools poolid=prod/web");
    }

    private static async Task PoolWindowsAsync(CheckContext c)
    {
        SelectRow(c, "운영 게스트"); // prod
        ClickTool(c, "DcTab_Permissions");
        c.WaitFor(() => HasPool(c, "/pool/prod"));
        c.Pump(300);
        c.Shot("pool-permissions");
        c.Check("풀 권한", "이 풀에 준 권한만", "", HasText(c, "Dc2_PoolAclHint") && !Texts(c).Contains("auditors"));
        await BackAsync(c);

        SelectRow(c, "운영 게스트"); // prod
        if (PlatformInfo.IsDesktop) ClickMenu(c, "NodePower_BulkMenu", "DcBulk_Shutdown");
        else ClickTool(c, "DcBulk_Shutdown");
        c.WaitFor(() => HasText(c, "NodePower_Guests"));
        c.Pump(300);
        c.Shot("pool-bulk");
        c.Check("풀 단위 일괄 종료", "이 풀의 게스트만, 모두 고른 채로", $"{Offered(c)} · {Visible<CheckPicker>(c).First().Value}",
            Visible<CheckPicker>(c).First().Value == "100,200" && !Offered(c).Contains("db-01"));
        AppServices.Dialogs.CloseSheet();
        c.Pump(300);
    }

    private static void AddToPool(CheckContext c)
    {
        ClickTool(c, "DcPools_AddGuests");
        c.WaitFor(() => HasText(c, "NodePower_Guests"));
        var offered = Offered(c);
        PickGuests(c, "101", "102");
        c.Shot("pool-add-guests");
        var moves = L.T("Dc2_PoolMoves", 1, "102 win11-test (dev)");
        c.Check("게스트 추가 — 고르기", "이미 든 게스트는 없고, 다른 풀에 있는 것은 풀 이름과 함께 옮겨진다고 알림", offered,
            !offered.Contains("web-01") && offered.Contains(L.T("Dc2_PickPool", "dev")) && Visible<NoticeBar>(c).Any(n => n.Text == moves));
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasPool(c, "win11-test"));
        c.Check("게스트 추가 — 옮기기", "allow-move 를 함께 보내고 구성원이 됨", Sent(c), Sent(c) == "PUT /pools vms=101,102 allow-move=1 poolid=prod");

        ClickTool(c, "Dc2_PoolAddVnet");
        c.WaitFor(() => HasText(c, "DcSdn_Vnet"));
        Pick(c, "DcSdn_Vnet", "vnet200");
        var plain = HasText(c, "Dc2_PoolVlan");
        Pick(c, "DcSdn_Vnet", "vnet100");
        Pick(c, "Dc2_PoolVlan", L.T("Dc2_VlanOne"));
        Type(c, Field(c, "DcSdn_Tag"), "100");
        c.Shot("pool-add-vnet");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasPool(c, "vnet100.100 (prod)"));
        c.Check("VNet 추가", "VLAN 을 나누는 VNet 만 태그를 묻고, 태그까지 보냄", $"{plain} · {Sent(c)}",
            !plain && Sent(c) == "PUT /pools network=vnet/prod/vnet100/100 poolid=prod");

        SelectRow(c, "vnet0 (zone1)");
        ClearRequests(c);
        ClickTool(c, "DcPools_RemoveMember");
        Confirm(c);
        c.WaitFor(() => !HasPool(c, "vnet0 (zone1)"));
        c.Check("풀에서 VNet 빼기", "network 로 보냄", Sent(c), Sent(c) == "PUT /pools delete=1 network=vnet/zone1/vnet0 poolid=prod");
    }

    private static async Task OpenMemberAsync(CheckContext c)
    {
        var members = c.Nav.CurrentPage;
        SelectRow(c, "web-01");
        if (PlatformInfo.IsDesktop) c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        else ClickTool(c, "TableTab_Open");
        c.WaitFor(() => c.Nav.CurrentPage != members);
        c.Pump(600);
        c.Shot("pool-member-open");
        c.Check("구성원 열기", "그 게스트의 화면이 열림", $"{c.Nav.CurrentPage?.Header}", c.Nav.CurrentPage?.Header?.ToString()?.Contains("web-01") == true);
        await BackAsync(c);
    }
}
