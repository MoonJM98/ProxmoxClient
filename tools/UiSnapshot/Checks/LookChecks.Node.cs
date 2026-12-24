using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드의 입력 창 — 네트워크 장치와 옵션.</summary>
public static partial class LookChecks
{
    private static async Task NetworkAsync(CheckContext c, Page? home)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Network");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "vmbr0"));

        // 브리지 — 비어 있는 이름, 이미 있는 이름, VLAN 범위
        AddInterface(c, "NodeNetwork_AddBridge");
        var filled = Field(c, "Table_Name").Text;
        var before = FieldOrNull(c, "Lk_NetVids") is null;
        ClickAt(c, CheckBoxOf(c, "NodeNetwork_VlanAware"));
        c.Pump(200);
        Type(c, Field(c, "Lk_NetVids"), "1-10");
        Type(c, Field(c, "Table_Name"), "vmbr1");
        Type(c, Field(c, "NodeNetwork_BridgePorts"), "eno4");
        c.Shot("net-bridge-wrong");
        var wrong = SheetErrors(c);
        c.Check("새 브리지의 이름", "비어 있는 첫 번호로 채우고, 이미 있으면 칸 아래에 알림", $"{filled} · {string.Join(" · ", wrong)}",
            filled == "vmbr3" && wrong.SequenceEqual([L.T("Lk_NetTaken", "vmbr1"), L.T("Lk_NetVidsBad", "1-10")]));
        c.Check("쓰지 않는 장치", "포트 칸 아래에 이름을 알림", "", HasText(c, "Lk_NetFree", "eno4"));
        Type(c, Field(c, "Table_Name"), filled!);
        Type(c, Field(c, "Lk_NetVids"), "10,20 30-40");
        c.Shot("net-bridge");
        var sent = SendSheet(c);
        c.Check("VLAN 번호 범위", "VLAN 인식을 켰을 때만 보이고, 띄어 적은 목록으로 보냄", $"켜기 전 숨김 {before} · {Text(sent)}",
            before && sent["iface"] == "vmbr3" && sent["bridge_vlan_aware"] == "1" && sent["bridge_vids"] == "10 20 30-40");

        // 본드 — 모드마다 필요한 칸만
        AddInterface(c, "NodeNetwork_AddBond");
        filled = Field(c, "Table_Name").Text;
        var active = Shown(c);
        Type(c, Field(c, "NodeNetwork_Slaves"), "eno2 eno4");
        Type(c, Field(c, "Lk_NetPrimary"), "eno1");
        Click(c, "Common_Ok");
        c.Shot("net-bond-wrong");
        var refused = SheetError(c);
        var offered = PickFrom(c, "Lk_NetPrimary", "eno4", "net-bond-primary");
        sent = SendSheet(c);
        c.Check("새 본드의 주 장치", "묶은 장치 가운데서만 고름", $"{filled} · {refused} · 목록 {offered} · {Text(sent)}",
            filled == "bond1" && refused == L.T("Lk_NetPrimaryBad", "eno1") && offered == "eno2 eno4" && sent["bond-primary"] == "eno4" && !sent.ContainsKey("bond_xmit_hash_policy"));

        AddInterface(c, "NodeNetwork_AddBond");
        Type(c, Field(c, "NodeNetwork_Slaves"), "eno4");
        Combo(c, "NodeNetwork_BondMode").SelectedIndex = 4; // 802.3ad
        c.Pump(200);
        var lacp = Shown(c);
        Combo(c, "Lk_NetHash").SelectedIndex = 3;
        c.Pump(200);
        Combo(c, "Lk_NetHash").BringIntoView();
        c.Shot("net-bond-hash");
        sent = SendSheet(c);
        c.Check("본드의 해시 정책", "802.3ad 에서만 보이고 고른 대로 보냄", $"active-backup: {active} · 802.3ad: {lacp} · {Text(sent)}",
            active == L.T("Lk_NetPrimary") && lacp == L.T("Lk_NetHash") && sent["bond_mode"] == "802.3ad" && sent["bond_xmit_hash_policy"] == "layer3+4" && !sent.ContainsKey("bond-primary"));

