using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드 관리의 네트워크 화면.</summary>
public static partial class NodeChecks
{
    private static async Task NetworkAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Network");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "vmbr0"));
        c.Shot("network");
        await NetworkTableAsync(c);

        // 꺼진 브리지의 설명만 고친다
        EditInterface(c, "vmbr0");
        Type(c, Field(c, "Table_Comment"), "관리용");
        var sent = Send(c);
        c.Check("설명만 고친 브리지", "VLAN 인식을 켜지 않음(값을 보내지 않고 지울 목록에 넣음)", Text(sent),
            sent["comments"] == "관리용" && !sent.ContainsKey("bridge_vlan_aware") && sent["delete"].Split(',').Contains("bridge_vlan_aware"));

        EditInterface(c, "vmbr0");
        var before = VlanAware(c);
        ClickAt(c, CheckBoxOf(c, "NodeNetwork_VlanAware"));
        sent = Send(c);
        c.Check("VLAN 인식 켜기", "꺼진 채였다가 1 로 보냄", $"전 {before} · {Text(sent)}", before == false && sent["bridge_vlan_aware"] == "1");

        EditInterface(c, "vmbr0");
        before = VlanAware(c);
        ClickAt(c, CheckBoxOf(c, "NodeNetwork_VlanAware"));
        sent = Send(c);
        EditInterface(c, "vmbr0");
        c.Check("VLAN 인식 끄기", "다시 읽어도 꺼져 있음", $"전 {before} · 뒤 {VlanAware(c)} · {Text(sent)}",
            before == true && VlanAware(c) == false && !sent.ContainsKey("bridge_vlan_aware"));
        AppServices.Dialogs.HandleBack();
        c.Pump(500);
        if (!c.Desktop) AppServices.Dialogs.HandleBack(); // 카드의 상세 시트

        c.Pump(300);
        Click(c, "NodeNetwork_AddBridge");
        c.WaitFor(() => FieldOrNull(c, "NodeNetwork_BridgePorts") is not null);
        Type(c, Field(c, "Table_Name"), "vmbr7");
        c.Shot("network-add");
        sent = Send(c);
        c.Check("새 브리지", "VLAN 인식을 끈 채 만듦", Text(sent), sent["iface"] == "vmbr7" && !sent.ContainsKey("bridge_vlan_aware"));

        // 표를 읽은 뒤 다른 관리자가 주소를 바꿨다
        c.Fake("cidr=192.168.10.77/24&bridge_ports=eno1+eno4", "network/pve1/vmbr0");
        EditInterface(c, "vmbr0");
        c.Shot("network-changed");
        Type(c, Field(c, "Table_Comment"), "설명만");
        sent = Send(c);
        c.Check("그사이 다른 사람이 바꾼 주소", "표의 옛 값으로 되돌리지 않음", Text(sent),
            sent["cidr"] == "192.168.10.77/24" && sent["bridge_ports"] == "eno1 eno4" && sent["comments"] == "설명만");

