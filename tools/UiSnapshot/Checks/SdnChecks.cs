using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;
using static UiSnapshot.Checks.SecurityChecks;

namespace UiSnapshot.Checks;

/// <summary>
///     SDN — 적용하지 않은 변경이 보이는지, 고친 것만 보내는지, 적용하기 전에 무엇이 바뀌는지 알리는지.
///     <c>ONLY=routing,forms</c> 처럼 몇 묶음만 볼 수 있다.
/// </summary>
public static class SdnChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        (string Name, Func<Task> Run)[] groups =
        [
            ("old", () => OldServersAsync(c, home)), ("changes", () => ChangesAsync(c, home)), ("underlay", () => UnderlayAsync(c, home)),
            ("routing", () => RoutingAsync(c, home)), ("apply", () => ApplyAsync(c)), ("forms", () => FormsAsync(c, home))
        ];
        foreach (var (name, run) in groups)
        {
            if (only?.Contains(name) == false) continue;
            c.Fake("version=9.1.2");
            await c.Wait(c.Session.Api.GetVersionAsync());
            await run();
            await HomeAsync(c, home);
        }
    }

    /// <summary>추가 창과 편집 창의 칸이 같다 — 추가에는 이름과 유형·노드만 더 있다. 웹에서 만든 QinQ 의 값도 목록에 있다.</summary>
    private static async Task FormsAsync(CheckContext c, Page? home)
    {
        List<string> Keys() => [.. Fields().Select(field => field.Key)];

        void Open(string action, string first)
        {
            Click(c, action);
            c.WaitFor(() => Dialogs.Sheet is FormSheet && Keys().Contains(first));
            c.Pump(200);
        }

        void Close()
        {
            Dialogs.HandleBack();
            c.Pump(300);
        }

        c.Fake("sdn_more=1");
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        var missing = new List<string>();
        var types = "";
        foreach (var (tab, type, row, name, first) in new[]
                 {
                     ("DcSdn_Controllers", "EVPN", "evpn1", "controller", "asn"), ("DcSdn_Controllers", "BGP", "bgp1", "controller", "asn"),
                     ("DcSdn_Controllers", "IS-IS", "isis1", "controller", "isis-net"), ("DcSdn_Ipam", "NetBox", "netbox", "ipam", "url"),
                     ("DcSdn_Dns", "", "cloudflare", "dns", "url")
                 })
        {
            Click(c, tab);
            c.WaitFor(() => HasRow(c, row));
            c.Pump(300);
            SelectRow(c, row);
            Open("Action_Edit", first);
            var edit = Keys();
            Close();
            if (type.Length > 0)
            {
                Open("Action_Add", "type");
                var box = Combo(c, "Table_Type");
                if (tab == "DcSdn_Ipam") types = string.Join(" ", box.Items.OfType<string>());
                box.SelectedIndex = box.Items.OfType<string>().ToList().IndexOf(type);
                Open("Common_Ok", name);
            }
            else
            {
                Open("Action_Add", name);
            }

            c.Shot($"sdn-add-{name}{(type.Length > 0 ? "-" + type : "")}");
            missing.AddRange(edit.Except(Keys()).Select(key => $"{row}: {key}"));
            Close();
        }

        c.Check("SDN 추가 창", "편집 창에 있는 칸이 다 있고, 이미 있는 내장 IPAM 은 유형에 없음", $"빠진 칸 [{string.Join(", ", missing)}] · IPAM 유형 {types}",
            missing.Count == 0 && types == "NetBox phpIPAM");

        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "svc"));
        SelectRow(c, "svc");
        Open("Action_Edit", "vlan-protocol");
        var protocol = Combo(c, "DcSdn_VlanProtocol").SelectedItem as string;
        c.Shot("sdn-qinq");
        Close();
        c.Check("QinQ 의 서비스 VLAN 프로토콜", "802.1q 가 목록에 있는 값으로 보임", $"{protocol}", protocol == "802.1q");
        Open("Action_Add", "type");
        Combo(c, "Table_Type").SelectedIndex = 4;
        Open("Common_Ok", "exitnodes");
        c.Shot("sdn-add-evpn-zone");
        Close();

        Click(c, "DcSdn_Fabrics");
        c.WaitFor(() => HasRow(c, "fab1"));
        SelectRow(c, "fab1");
        Act(c, "DcFabric_Nodes");
        c.WaitFor(() => HasRow(c, "pve1"));
        var written = new List<string>();
        foreach (var action in new[] { "Action_Add", "Action_Edit" })
        {
            if (action == "Action_Edit") SelectRow(c, "pve1");
            Open(action, "interfaces");
            if (Fields().Exists(field => field.LabelKey == "Dc2_FabricPick"))
            {
                c.WaitFor(() => Combo(c, "Dc2_FabricPick").Items.Count > 1);
                PickItem(c, "Dc2_FabricPick", "eno1");
                PickItem(c, "Dc2_FabricPick", "eno1"); // 두 번 골라도 한 줄
            }

            c.Shot($"sdn-fabric-node-{action}");
            written.Add($"{Field(c, "DcFabric_Interfaces").Text}".Replace("\n", " + "));
            Close();
            if (Dialogs.Current is not null) Confirm(c); // 적은 글을 버릴지 묻는다
        }

        c.Check("패브릭 노드의 인터페이스", "노드의 인터페이스를 골라 한 줄을 적음", string.Join(" | ", written),
            written[0] == "name=eno1" && written[1].Contains("name=ens19") && written[1].EndsWith(" + name=eno1"));
        await HomeAsync(c, home);

        c.Fake("version=8.0.4"); // dhcp 는 8.1, fingerprint 는 8.3 부터
        await c.Wait(c.Session.Api.GetVersionAsync());
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Ipam");
        c.WaitFor(() => HasRow(c, "netbox"));
        SelectRow(c, "netbox");
        Open("Action_Edit", "url");
        var old = Keys();
        Type(c, Field(c, "StorageDownload_Url"), "https://netbox.example.com/api2");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.Pump(500);
        var sent = Requests(c).Select(Text).ToList();
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "svc"));
        Open("Action_Add", "type");
        Open("Common_Ok", "zone");
        old.AddRange(Keys());
        Close();
        c.Check("옛 서버의 SDN 창", "8.0 이 모르는 칸은 없고 나머지는 저장됨", $"{string.Join(" ", old)} · {string.Join(" ", sent)}",
            !old.Contains("fingerprint") && !old.Contains("dhcp") && sent is [var put] && put.StartsWith("PUT /cluster/sdn/ipams/netbox"));
        await HomeAsync(c, home);
        c.Fake("version=9.1.2&sdn_more=0");
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    /// <summary>미리 보기는 9.1, 되돌리기는 9.0 부터 — 없는 서버에서는 안내줄에도 단추가 없다.</summary>
    private static async Task OldServersAsync(CheckContext c, Page? home)
    {
        var seen = new List<string>();
        foreach (var version in new[] { "8.4.1", "9.0.10" })
        {
            c.Fake("version=" + version);
            await c.Wait(c.Session.Api.GetVersionAsync());
            await OpenDatacenterAsync(c, "DcTab_Sdn");
            c.WaitFor(() => Visible<NoticeBar>(c).Any(n => n.IsVisible));
            seen.Add(string.Join(" ", Visible<NoticeBar>(c).First(n => n.IsVisible).GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible).Select(LabelOf)));
            await HomeAsync(c, home);
        }

        var apply = L.T("NodeNetwork_Apply");
        c.Check("SDN 안내줄의 단추", "8.4 는 적용만, 9.0 은 되돌리기까지", string.Join(" | ", seen), seen is [var old, var newer] &&
            old == apply && newer == $"{apply} {L.T("DcSdn_Rollback")}");
    }

    /// <summary>적용하지 않은 변경 — 목록은 적용하면 될 값과 바뀐 것을 보이고, 고칠 때는 digest 를 함께 보낸다.</summary>
    private static async Task ChangesAsync(CheckContext c, Page? home)
    {
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "dev") && HasText(c, "Sec_SdnChanges", 9)); // 라우팅 정책의 다섯 개까지
        c.Pump(300);
        c.Shot("sdn-zones");
        const string changes = "MTU: 1500 → 9000";
        var fresh = false;
        if (c.Desktop)
        {
            fresh = HasRow(c, "1450") && HasRow(c, changes); // 새로 만든 영역의 값은 pending 에만 있다
        }
        else
        {
            SelectRow(c, "prod");
            c.Pump(400);
            c.Shot("sdn-zone-sheet");
            fresh = HasRow(c, changes);
            Dialogs.HandleBack();
            c.Pump(300);
        }

        var deleted = Locked(c, "lab", "sdn-zone-deleted");
        var notice = Visible<NoticeBar>(c).First(n => n.IsVisible).Text;
        c.Check("SDN 적용 전 변경", "새 값·바뀐 내용·개수를 보이고, 지운 것은 고칠 수 없음",
            $"{notice} · 새 값 {fresh} · 지운 줄 잠김 {deleted}", notice == L.T("Sec_SdnChanges", 9) && fresh && deleted);

        var sent = new List<IReadOnlyDictionary<string, string>> { Edit(c, "prod", ("NodeNetwork_Mtu", "9100")) };
        Click(c, "DcSdn_Vnets");
        c.WaitFor(() => HasRow(c, "vnet100"));
        sent.Add(Edit(c, "vnet100", ("DcSdn_Alias", "웹")));
        SelectRow(c, "vnet100");
        Act(c, "DcSdn_Subnets");
        c.WaitFor(() => HasRow(c, "10.10.101.0/24"));
        c.Pump(300);
        c.Shot("sdn-subnets");
        sent.Add(Edit(c, "10.10.100.0/24", ("Table_Gateway", "10.10.100.254")));
        await BackAsync(c);
        Click(c, "DcSdn_Controllers");
        c.WaitFor(() => HasRow(c, "evpn1"));
        sent.Add(Edit(c, "evpn1", ("DcSdn_Asn", "65001")));
        Click(c, "DcSdn_Fabrics");
        c.WaitFor(() => HasRow(c, "fab1"));
        sent.Add(Edit(c, "fab1", ("DcFabric_Ip4Prefix", "10.101.0.0/24")));
        SelectRow(c, "fab1");
        Act(c, "DcFabric_Nodes");
        c.WaitFor(() => HasRow(c, "10.100.0.1"));
        sent.Add(Edit(c, "10.100.0.1", ("DcFabric_NodeIp", "10.101.0.1")));
        c.Pump(300);
        c.Shot("sdn-fabric-nodes");
        c.Check("SDN 고치기", "읽을 때의 digest 와, 고치지 않은 설정도 그대로 함께 — 서버에 없던 칸(포트 격리 등)은 보내지 않음",
            string.Join(" | ", sent.Select(Text)), sent.All(r => r["method"] == "PUT" && r.GetValueOrDefault("digest")?.Length == 40) &&
            Text(sent[0]).StartsWith("PUT /cluster/sdn/zones/prod bridge=vmbr0 nodes=pve1,pve2 mtu=9100 dns=cloudflare digest=") &&
            Text(sent[1]).StartsWith("PUT /cluster/sdn/vnets/vnet100 zone=prod alias=웹 tag=100 vlanaware=1 digest=") &&
            Text(sent[3]).StartsWith("PUT /cluster/sdn/controllers/evpn1 asn=65001 peers=10.0.0.1,10.0.0.2 digest="));
        await HomeAsync(c, home);
        await VnetFieldsAsync(c);
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "prod"));
        SelectRow(c, "prod");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        Type(c, Field(c, "NodeNetwork_Mtu"), "1400");
        c.Fake("stale=1");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasText(c, "FormDialog_Outdated"));
        c.Shot("sdn-outdated");
        c.Check("그사이 바뀐 SDN 설정", "저장하지 않고 까닭을 알리며, 넣은 값은 남음", $"{SheetError(c)} · MTU {Field(c, "NodeNetwork_Mtu").Text}",
            HasText(c, "FormDialog_Outdated") && Field(c, "NodeNetwork_Mtu").Text == "1400");
        c.Fake("stale=0");
        Dialogs.HandleBack();
        c.Pump(300);
        if (Dialogs.Current is not null) Confirm(c); // 넣은 값을 버릴지 묻는다
        await HomeAsync(c, home);
    }

    /// <summary>VNet 의 칸은 고른 영역의 종류를 따르고, 서브넷의 잘못된 DHCP 줄은 몇째 줄인지 알린다.</summary>
    private static async Task VnetFieldsAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Vnets");
        c.WaitFor(() => HasRow(c, "vnet100"));
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        Type(c, Field(c, "Table_Name"), "office");
        var seen = new List<string>();
        foreach (var zone in new[] { "dev", "tunnel", "prod" })
        {
            var box = Combo(c, "DcSdn_Zone");
            box.SelectedIndex = box.Items.Cast<object>().ToList().FindIndex(i => $"{i}".Contains(zone));
            c.Pump(200);
            seen.Add($"{zone} 태그 {FieldOrNull(c, "DcSdn_Tag") is not null}");
        }

        Click(c, "Common_Ok");
        c.Pump(300);
        var needed = SheetError(c);
        c.Shot("sdn-vnet-tag");
        Type(c, Field(c, "DcSdn_Tag"), "5000");
        Click(c, "Common_Ok");
        c.Pump(300);
        var range = SheetError(c);
        Type(c, Field(c, "DcSdn_Tag"), "500");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        var sent = Text(Requests(c, clear: true)[0]);
        c.Check("VNet 의 영역과 태그", "simple 은 태그 없음, vlan 은 태그가 꼭 있고 4094 까지", $"{string.Join(", ", seen)} · {needed} · {range} · {sent}",
            seen is ["dev 태그 False", "tunnel 태그 True", "prod 태그 True"] && needed == L.T("Dc2_VnetTagNeeded", "VLAN") &&
            range.Contains("4094") && sent == "POST /cluster/sdn/vnets vnet=office zone=prod tag=500");

        c.WaitFor(() => HasRow(c, "vnet100"));
        SelectRow(c, "vnet100");
        Act(c, "DcSdn_Subnets");
        c.WaitFor(() => HasRow(c, "10.10.101.0/24"));
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        Type(c, Field(c, "Table_Cidr"), "10.10.102.0/24");
        Type(c, Field(c, "DcSdn_DhcpRange"), "10.10.102.10 - 10.10.102.20\n10.10.102.50");
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("sdn-subnet-range");
        c.Check("DHCP 범위의 잘못된 줄", "몇째 줄인지 알림", SheetError(c).ReplaceLineEndings(" "), SheetError(c) == L.T("Dc2_DhcpLine", 2, "10.10.102.50"));
        Dialogs.HandleBack();
        c.Pump(300);
        if (Dialogs.Current is not null) Confirm(c);
    }

    /// <summary>패브릭 위에 만든 VXLAN·EVPN — 상대 주소 없이도 다른 칸을 고칠 수 있다.</summary>
    private static async Task UnderlayAsync(CheckContext c, Page? home)
    {
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "overlay"));
        var zone = Text(Edit(c, "overlay", ("NodeNetwork_Mtu", "1400"), "sdn-zone-fabric"));

        SelectRow(c, "tunnel");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(200);
        Combo(c, "Sec_SdnFabric").SelectedIndex = 1;
        c.Pump(200);
        var hidden = FieldOrNull(c, "DcSdn_Peers") is null;
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Pump(500);
        var moved = Text(Requests(c, clear: true).Single());

        Click(c, "DcSdn_Controllers");
        c.WaitFor(() => HasRow(c, "evpn2"));
        var controller = Text(Edit(c, "evpn2", ("DcSdn_Asn", "65011")));
        c.Check("패브릭을 쓰는 SDN", "상대 주소를 묻지 않고, 패브릭과 고친 값을 보냄 — 주소를 쓰던 것은 패브릭을 고르면 주소를 지움", $"{zone} | {moved} | {controller}",
            zone.StartsWith("PUT /cluster/sdn/zones/overlay fabric=fab1 mtu=1400 digest=") &&
            hidden && moved.StartsWith("PUT /cluster/sdn/zones/tunnel fabric=fab1 delete=peers digest=") &&
            controller.StartsWith("PUT /cluster/sdn/controllers/evpn2 asn=65011 fabric=fab1 digest="));
        await HomeAsync(c, home);
    }

    /// <summary>라우팅 정책 — 다른 SDN 목록처럼 적용하면 될 값을 보이고, 그 값에서 고친다.</summary>
    private static async Task RoutingAsync(CheckContext c, Page? home)
    {
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "SdnRoute_Tab");
        c.WaitFor(() => HasRow(c, "pl-partner"));
        c.Pump(300);
        c.Shot("sdn-prefix-lists");
        var lists = Rows(c);
        SelectRow(c, "pl-internal");
        Act(c, "SdnRoute_Entries");
        c.WaitFor(() => HasRow(c, "10.0.0.0/8"));
        var entry = Text(Edit(c, "10.0.0.0/8", ("SdnRoute_Prefix", "10.0.0.0/9")));
        c.WaitFor(() => HasRow(c, "10.0.0.0/9"));
        c.Shot("sdn-prefix-entries");
        c.Check("접두사 항목 고치기", "비어 있는 최소·최대 길이는 따로따로 지워 달라고 해 저장됨", $"{entry} → {string.Join(" / ", Rows(c))}",
            entry.StartsWith("PUT /cluster/sdn/prefix-lists/pl-internal/entries/10 action=permit prefix=10.0.0.0/9 delete=ge\nle digest=") && HasRow(c, "10.0.0.0/9"));
        await BackAsync(c);

        Click(c, "SdnRoute_RouteMaps");
        c.WaitFor(() => HasRow(c, "rm-new"));
        c.Pump(300);
        c.Shot("sdn-route-maps");
        var maps = Rows(c);
        bool Has(IEnumerable<string> rows, string name, string text, string state) =>
            rows.Single(row => row.Contains(name)) is var row && row.Contains(text) && row.Contains(state);
        var (added, changed, removed) = (L.T("Tables_State_new"), L.T("Tables_State_changed"), L.T("Tables_State_deleted"));
        var locked = Locked(c, "rm-old", "sdn-route-map-deleted");
        c.Check("라우팅 정책의 적용 전 변경", "새 항목은 새 값으로, 바뀐 것은 바뀔 값으로, 지운 것은 고칠 수 없음",
            $"{string.Join(" / ", lists)} | {string.Join(" / ", maps)} · 지운 줄 잠김 {locked}",
            Has(lists, "pl-partner", "", added) && Has(lists, "pl-old", "", removed) && lists.Single(row => row.Contains("pl-internal")) == "pl-internal" &&
            Has(maps, "rm-new", "permit", added) && Has(maps, "rm-out", "deny", changed) && Has(maps, "rm-old", "permit", removed) &&
            !new[] { added, changed, removed }.Any(maps.Single(row => row.Contains("rm-in")).Contains) && locked);

        var edited = Text(Edit(c, "rm-out", ("SdnRoute_Set", "key=metric,value=7"), "sdn-route-map-edit"));
        SelectRow(c, "rm-new");
        var deleted = Ask(c, () => Act(c, "Action_Delete"));
        c.Check("라우트 맵 고치기·지우기", "적용 전 동작(deny)과 조건 두 줄을 그대로 보내고, 새 항목은 이름과 순서로 지움", $"{edited} | {deleted}",
            edited.StartsWith("PUT /cluster/sdn/route-maps/entries/rm-out/entry/10 action=deny match=key=ip-address-prefix-list,value=pl-internal\nkey=metric,value=5 " +
            "set=key=metric,value=7 delete=call\nexit-action digest=") &&
            deleted == $"{L.T("SdnRoute_DeleteMapConfirm", "rm-new", 20)} / DELETE /cluster/sdn/route-maps/entries/rm-new/entry/20" && !HasRow(c, "rm-new"));

        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(200);
        var written = Fields().Exists(field => field.LabelKey == "Dc2_RoutePickMatch") ? PickRules(c) : "고르는 칸이 없음";
        c.Check("라우트 맵 — 골라서 적기", "조건과 설정의 이름을 고르고 값만 이어 적음. 값을 안 적으면 알리고, 끝난 뒤 동작도 고름", written,
            written == $"{L.T("Dc2_NoValue", "key=vni,value=")} | POST /cluster/sdn/route-maps/entries route-map-id=rm-vni order=30 action=permit exit-action=key=on-match-goto,value=50 " +
            "match=key=vni,value=100 set=key=ip-next-hop-unchanged\nkey=metric,value=5");
        await HomeAsync(c, home);
    }

    private static string PickRules(CheckContext c)
    {
        Type(c, Field(c, "Table_Name"), "rm-vni");
        Type(c, Field(c, "SdnRoute_Seq"), "30");
        PickItem(c, "Dc2_RoutePickMatch", "vni", "sdn-route-pick");
        PickItem(c, "Dc2_RoutePickSet", "ip-next-hop-unchanged");
        PickItem(c, "Dc2_RoutePickSet", "metric");
        Field(c, "SdnRoute_Set").Text += "5";
        Click(c, "Common_Ok");
        c.Pump(300);
        var refused = string.Join(" ", SheetErrors(c));
        Field(c, "SdnRoute_Match").Text += "100";
        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(200);
        PickItem(c, "SdnRoute_ExitAction", "on-match-goto");
        Type(c, Field(c, "Dc2_RouteTarget"), "50");
        c.Shot("sdn-route-map-add");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        return $"{refused} | {Text(Requests(c, clear: true).Single())}";
    }

    /// <summary>적용 미리 보기와 적용 — 노드마다 바뀌는 것을 보이고, 함께 적용되는 노드 설정을 알린 뒤 묻는다.</summary>
    private static async Task ApplyAsync(CheckContext c)
    {
        c.Fake("net_pending=pve2");
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "prod"));

        Act(c, "DcSdn_DryRun");
        c.WaitFor(() => DiffLine(c, "+ vni 10000") is not null);
        c.Pump(300);
        c.Shot("sdn-preview");
        var node = Visible<ComboBox>(c).First();
        var (local, added, removed) = (node.SelectedItem, DiffLine(c, "+ vni 10000"), DiffLine(c, "- bgp router-id 192.168.10.1\n"));
        c.Fake("sdn_delay_ms=600");
        node.SelectedItem = "pve2";
        c.Pump(200);
        c.Shot("sdn-preview-loading");
        var reading = HasText(c, "StorageGraph_Loading");
        c.Fake("sdn_delay_ms=0");
        c.WaitFor(() => HasText(c, "Sec_SdnNoChangeOnNode"));
        c.Shot("sdn-preview-none");
        var none = HasText(c, "Sec_SdnNoChangeOnNode");
        c.Fake("sdn_denied=1");
        foreach (var name in new[] { "pve1", "pve2", "pve1" }) node.SelectedItem = name; // 읽는 사이 다른 노드를 고르면 앞의 실패는 버린다
        c.WaitFor(() => HasText(c, "Tables_Retry"));
        c.Shot("sdn-preview-denied");
        var denied = Visible<NoticeBar>(c).First().Text;
        c.Fake("sdn_denied=0");
        Click(c, "Tables_Retry");
        c.WaitFor(() => DiffLine(c, "+ vni 10000") is not null);
        c.Check("SDN 적용 미리 보기", "접속한 노드의 바뀌는 줄을 색으로, 다른 노드는 읽는 중이라고, 없으면 없다고, 권한이 없으면 까닭을",
            $"{local} · +{added?.Foreground} -{removed?.Foreground} · 읽는 중 {reading} · 없음 {none} · {denied}",
            local as string == "pve1" && added?.Foreground == StatusChip.BrushOf(StatusLevel.Good) &&
            removed?.Foreground == StatusChip.BrushOf(StatusLevel.Error) && reading && none && denied == L.T("Sec_SdnPreviewDenied") &&
            DiffLine(c, "+ vni 10000") is not null);
        await BackAsync(c);

        ClearRequests(c);
        Act(c, "NodeNetwork_Apply");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("sdn-apply-confirm");
        var question = Dialogs.Current!;
        question.CancelCommand.Execute(null);
        c.Pump(300);
        var cancelled = Requests(c).Count;
        Act(c, "NodeNetwork_Apply");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        var sent = Requests(c, clear: true).Select(Text).ToList();
        c.Check("SDN 적용", "함께 적용되는 노드를 알리고, 취소하면 보내지 않음", $"'{question.Message.ReplaceLineEndings(" ")}' · 취소 {cancelled} · {string.Join(" / ", sent)}",
            question.IsDestructive && question.Message.Contains("pve2") && !question.Message.Contains("pve1") && cancelled == 0 &&
            sent is ["PUT /cluster/sdn"]);
    }

    /// <summary>지우고 적용하지 않은 줄 — PC 는 단추를 끄고 까닭을, 휴대폰은 단추를 빼고 보인다.</summary>
    private static bool Locked(CheckContext c, string row, string shot)
    {
        SelectRow(c, row);
        c.Shot(shot);
        if (c.Desktop)
            return Visible<Button>(c).First(b => LabelOf(b) == L.T("Action_Edit")) is { IsEffectivelyEnabled: false } edit &&
                   ToolTip.GetTip(edit) as string == L.T("Sec_SdnDeleted");

        var none = !HasText(c, "Action_Edit") && !HasText(c, "Action_Delete");
        Dialogs.HandleBack();
        c.Pump(300);
        return none;
    }

    /// <summary>표의 줄(휴대폰은 카드)마다 보이는 글.</summary>
    private static List<string> Rows(CheckContext c) =>
        [.. Visible<Control>(c).Where(x => x is DataGridRow or ListBoxItem && x.DataContext is TableRow)
            .Select(x => string.Join(" ", x.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t))))];

    private static Run? DiffLine(CheckContext c, string start)
    {
        return Visible<SelectableTextBlock>(c).SelectMany(t => t.Inlines ?? []).OfType<Run>().FirstOrDefault(r => r.Text?.StartsWith(start) == true);
    }
}