        // 있던 본드의 모드를 바꾸면 쓰지 않게 된 값은 지운다
        ClickAt(c, TextBlocks(c).Where(t => t.Text == "bond0").MinBy(t => Box(c, t).Left)!); // 이름 칸 — vmbr1 의 포트 칸에도 같은 글이 있다
        c.Pump(300);
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "NodeNetwork_Slaves") is not null);
        c.Pump(300);
        c.Shot("net-bond-edit");
        var kept = Combo(c, "Lk_NetHash").SelectedIndex;
        Combo(c, "NodeNetwork_BondMode").SelectedIndex = 0;
        c.Pump(200);
        sent = SendSheet(c);
        c.Check("본드 모드 바꾸기", "정해 둔 해시 정책이 보이고, 필요 없는 모드로 바꾸면 지움", $"고른 것 {kept} · {Text(sent)}",
            kept == 3 && sent["bond_mode"] == "active-backup" && sent["delete"].Split(',').Contains("bond_xmit_hash_policy"));
        await HomeAsync(c, home);

        static string Shown(CheckContext c) => string.Join(" ", new[] { "Lk_NetPrimary", "Lk_NetHash" }.Select(key => L.T(key)).Where(text => Shows(c, text)));
    }

    private static async Task NodeOptionsAsync(CheckContext c, Page? home)
    {
        // 위치는 9.2 부터 — 그 전 서버에는 줄이 없다
        await OpenNodeAsync(c, "pve1", "GuestTab_Options");
        c.WaitFor(() => HasText(c, "NodeOptions_WakeOnLan"));
        var old = HasText(c, "Lk_NodeLocation");
        await HomeAsync(c, home);
        await UseVersionAsync(c, "9.2.1");
        await OpenNodeAsync(c, "pve1", "GuestTab_Options");
        c.WaitFor(() => HasText(c, "Lk_NodeLocation"));
        c.Pump(300);
        c.Shot("node-options");
        c.Check("노드 위치", "아는 서버(9.2 부터)에만 보이고, 비어 있으면 데이터센터를 따른다고 알림", $"9.0 {old} · 9.2 {OptionValue(c, "Lk_NodeLocation")}",
            !old && OptionValue(c, "Lk_NodeLocation") == L.T("Lk_LocationOfDc"));

        // 시작 지연 — 범위 밖은 보내지 않고, 비우면 지운다
        EditNodeOption(c, "NodeOptions_StartDelay");
        var refused = Refused(c, "NodeOptions_StartDelay", "301", "node-delay-wrong");
        Type(c, Field(c, "NodeOptions_StartDelay"), "0");
        c.Window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        var sent = SendSheet(c);
        c.WaitFor(() => OptionValue(c, "NodeOptions_StartDelay") != "10");
        c.Check("시작 지연", "301 은 막고, 비우면 지워 기본값을 보임", $"{refused} · {Text(sent)} · {OptionValue(c, "NodeOptions_StartDelay")}",
            refused == L.T("FormDialog_NumberRange", 0, 300) && sent["delete"] == "startall-onboot-delay" && !sent.ContainsKey("startall-onboot-delay") &&
            OptionValue(c, "NodeOptions_StartDelay") == L.T("Lk_DefaultIs", L.T("Phone_Seconds", 0)));

        // Wake-on-LAN — MAC 만 보고 나머지는 적은 그대로
        EditNodeOption(c, "NodeOptions_WakeOnLan");
        refused = Refused(c, "NodeOptions_WakeOnLan", "AA:BB:CC:DD:EE,bind-interface=vmbr0", "node-wol-wrong");
        const string wake = "AA:BB:CC:DD:EE:02,bind-interface=vmbr0,broadcast-address=192.168.10.255";
        Type(c, Field(c, "NodeOptions_WakeOnLan"), wake);
        sent = SendSheet(c);
        c.Check("Wake-on-LAN", "틀린 MAC 은 막고, 이어 적은 설정은 그대로 보냄", $"{refused} · {Text(sent)}", refused == L.T("Wz_BadMac") && sent["wakeonlan"] == wake);

        // 위치 — 지도에서 복사한 좌표
        EditNodeOption(c, "Lk_NodeLocation");
        Type(c, Field(c, "Table_Name"), "서울 전산실");
        Click(c, "Common_Ok");
        var noPlace = SheetError(c);
        refused = Refused(c, "Lk_Coordinates", "126.9780, 37.5665", "node-location-wrong");
        Type(c, Field(c, "Lk_Coordinates"), "37.5665, 126.9780");
        c.Shot("node-location");
        sent = SendSheet(c);
        c.WaitFor(() => OptionValue(c, "Lk_NodeLocation") != L.T("Lk_LocationOfDc"));
        c.Shot("node-options-done");
        c.Check("노드 위치 넣기", "이름만 적거나 위도·경도를 바꿔 적으면 막고, 붙여 넣은 좌표를 나눠 보냄", $"{noPlace} · {refused} · {Text(sent)} · {OptionValue(c, "Lk_NodeLocation")}",
            noPlace == L.T("FormDialog_Required", L.T("Lk_Coordinates")) && refused == L.T("Lk_CoordinatesBad") &&
            sent["location"] == "latitude=37.5665,longitude=126.9780,name=서울 전산실" && OptionValue(c, "Lk_NodeLocation") == "서울 전산실 (37.5665, 126.9780)");
        await HomeAsync(c, home);
        await UseVersionAsync(c, "");
    }

    /// <summary>앱은 접속할 때 읽은 버전을 쓰므로 바꾼 뒤 다시 읽는다. 빈 글이면 원래 버전.</summary>
    private static async Task UseVersionAsync(CheckContext c, string version)
    {
        c.Fake("pve_version=" + version);
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    private static void EditNodeOption(CheckContext c, string nameKey)
    {
        SelectRow(c, L.T(nameKey)); // 휴대폰은 누르면 바로 열린다
        if (c.Desktop) Click(c, "ServerManagerWindow_03");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        c.Pump(300);
    }

    /// <summary>틀린 값을 적고 [확인] — 보내지 않고 보인 글.</summary>
    private static string Refused(CheckContext c, string labelKey, string value, string shot)
    {
        ClearRequests(c);
        Type(c, Field(c, labelKey), value);
        Click(c, "Common_Ok");
        c.Shot(shot);
        return Requests(c).Count == 0 && AppServices.Dialogs.Sheet is not null ? SheetError(c) : "보냄";
    }

    private static void AddInterface(CheckContext c, string key)
    {
        c.Pump(300);
        ClickTool(c, key);
        c.WaitFor(() => FieldOrNull(c, "Table_Name") is not null);
        c.Pump(300);
    }

    /// <summary>표의 작업 단추 — 자리가 모자라면 [더 보기] 안에 있다.</summary>
    private static void ClickTool(CheckContext c, string key)
    {
        var menu = Visible<Button>(c).FirstOrDefault(b => b.Flyout is MenuFlyout flyout && flyout.Items.OfType<MenuItem>().Any(i => i.Header as string == L.T(key)));
        if (menu is null) Click(c, key);
        else ClickMenuItem(c, menu, L.T(key));
    }

    /// <summary>입력 창의 [확인] — 확인 창에서 진행하고 서버가 받은 요청을 돌려준다.</summary>
    private static IReadOnlyDictionary<string, string> SendSheet(CheckContext c)
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Sheet is null);
        c.Pump(500);
        return Requests(c).Single();
    }
}