        static bool? VlanAware(CheckContext c) => CheckBoxOf(c, "NodeNetwork_VlanAware").IsChecked;
    }

    /// <summary>서버는 이름이 "장치.번호" 면 둘 다, "vlan번호" 면 번호를 이름에서 정한다 — 따로 적어도 버리므로 그 칸은 두지 않는다.</summary>
    private static async Task VlanAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Network");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "vmbr0.40"));
        if (HasButton(c, "NodeNetwork_AddVlan")) Click(c, "NodeNetwork_AddVlan");
        else ClickMenu(c, "GuestLife_MoreMenu", "NodeNetwork_AddVlan");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        var asked = new List<string>();
        foreach (var name in new[] { "vmbr0.20", "storage", "vlan20" })
        {
            Type(c, Field(c, "Table_Name"), name);
            c.Pump(200);
            c.Shot("vlan-" + name);
            asked.Add($"{name}: {Asked(c)}");
        }

        c.Check("VLAN 이름과 칸", "이름에서 정해지지 않는 것만 묻는다", string.Join(" / ", asked),
            asked.SequenceEqual(["vmbr0.20: ", $"storage: {L.T("NodeNetwork_VlanRawDevice")} {L.T("NodeNetwork_VlanId")}", $"vlan20: {L.T("NodeNetwork_VlanRawDevice")}"]));
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(500);
        c.Check("원본 장치를 비움", "보내지 않고 알림", $"보낸 요청 {Requests(c).Count}건", Requests(c).Count == 0 && Shows(c, L.T("FormDialog_Required", L.T("NodeNetwork_VlanRawDevice"))));
        Type(c, Field(c, "NodeNetwork_VlanRawDevice"), "eno4");
        var sent = Send(c);
        c.Check("새 VLAN", "이름과 원본 장치만 보냄", Text(sent), sent["iface"] == "vlan20" && sent["vlan-raw-device"] == "eno4" && !sent.ContainsKey("vlan-id"));

        SelectRow(c, "vmbr0.40");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        c.Shot("vlan-edit");
        c.Check("vmbr0.40 편집", "이름에서 정한 번호와 장치는 묻지 않음", Asked(c), Asked(c).Length == 0);
        Type(c, Field(c, "Table_Comment"), "백업 전용");
        sent = Send(c);
        c.Check("설명만 고친 VLAN", "번호와 장치를 보내지 않음", Text(sent), sent["comments"] == "백업 전용" && !sent.ContainsKey("vlan-id") && !sent.ContainsKey("vlan-raw-device"));

        static string Asked(CheckContext c) =>
            string.Join(' ', new[] { "NodeNetwork_VlanRawDevice", "NodeNetwork_VlanId" }.Where(key => FieldOrNull(c, key) is not null).Select(key => L.T(key)));
    }

    /// <summary>본드의 슬레이브, IPv6 만 쓰는 브리지, VLAN 번호까지 — 쓰지 않는 열은 두지 않는다.</summary>
    private static async Task NetworkTableAsync(CheckContext c)
    {
        var aware = L.T("Nh_VlanAware");
        if (!c.Desktop)
        {
            var cards = new[] { "bond0", "vmbr0", "vmbr2" }.Select(name => CardText(c, name)).ToList();
            var ports = L.T("Table_Ports");
            c.Check("네트워크 카드", "유형·주소·포트", string.Join(" / ", cards),
                cards[0].EndsWith($"{L.T("Nh_IfaceBond")} · 802.3ad · {ports} eno2 eno3") && cards[1].EndsWith($"{L.T("Nh_IfaceBridge")} · 192.168.10.11/24 · fd00:10::11/64 · {ports} eno1")
                && cards[2].EndsWith($"{L.T("Nh_IfaceBridge")} · fd00:20::11/64"));
            return;
        }

        var rows = RowTexts(c, "bond0", "vmbr0", "vmbr1", "vmbr2", "vmbr0.40").Select(row => string.Join(" | ", row.Take(10).Select(t => t.Replace("\n", " + ")))).ToList();
        c.Check("네트워크 표", "묶인 장치·본드 모드·IPv6·VLAN·MTU", string.Join(" / ", rows), rows.SequenceEqual(
        [
            $"bond0 | {L.T("Nh_IfaceBond")} · 802.3ad | ✓ | ✓ |  |  | eno2 eno3 |  |  | ",
            $"vmbr0 | {L.T("Nh_IfaceBridge")} | ✓ | ✓ | 192.168.10.11/24 + fd00:10::11/64 | 192.168.10.1 + fd00:10::1 | eno1 |  |  | 관리망",
            $"vmbr1 | {L.T("Nh_IfaceBridge")} | – | ✓ |  |  | bond0 | {aware} | 9000 | ",
            $"vmbr2 | {L.T("Nh_IfaceBridge")} | ✓ | ✓ | fd00:20::11/64 |  |  | {aware} · 10 20 30 |  | 저장소망 — IPv6 만",
            "vmbr0.40 | VLAN | ✓ | ✓ | 10.40.0.11/24 |  |  | 40 · vmbr0 |  | 백업망"
        ]));

        c.Fake("net_simple=1");
        await c.Wait(Visible<TableTab>(c).Single().ReloadAsync());
        c.Pump(300);
        c.Shot("network-simple");
        var headers = Visible<DataGridColumnHeader>(c).Select(h => h.Content as string).Where(h => h is not null).ToList();
        c.Check("VLAN·MTU 를 쓰지 않는 노드", "그 열을 두지 않음", string.Join(" · ", headers),
            !headers.Contains("VLAN") && !headers.Contains("MTU") && headers.Contains(L.T("Nh_Address")));
        c.Fake("net_simple=0");
        await c.Wait(Visible<TableTab>(c).Single().ReloadAsync());
        c.Pump(300);
    }

    private static async Task PendingAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenNodeAsync(c, "pve2", "NodeTab_Network");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "vmbr0"));
        c.Check("고치지 않은 네트워크", "안내도 [적용]도 없음", $"안내 {HasText(c, "Nh_NetworkPending")} · [적용] {HasButton(c, "NodeNetwork_Apply")}",
            !HasText(c, "Nh_NetworkPending") && !HasButton(c, "NodeNetwork_Apply"));

        EditInterface(c, "vmbr0");
        Type(c, Field(c, "Table_Comment"), "사무실 관리망");
        Send(c);
        c.WaitFor(() => HasText(c, "Nh_NetworkPending"));
        c.Shot("network-pending");
        c.Check("설명을 고친 뒤", "적용하지 않은 변경을 알리고 그 자리에서 할 일을 둠", $"{HasText(c, "Nh_NetworkPending")}",
            HasText(c, "Nh_NetworkPending") && HasButton(c, "Nh_NetworkShowChanges") && HasButton(c, "NodeNetwork_Apply") && HasButton(c, "NodeNetwork_Revert"));

        Click(c, "Nh_NetworkShowChanges");
        c.WaitFor(() => Visible<LogLine>(c).Any());
        c.Pump(300);
        c.Shot("network-diff");
        var lines = Visible<LogLine>(c).Where(l => l.Text?.Contains("관리망") == true).ToList();
        c.Check("내용 보기", "뺀 줄은 빨강, 더한 줄은 초록", string.Join(" / ", lines.Select(l => l.Text)),
            lines.Count == 2 && Colored(lines[0], "-#", "BrushErr") && Colored(lines[1], "+#", "BrushOk"));
        await BackAsync(c);

        // 화면을 다시 열어도 알린다. 고칠 권한이 없으면 내용만 본다
        await HomeAsync(c, home);
        await OpenNodeAsync(c, "pve2", "NodeTab_Network");
        c.WaitFor(() => HasText(c, "Nh_NetworkPending"));
        c.Check("다시 연 화면", "남은 변경을 알림", $"{HasText(c, "Nh_NetworkPending")}", HasText(c, "Nh_NetworkPending"));

        ClearRequests(c);
        Click(c, "NodeNetwork_Revert");
        c.Shot("network-revert");
        Confirm(c);
        c.WaitFor(() => !HasText(c, "Nh_NetworkPending"));
        c.Check("변경 취소", "묻고 되돌리면 안내가 사라짐", string.Join(" / ", Requests(c).Select(Text)),
            Requests(c).Select(Text).SequenceEqual(["DELETE /nodes/pve2/network"]) && !HasText(c, "Nh_NetworkPending"));

        c.Pump(300);
        EditInterface(c, "vmbr0");
        Type(c, Field(c, "Table_Comment"), "새 관리망");
        Send(c);
        c.WaitFor(() => HasText(c, "Nh_NetworkPending"));
        c.Fake("net_apply_fail=1");
        ClearRequests(c);
        Click(c, "NodeNetwork_Apply");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("network-apply");
        c.Check("적용 확인", "적용될 차이를 보이고 물음", AppServices.Dialogs.Current!.Message.ReplaceLineEndings(" / "),
            AppServices.Dialogs.Current.Message.Contains("+#새 관리망") && Requests(c).Count == 0);
        Confirm(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("ifreload") == true));
        c.Shot("network-apply-failed");
        c.Check("적용 실패", "까닭을 알리고 안내는 그대로", TextBlocks(c).FirstOrDefault(t => t.Text?.Contains("ifreload") == true)?.Text ?? "",
            Requests(c).Select(Text).SequenceEqual(["PUT /nodes/pve2/network"]) && HasText(c, "Nh_NetworkPending"));
        c.Fake("net_apply_fail=0");
        Click(c, "NodeNetwork_Apply");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        Confirm(c);
        c.WaitFor(() => HasText(c, "Nh_NetworkApplied"));
        c.Check("적용", "끝나면 안내가 사라짐", $"{HasText(c, "Nh_NetworkApplied")}", HasText(c, "Nh_NetworkApplied") && !HasText(c, "Nh_NetworkPending"));

        c.Pump(300);
        EditInterface(c, "vmbr0");
        Type(c, Field(c, "Table_Comment"), "남은 변경");
        Send(c);
        await HomeAsync(c, home);
        await OpenNodeAsAsync(c, "pve2", "NodeTab_Network", "Sys.Audit");
        c.WaitFor(() => HasText(c, "Nh_NetworkPending"));
        c.Check("고칠 수 없는 사용자", "내용은 볼 수 있고, 적용은 까닭을 알리며 꺼짐", $"내용 {WhyOff(c, "Nh_NetworkShowChanges")} · 적용 {WhyOff(c, "NodeNetwork_Apply")}",
            WhyOff(c, "Nh_NetworkShowChanges") == "켜짐" && WhyOff(c, "NodeNetwork_Apply") == Needs("Sys.Modify") && WhyOff(c, "NodeNetwork_Revert") == Needs("Sys.Modify"));

        static bool Colored(LogLine line, string start, string brush) =>
            line.Text!.StartsWith(start) && ReferenceEquals(line.Foreground, Application.Current!.FindResource(brush));
    }

    internal static bool HasButton(CheckContext c, string key) => Visible<Button>(c).Any(b => LabelOf(b) == L.T(key));

    internal static void EditInterface(CheckContext c, string name)
    {
        ClickAt(c, TextBlocks(c).First(t => t.Text == name));
        c.Pump(300);
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
    }
}
