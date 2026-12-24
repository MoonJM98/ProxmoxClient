using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;
using static UiSnapshot.Checks.SecurityChecks;

namespace UiSnapshot.Checks;

/// <summary>데이터센터 화면 — 권한, SDN 상태, HA 노드, 자원 매핑, 클러스터, 읽기 쉬운 이름.</summary>
public static partial class CommonChecks
{
    // ---------------------------------------------------------------- 그 대상의 권한

    /// <summary>저장소·SDN 영역·VNet 에 준 권한만 보이고, 추가하면 그 경로로 나간다. VLAN 이 있는 VNet 은 VLAN 하나에만 줄 수도 있다.</summary>
    private static async Task PermissionsAsync(CheckContext c, Page? home)
    {
        // 가짜 서버의 기록에서는 보낸 path 가 요청 주소(/access/acl) 자리에 보인다
        string Grant(string who, string? vlan = null, string? shot = null)
        {
            Click(c, "Action_Add");
            c.WaitFor(() => FieldOrNull(c, "Table_UserOrGroup") is not null);
            c.Pump(200);
            Type(c, Field(c, "Table_UserOrGroup"), who);
            Combo(c, "Table_Role").SelectedItem = "PVEAuditor";
            if (vlan is not null) Type(c, Field(c, "GuestSettingsWindow_21"), vlan);
            if (shot is not null) c.Shot(shot);
            var hasVlan = FieldOrNull(c, "GuestSettingsWindow_21") is not null;
            return $"{(hasVlan ? "VLAN 칸 " : "")}{Ask(c, () => Click(c, "Common_Ok")).Split(" / ")[^1]}";
        }

        await OpenStorageAsync(c, "local", "DcTab_Permissions");
        c.WaitFor(() => HasRow(c, "alice@pve!ci"));
        c.Pump(300);
        var onlyHere = !HasRow(c, "root@pam");
        var sent = Grant("bob@pve");
        c.WaitFor(() => HasRow(c, "bob@pve"));
        c.Shot("acl-storage");
        c.Check("저장소의 권한", "이 저장소에 준 것만 보이고 그 경로에 추가", $"{onlyHere} · {sent}",
            onlyHere && sent == "PUT /storage/local roles=PVEAuditor users=bob@pve propagate=1");
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Sdn");
        List<string> grants = [];
        foreach (var (subTab, row, vlan) in new[] { ("DcSdn_Zones", "prod", null), ("DcSdn_Vnets", "vnet200", null), ("DcSdn_Vnets", "vnet100", "30") })
        {
            OpenSubTab(c, subTab);
            c.WaitFor(() => HasRow(c, row));
            c.Pump(300);
            SelectRow(c, row);
            Act(c, "DcTab_Permissions");
            c.WaitFor(() => HasText(c, subTab == "DcSdn_Zones" ? "Cm_AclZoneHint" : "Cm_AclVnetHint"));
            c.Pump(300);
            if (c.Desktop && vlan is not null)
            {
                var headers = Visible<DataGridColumnHeader>(c).Where(h => h.Content is string).ToList();
                var cut = headers.Where(IsCut).Select(h => h.Content).ToList();
                c.Check("빈 표의 머리글", "줄이 없어도 잘리지 않음", $"{headers.Count}개 · 잘림 [{string.Join(", ", cut)}]", headers.Count == 5 && cut.Count == 0);
            }

            grants.Add(Grant("ops", vlan, vlan is null ? null : "acl-vnet-add"));
            c.WaitFor(() => HasRow(c, "ops"));
            c.Pump(300);
            if (vlan is not null) c.Shot("acl-vnet");
            await BackAsync(c);
        }

        c.Check("SDN 영역·VNet 의 권한", "고른 것의 경로로, VLAN 인식 VNet 은 VLAN 까지", string.Join(" | ", grants), grants.SequenceEqual(
        [
            "PUT /sdn/zones/prod roles=PVEAuditor groups=ops propagate=1",
            "PUT /sdn/zones/prod/vnet200 roles=PVEAuditor groups=ops propagate=1",
            "VLAN 칸 PUT /sdn/zones/prod/vnet100/30 roles=PVEAuditor groups=ops propagate=1"
        ]));

        static bool IsCut(DataGridColumnHeader header)
        {
            var text = header.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text?.Length > 0);
            return new TextLayout(text.Text, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, null).Width > text.Bounds.Width + 1;
        }
    }

    // ---------------------------------------------------------------- SDN 상태

    /// <summary>영역과 패브릭의 상태를 노드마다 유형과 함께 — 연결되지 않은 패브릭은 경고 색으로.</summary>
    private static async Task SdnStatusAsync(CheckContext c, Page? home)
    {
        c.Fake("sdn_fabric=1");
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        c.WaitFor(() => HasRow(c, "fab1"));
        c.Pump(300);
        c.Shot("sdn-status");
        var rows = Rows(c);
        string[] expected = [$"{L.T("DcSdn_Zone")} · VLAN", $"{L.T("Sec_SdnFabric")} · OpenFabric", L.T("Tables_State_not_ok")];
        c.Check("SDN 상태", "영역·패브릭의 유형과 상태", string.Join(" | ", rows),
            rows.Count(row => row.Contains("fab1")) == 2 && expected.All(text => rows.Exists(row => row.Contains(text))) &&
            StatusChip.LevelOf("not ok") == StatusChip.LevelOf("pending"));
        c.Fake("sdn_fabric=0");
    }

    // ---------------------------------------------------------------- 읽기 쉬운 이름

    /// <summary>서버의 원문(vlan·powerdns·influxdb) 대신 이름으로, ZFS 는 단위와 함께.</summary>
    private static async Task NamesAsync(CheckContext c, Page? home)
    {
        (string Tab, string? SubTab, string Row, string[] Shown)[] tables =
        [
            ("DcTab_Sdn", "DcSdn_Zones", "prod", ["VLAN", "VXLAN", "Simple"]), ("DcTab_Sdn", "DcSdn_Controllers", "evpn1", ["EVPN"]),
            ("DcTab_Sdn", "DcSdn_Ipam", "netbox", ["Proxmox VE", "NetBox"]), ("DcTab_Sdn", "DcSdn_Dns", "cloudflare", ["PowerDNS"]),
            ("DcTab_Sdn", "DcSdn_Fabrics", "fab1", ["OpenFabric"]), ("DcTab_Metrics", null, "graphite1", ["InfluxDB", "Graphite"])
        ];
        List<string> seen = [];
        foreach (var (tab, subTab, row, shown) in tables)
        {
            await OpenDatacenterAsync(c, tab);
            if (subTab is not null) OpenSubTab(c, subTab);
            c.WaitFor(() => HasRow(c, row));
            c.Pump(300);
            var texts = TextBlocks(c).Select(t => t.Text ?? "").ToList();
            seen.Add($"{L.T(subTab ?? tab)}: {string.Join(", ", shown.Where(name => texts.Exists(t => t.Contains(name))))}");
            if (subTab is "DcSdn_Zones" or null) c.Shot($"names-{subTab ?? tab}");
            await HomeAsync(c, home);
        }

        c.Check("SDN·메트릭 유형", "읽을 수 있는 이름", string.Join(" | ", seen),
            seen.SequenceEqual(tables.Select(t => $"{L.T(t.SubTab ?? t.Tab)}: {string.Join(", ", t.Shown)}")));

        await OpenNodeAsync(c, "pve1", "NodeTab_Disks");
        OpenSubTab(c, "NodeDisks_TabZfs");
        c.WaitFor(() => HasRow(c, "tank"));
        c.Pump(300);
        if (!c.Desktop)
        {
            SelectRow(c, "tank");
            c.Pump(300);
        }

        c.Shot("names-zfs");
        c.Check("ZFS 조각화·중복 제거", "%와 배수로", $"{HasRow(c, "3 %")} · {HasRow(c, "1.00×")}", HasRow(c, "3 %") && HasRow(c, "1.00×"));
        Dialogs.CloseSheet();
    }

    // ---------------------------------------------------------------- HA 의 노드와 우선순위

    /// <summary>노드를 고르고 우선순위를 적는다 — 보내는 값은 서버 형식 그대로. 피할 노드에는 우선순위가 없다.</summary>
    private static async Task HaNodesAsync(CheckContext c, Page? home)
    {
        CheckBox Node(string name) => Visible<CheckBox>(c).First(b => b.Content as string == name);
        TextBox? Number(string name) => Visible<TextBox>(c).FirstOrDefault(b => AutomationProperties.GetName(b) == $"{name} {L.T("Cm_Priority")}");
        string Send() => Ask(c, () => Click(c, "Common_Ok")).Replace("\n", " / ");
        async Task Open(string tab, string row)
        {
            await OpenDatacenterAsync(c, "DcTab_Ha");
            OpenSubTab(c, tab);
            c.WaitFor(() => HasRow(c, row));
            c.Pump(300);
            Edit(row);
        }

        void Edit(string row)
        {
            SelectRow(c, row);
            Act(c, "Action_Edit");
            c.WaitFor(() => Number("pve2") is not null);
            c.Pump(300);
        }

        await UseVersionAsync(c, "9.3.1");
        await Open("DcTab_HaRules", "pin-web");
        c.Shot("ha-nodes");
        var shown = $"{Number("pve1")!.Text} · {Number("pve2")!.Text}";
        ClickAt(c, Node("pve2"));
        Type(c, Number("pve1")!, "1001");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(200);
        var tooBig = SheetError(c);
        ClickAt(c, Node("pve1"));
        Click(c, "Common_Ok");
        c.Pump(200);
        var none = SheetError(c);
        c.Shot("ha-nodes-none");
        var kept = Requests(c).Count == 0 && !Number("pve1")!.IsEnabled;
        c.Check("HA 노드 — 잘못 적음", "1001 은 그 노드의 이름과 함께 막고, 하나도 고르지 않으면 고르라고 함", $"{shown} · {tooBig} · {none}",
            shown == "2 · 1" && kept && tooBig == $"pve1: {L.T("FormDialog_NumberRange", 0, 1000)}" && none == L.T("FormDialog_RequiredPick", L.T("Table_Nodes")));

        ClickAt(c, Node("pve1"));
        Type(c, Number("pve1")!, "5");
        var sent = Send();
        c.WaitFor(() => Status(c).Length > 0);
        Edit("pin-web");
        Combo(c, "DcHaRules_Affinity").SelectedIndex = 1;
        c.Pump(200);
        c.Shot("ha-nodes-avoid");
        var hidden = Number("pve1") is null;
        var avoid = Send();
        string Priority(string node, int priority) => L.T("Dc2_NodePriority", node, priority);
        c.Check("HA 규칙의 노드", "고른 노드와 우선순위를 서버 형식으로, 확인 창에는 읽을 수 있게 — 피하기면 이름만", $"{sent} | {avoid}",
            sent.Contains($"{L.T("Table_Nodes")}: {Priority("pve1", 2)}, {Priority("pve2", 1)} → {Priority("pve1", 5)}") && sent.Contains(" nodes=pve1:5 ") &&
            hidden && avoid.Contains("affinity=negative") && avoid.Contains(" nodes=pve1 "));
        await HomeAsync(c, home);

        await UseVersionAsync(c, "8.4.1");
        await Open("DcHaGroups_Tab", "prefer-pve1");
        Number("pve2")!.Clear();
        c.Shot("ha-group-nodes");
        sent = Send();
        c.Check("HA 그룹의 노드", "우선순위를 비우면 이름만", sent, sent.Contains(" nodes=pve1:2,pve2 "));
        await UseVersionAsync(c, "9.0.10");
    }

    // ---------------------------------------------------------------- 자원 매핑이 실제 장치와 맞는지

    /// <summary>매핑이 노드의 장치와 맞는지 — 표에는 상태와 까닭, 게스트에서 고를 때는 못 쓰는 것. 답하지 않는 노드가 있어도 목록은 뜬다.</summary>
    private static async Task MappingAsync(CheckContext c, Page? home)
    {
        async Task<string> Read(string tab, string row, string shot)
        {
            await OpenDatacenterAsync(c, "DcTab_Mappings");
            OpenSubTab(c, tab);
            c.WaitFor(() => HasRow(c, row));
            c.Pump(300);
            c.Shot("mapping-" + shot);
            var state = TextBlocks(c).Select(t => t.Text ?? "").FirstOrDefault(IsState) ?? "-";
            if (!c.Desktop) SelectRow(c, row);
            c.Pump(300);
            if (!c.Desktop) c.Shot($"mapping-{shot}-detail");
            var reason = TextBlocks(c).Select(t => t.Text ?? "").FirstOrDefault(t => t.StartsWith("pve") && t.Contains(": ")) ?? "-";
            Dialogs.CloseSheet();
            await HomeAsync(c, home);
            return $"{state} / {reason}";
        }

        bool IsState(string text) => text == L.T("Tables_State_ok") || text.StartsWith(L.T("Cm_MappingWrong", "")) || text.StartsWith(L.T("Cm_MappingUnknown", ""));

        var pci = await Read("DcMapping_Pci", "gpu-rtx", "pci");
        var usb = await Read("DcMapping_Usb", "usb-yubikey", "usb");
        var dir = await Read("DcMapping_Dir", "share-nas", "dir");
        c.Check("매핑 상태", "맞지 않으면 어느 노드인지와 까닭, 맞으면 정상", $"{pci} | {usb} | {dir}",
            pci == $"{L.T("Cm_MappingWrong", "pve1")} / pve1: 'id' does not match for 'gpu-rtx' (10de:1c82 != 10de:2684)" &&
            usb == $"{L.T("Cm_MappingWrong", "pve2")} / pve2: usb device '1050:0407' not found" && dir == $"{L.T("Tables_State_ok")} / -");

        c.Fake("node_off=pve2");
        var silent = await Read("DcMapping_Usb", "usb-yubikey", "silent");
        c.Fake("node_off=-");
        FakeNode(c, "node=pve2&status=offline");
        var off = await Read("DcMapping_Usb", "usb-yubikey", "off");
        FakeNode(c, "node=pve2&status=online");
        c.Check("매핑 — 확인 못 한 노드", "답하지 않거나 꺼진 노드가 있어도 목록은 뜨고, 그렇다고 말함", $"{silent} | {off}",
            silent.StartsWith($"{L.T("Cm_MappingUnknown", "pve2")} / pve2: ") && silent.Contains("No route to host") &&
            off == $"{L.T("Cm_MappingUnknown", "pve2")} / pve2: {L.T("Status_Offline")}");

        await OpenAsync(c, 100, "hardware");
        Click(c, "GuestHardware_All");
        c.WaitFor(() => HasText(c, "Hw_Memory"));
        c.Pump(300);
        List<string> picked = [];
        foreach (var (item, label) in new[] { ("HwAdd_Pci", "HwEd_MappedDevice"), ("HwAdd_Usb", "HwEd_MappedDevice"), ("HwAdd_Virtiofs", "HwEd_DirId") })
        {
            ClickMenu(c, "Hw_AddMenu", item);
            c.WaitFor(() => Dialogs.Sheet is FormSheet);
            c.Pump(300);
            if (item == "HwAdd_Usb") Combo(c, "HwEd_UsbMode").SelectedIndex = 1;
            c.Pump(200);
            c.Shot("mapping-" + item);
            var why = new[] { "'id' does not match for 'gpu-rtx' (10de:1c82 != 10de:2684)", L.T("Cm_MappingNoNode", "pve1"), L.T("HwEd_DirIdHint") }.FirstOrDefault(t => HasRow(c, t));
            picked.Add($"{Combo(c, label).SelectedItem} / {why}");
            Dialogs.CloseSheet();
            c.Pump(300);
        }

        c.Check("게스트에 넣을 매핑", "이 노드에서 못 쓰는 것은 이름 옆에, 고르면 까닭도", string.Join(" | ", picked), picked.SequenceEqual(
        [
            $"{L.T("Cm_MappingUnusable", "gpu-rtx")} / 'id' does not match for 'gpu-rtx' (10de:1c82 != 10de:2684)",
            $"{L.T("Cm_MappingUnusable", "usb-yubikey")} / {L.T("Cm_MappingNoNode", "pve1")}", $"share-nas / {L.T("HwEd_DirIdHint")}"
        ]));
    }

    // ---------------------------------------------------------------- 클러스터

    /// <summary>클러스터면 이름·설정 버전과 가입 정보만, 단독 노드면 만들기·가입만 — 만들고 나면 그 자리에서 바뀐다.</summary>
    private static async Task ClusterAsync(CheckContext c, Page? home)
    {
        string[] views = ["DcCluster_JoinInfo", "DcCluster_Totem", "DcCluster_QDevice"], setup = ["DcCluster_Create", "DcCluster_Join"];
        string Buttons() => string.Join(", ", views.Concat(setup).Where(key => HasText(c, key)));
        async Task<string> Open(string shot)
        {
            await OpenDatacenterAsync(c, "DcTab_Cluster");
            c.WaitFor(() => Buttons().Length > 0);
            c.Pump(300);
            c.Shot("cluster-" + shot);
            return Buttons();
        }

        var cluster = await Open("joined");
        var named = HasText(c, "Cm_ClusterInfo", "pve-lab", "3", 2);
        var links = c.Desktop ? $"{HasText(c, "DcCluster_LinkN", 1)} · {HasText(c, "DcCluster_LinkN", 2)}" : $"{HasRow(c, $"{L.T("Table_NodeId")} 1 · 192.168.10.11")}";
        Click(c, "DcCluster_JoinInfo");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        c.Shot("cluster-join-info");
        var info = Visible<TextBox>(c).Any(t => t.Text?.Contains("192.168.10.11") == true) || HasRow(c, "192.168.10.11");
        Dialogs.CloseSheet();
        await HomeAsync(c, home);
        c.Check("클러스터 탭", "이름·설정 버전·노드 수와 보기 단추만, 쓰지 않는 링크는 열이 없음", $"{cluster} · {named} · {links} · {info}",
            cluster == string.Join(", ", views) && named && info && links == (c.Desktop ? "True · False" : "True"));

        c.Fake("standalone=1");
        var alone = await Open("standalone");
        var said = HasText(c, "DcCluster_NotCluster") && !HasText(c, "DcCluster_LinkN", 2);
        Click(c, "DcCluster_Create");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        Type(c, Field(c, "DcCluster_Name"), "office");
        var sent = Ask(c, () => Click(c, "Common_Ok"));
        c.WaitFor(() => HasText(c, "Cm_ClusterInfo", "office", "1", 2));
        c.Pump(300);
        c.Shot("cluster-created");
        c.Check("단독 노드", "클러스터가 아니라고 하고 만들기·가입만 — 만들면 이름과 보기 단추로 바뀜", $"{alone} · {said} · {sent} · {Buttons()}",
            alone == string.Join(", ", setup) && said && sent.EndsWith("POST /cluster/config clustername=office") && Buttons() == cluster);
        await HomeAsync(c, home);

        c.Fake("join_fail=1");
        var unknown = await Open("unknown");
        c.Fake("join_fail=0");
        c.Check("클러스터인지 읽지 못할 때", "까닭을 보이고 만들기·가입을 막지 않음", $"{unknown} · {HasRow(c, "Permission check failed")}",
            unknown == string.Join(", ", setup) && HasRow(c, "Permission check failed"));
    }

    // ---------------------------------------------------------------- Ceph

    /// <summary>자주 보는 탭(풀·로그)은 휴대폰 첫 화면에 있고, 쓰고 있는 Ceph 에는 설치·첫 설정 단추가 없다.</summary>
    private static async Task CephAsync(CheckContext c, Page? home)
    {
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        c.WaitFor(() => HasText(c, "CephTab_Pools"));
        c.Pump(500);
        c.Shot("ceph-tabs");
        var width = c.Window.ClientSize.Width;
        var seen = Visible<RadioButton>(c).Where(tab => tab.TranslatePoint(new Point(tab.Bounds.Width, 0), c.Window) is { } end && end.X <= width)
            .Select(tab => tab.Content as string ?? "").ToList();
        string[] first = [.. new[] { "DcHa_Status", "CephTab_Osd", "CephTab_Pools", "CephTab_Monitors", "DcFirewall_Log" }.Select(key => L.T(key))];
        c.Check("Ceph 탭", "상태·OSD·풀·모니터·로그가 밀지 않아도 다 보임", string.Join(" · ", seen), seen.Take(5).SequenceEqual(first));

        ClickAt(c, Visible<RadioButton>(c).First(tab => tab.Content as string == L.T("CephTab_Monitors"))); // 상태 카드에도 '모니터'가 있다
        c.WaitFor(() => HasText(c, "CephTab_CreateMon"));
        c.Pump(300);
        c.Shot("ceph-monitors");
        var menus = Visible<Button>(c).Select(b => b.Flyout).OfType<MenuFlyout>().SelectMany(f => f.Items.OfType<MenuItem>()).Select(item => item.Header as string).ToList();
        string[] setup = [L.T("CephTab_Install"), L.T("CephInit_Action")];
        c.Check("쓰고 있는 Ceph 의 모니터 탭", "설치·첫 설정이 단추에도 메뉴에도 없음", string.Join(" · ", menus),
            HasText(c, "CephTab_CreateMon") && !setup.Any(text => menus.Contains(text) || TextBlocks(c).Any(t => t.Text == text)));
    }

    // ---------------------------------------------------------------- 저장소 유형 고르기

    /// <summary>유형마다 무엇에 쓰고 함께 쓰는지 — 펼친 목록에서 견주고, 고르면 칸 아래에 보인다.</summary>
    private static async Task StorageTypesAsync(CheckContext c, Page? home)
    {
        await OpenDatacenterAsync(c, "DcTab_Storage");
        c.WaitFor(() => HasRow(c, "local-lvm"));
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(300);
        var combo = Combo(c, "Table_Type");
        combo.IsDropDownOpen = true;
        c.Pump(500);
        c.Shot("storage-types");
        List<string> plain = [];
        for (var i = 0; i < combo.ItemCount; i++)
        {
            combo.ScrollIntoView(i);
            c.Pump(100);
            var texts = combo.ContainerFromIndex(i)!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            if (texts.Count != 2 || texts[1].Length < 10 || texts[1].StartsWith("Cm_", StringComparison.Ordinal)) plain.Add(string.Join("/", texts));
        }

        c.Shot("storage-types-end");
        combo.IsDropDownOpen = false;
        combo.SelectedItem = L.T("StorageType_Nfs");
        c.Pump(300);
        c.Shot("storage-type-picked");
        var box = string.Join("/", combo.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
        var shown = HasText(c, "Cm_StorageAbout_nfs");
        Click(c, "Common_Ok");
        c.WaitFor(() => FieldOrNull(c, "DcStorage_Export") is not null);
        c.Check("저장소 유형", "13가지 모두 이름 아래에 설명, 고르면 칸에는 이름만 아래에 설명, 그 유형의 창이 열림", $"{combo.ItemCount} · 설명 없음 [{string.Join(", ", plain)}] · {box} · {shown}",
            combo.ItemCount == 13 && plain.Count == 0 && box == L.T("StorageType_Nfs") && shown && FieldOrNull(c, "DcStorage_Export") is not null);
        Dialogs.CloseSheet();
    }
}
