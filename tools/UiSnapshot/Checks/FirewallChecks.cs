using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;
using static UiSnapshot.Checks.SecurityChecks;

namespace UiSnapshot.Checks;

/// <summary>방화벽 — 서버 기본값대로 보이는지, 표에서 켜고 끄고 옮기는 것과 규칙 창이 고친 것만 보내는지 요청 내용까지 본다.</summary>
public static class FirewallChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await FirewallSwitchAsync(c);
        await HomeAsync(c, home);
        await RulesAsync(c, home);
        await RuleFormAsync(c, home);
        await OptionsAsync(c, home);
        await OddValuesAsync(c, home);
    }

    /// <summary>방화벽 켜기·끄기 — 정한 값이 없으면 서버 기본값으로 보이고, 바꿔야만 적용할 수 있다.</summary>
    private static async Task FirewallSwitchAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve2", "GuestTab_Firewall");
        c.WaitFor(() => Switch(c)?.IsChecked is not null);
        c.Pump(300);
        c.Shot("fw-node-default");
        c.Check("정하지 않은 노드 방화벽", "켜짐(기본값)으로 보이고 그대로는 적용할 수 없음",
            $"{Switch(c)!.Content} · {Switch(c)!.IsChecked} · 적용 {Apply(c).IsEffectivelyEnabled}",
            Switch(c) is { IsChecked: true } on && on.Content as string == L.T("Sec_FwUseDefault", L.T("Sec_On")) && !Apply(c).IsEffectivelyEnabled);

        ClickAt(c, Switch(c)!);
        ClearRequests(c);
        ClickAt(c, Apply(c));
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("fw-node-off-confirm");
        var question = Dialogs.Current!;
        question.CancelCommand.Execute(null);
        c.Pump(300);
        var cancelled = Requests(c).Count;
        ClickAt(c, Apply(c));
        Confirm(c);
        c.WaitFor(() => HasText(c, "FirewallWindow_M03", L.T("Firewall_StateDisabled")));
        c.Shot("fw-node-off");
        var sent = Requests(c);
        c.Check("노드 방화벽 끄기", "어느 노드인지 묻고, 취소하면 보내지 않고, 확인하면 한 번만", $"'{question.Message}' · 취소 {cancelled} · {string.Join(" / ", sent.Select(Text))}",
            question.Message.Contains("pve2") && question.IsDestructive && cancelled == 0 && sent.Count == 1 &&
            sent[0]["path"] == "/nodes/pve2/firewall/options" && sent[0]["enable"] == "0" && sent[0].ContainsKey("digest") &&
            !Apply(c).IsEffectivelyEnabled && Switch(c)!.Content as string == L.T("FirewallWindow_03"));
        await BackAsync(c);
        if (!c.Desktop) await BackAsync(c);

        c.Fake("fw_unreadable=1");
        await OpenNodeAsync(c, "pve2", "GuestTab_Firewall");
        c.WaitFor(() => HasText(c, "Tables_Retry"));
        c.Shot("fw-node-unreadable");
        var notice = Visible<NoticeBar>(c).First();
        var why = notice.Text;
        var locked = !Switch(c)!.IsEffectivelyEnabled && !Apply(c).IsEffectivelyEnabled;
        c.Fake("fw_unreadable=0");
        Click(c, "Tables_Retry");
        c.WaitFor(() => Switch(c)!.IsEffectivelyEnabled);
        c.Check("방화벽 옵션을 못 읽으면", "까닭을 보이고 잠갔다가 다시 읽으면 풀림", $"'{why}' · 잠김 {locked} · 다시 읽은 값 {Switch(c)!.IsChecked}",
            locked && why?.Contains("Permission denied") == true && !notice.IsVisible && Switch(c)!.IsChecked == false);
    }

    /// <summary>규칙 표 — 표에서 바로 켜고 끄고 옮긴다. 한 번만 묻고, 그 값과 digest 만 보낸다.</summary>
    private static async Task RulesAsync(CheckContext c, Page? home)
    {
        const string rules = "PUT /nodes/pve1/qemu/101/firewall/rules/";
        await OpenAsync(c, 101, "firewall");
        c.WaitFor(() => HasRow(c, "8006"));
        c.Pump(300);
        c.Shot("fw-rules");
        var toggle = Switch(c)!;
        c.Check("정하지 않은 게스트 방화벽", "꺼짐(기본값)이라고 끝까지 보임",
            $"{toggle.Content} · {toggle.IsChecked} · 폭 {toggle.Bounds.Width:0} / {toggle.DesiredSize.Width:0}",
            toggle.Content as string == L.T("Sec_FwUseDefault", L.T("Sec_Off")) && toggle is { IsChecked: false } && toggle.Bounds.Width >= toggle.DesiredSize.Width);
        if (!c.Desktop)
        {
            SelectRow(c, "monitoring");
            c.WaitFor(() => Dialogs.Sheet is RowDetailSheet);
            c.Pump(400);
            c.Shot("fw-rule-sheet");
            var first = LabelOf(Visible<Button>(c).First(b => ToolTip.GetTip(b) is string));
            var top = Ask(c, () => Click(c, "Sec_MoveTop"));
            SelectRow(c, "monitoring");
            var off = Ask(c, () => Click(c, "Sec_TurnOff"));
            c.Shot("fw-rules-moved");
            c.Check("규칙 상세 시트", "첫 작업은 끄기, 맨 위로 옮긴 뒤 새 번호로 끔", $"{first} · {top} | {off}",
                first == L.T("Sec_TurnOff") && top.Contains(L.T("Sec_PlaceTop")) && top.Contains(rules + "4 moveto=0 digest=") && off.Contains(rules + "0 enable=0 digest="));
        }
        else
        {
            var grid = Visible<DataGrid>(c).First();
            var comment = Header(c, "FirewallWindow_13");
            var end = comment.TranslatePoint(new Point(comment.Bounds.Width, 0), grid)!.Value.X;
            c.Check("규칙 표 폭", "옆으로 밀지 않아도 목적지 포트부터 설명까지 다 보임", $"설명 열 끝 {end:0} / 표 {grid.Bounds.Width:0}",
                end <= grid.Bounds.Width && HasRow(c, "웹 관리 화면(사내에서만)"));
            PressAndDrag(c, grid);
        }

        await HomeAsync(c, home);
        c.Fake("fw_rule_error=1");
        await OpenAsync(c, 101, "firewall");
        c.WaitFor(() => HasText(c, "Sec_RuleProblems", 1));
        c.Pump(300);
        c.Shot("fw-rules-error");
        const string why = "no such alias 'office'";
        var shown = HasRow(c, why);
        if (!c.Desktop)
        {
            SelectRow(c, "관리망에서 SSH");
            c.Pump(400);
            c.Shot("fw-rule-error-sheet");
            shown = HasRow(c, why) && HasText(c, "Tables_State_error");
            Dialogs.HandleBack();
        }

        SelectRow(c, c.Desktop ? "8006" : "관리망에서 SSH");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(300);
        c.Shot("fw-rule-error-edit");
        var marked = string.Join(" ", SheetErrors(c));
        Type(c, Visible<TextBox>(c).First(b => b.Text == (c.Desktop ? "192.168.10.0/24" : "+dc/management")), "+dc/office");
        var left = SheetErrors(c).Count;
        Dialogs.HandleBack();
        c.Pump(300);
        if (Dialogs.Current is not null) Confirm(c); // 넣은 값을 버릴지 묻는다
        c.Check("오류가 있는 규칙", "몇 개인지 알리고 그 줄에 까닭, 고치는 창은 그 칸에 — 고치면 사라짐",
            $"{Visible<NoticeBar>(c).First(n => n.IsVisible).Text} · 까닭 {shown} · 칸 '{marked}' → {left}", shown && marked == why && left == 0);
        c.Fake("fw_rule_error=0");
        await HomeAsync(c, home);
    }

    /// <summary>PC — 체크 칸을 누르고, 줄을 끌어 놓는다.</summary>
    private static void PressAndDrag(CheckContext c, DataGrid grid)
    {
        const string rules = "PUT /nodes/pve1/qemu/101/firewall/rules/";
        CheckBox Box(string port) => Visible<CheckBox>(c).First(b => b.DataContext is TableRow row && row["dport"] == port);
        string Order() => string.Join(" ", grid.ItemsSource.Cast<TableRow>().Select(r => $"{r["pos"]}:{r["action"]}"));
        string? Chosen() => (grid.SelectedItem as TableRow)?["dport"];

        ClearRequests(c);
        ClickAt(c, Box("22"));
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("fw-rule-off-confirm");
        Dialogs.Current!.CancelCommand.Execute(null);
        c.Pump(300);
        var cancelled = $"{Requests(c).Count}건, 켜짐 {Box("22").IsChecked}";
        var off = Ask(c, () => ClickAt(c, Box("22")));
        c.Shot("fw-rule-off");
        var afterOff = $"켜짐 {Box("22").IsChecked}, 고른 줄 {Chosen()}";
        var on = Ask(c, () => Act(c, "Sec_TurnOn"));
        c.Check("규칙 켜기·끄기", "체크 칸·메뉴로 묻고, 취소하면 그대로, 바꾼 뒤에도 골라져 있음", $"취소 {cancelled} · {off} → {afterOff} · {on}",
            cancelled == "0건, 켜짐 True" && afterOff == "켜짐 False, 고른 줄 22" && Chosen() == "22" &&
            off.StartsWith(L.T("Sec_RuleOffConfirm", 3, "DROP tcp 22")) && off.Contains(rules + "3 enable=0 digest=") && on.Contains(rules + "3 enable=1 digest="));

        var before = Order();
        Drag(c, "igmp", "igmp", 0.9);
        var stay = Dialogs.Current is null && Requests(c).Count == 0;
        Drag(c, "igmp", "tcp", 0.1, shot: "fw-rule-drag", cancel: true);
        stay &= Dialogs.Current is null;
        var up = Ask(c, () => Drag(c, "모니터링 에이전트", "igmp", 0.1));
        c.Shot("fw-rule-dragged");
        var afterUp = Order();
        var down = Ask(c, () => Drag(c, "모니터링 에이전트", "DNS", 0.9));
        c.Check("규칙 끌어 옮기기", "제자리·Esc 는 아무것도 안 하고, 여러 칸을 한 번 묻고 옮김", $"{before} → {up} → {afterUp} → {down} → {Order()}",
            stay && up.Contains(rules + "4 moveto=2 digest=") && down.Contains(rules + "2 moveto=7 digest=") && Order().EndsWith("6:monitoring"));

        ClickAt(c, Header(c, "FirewallWindow_08"));
        var sorted = Order();
        Drag(c, "igmp", "DNS", 0.9);
        c.Shot("fw-rule-sorted");
        c.Check("정렬한 동안 끌면", "옮기지 않고 까닭을 알림", sorted, sorted.EndsWith("3:DROP 6:monitoring 4:REJECT") && HasText(c, "Sec_ReorderBlocked") && Dialogs.Current is null);
    }

    /// <summary>그 글자가 있는 줄을 다른 줄의 위(0)~아래(1) 어디쯤에 놓는다.</summary>
    private static void Drag(CheckContext c, string from, string to, double part, string? shot = null, bool cancel = false)
    {
        var start = Visible<TextBlock>(c).First(t => t.Text == from);
        var row = Visible<TextBlock>(c).First(t => t.Text == to).FindAncestorOfType<DataGridRow>()!;
        var at = start.TranslatePoint(new Point(4, start.Bounds.Height / 2), c.Window)!.Value;
        var end = row.TranslatePoint(new Point(60, row.Bounds.Height * part), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, MouseButton.Left);
        c.Window.MouseMove(at + new Vector(0, end.Y > at.Y ? 8 : -8), RawInputModifiers.LeftMouseButton);
        c.Window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        c.Pump(200);
        if (shot is not null) c.Shot(shot);
        if (cancel) c.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        c.Window.MouseUp(end, MouseButton.Left);
        c.Pump(300);
    }

    /// <summary>규칙 창 — 걸리는 곳에 맞는 방향만, 프로토콜에 맞는 칸만 있고, 별칭은 범위를 붙여 넣는다.</summary>
    private static async Task RuleFormAsync(CheckContext c, Page? home)
    {
        void Open()
        {
            Click(c, "Action_Add");
            c.WaitFor(() => Dialogs.Sheet is FormSheet);
            c.Pump(300);
        }

        string Send()
        {
            ClearRequests(c);
            Click(c, "Common_Ok");
            Confirm(c);
            c.WaitFor(() => Dialogs.Sheet is null);
            c.Pump(500);
            return Text(Requests(c, clear: true).Single());
        }

        string Items(string labelKey) => string.Join(" ", Combo(c, labelKey).Items.OfType<string>());
        bool Has(string labelKey) => FieldOrNull(c, labelKey) is not null;

        await OpenAsync(c, 101, "firewall");
        c.WaitFor(() => HasRow(c, "8006"));
        Open();
        var guest = Items("FirewallWindow_07");
        var faces = $"게스트 {Has("FwRule_Iface")}";
        Type(c, Field(c, "FirewallWindow_10"), "tcp ip");
        Click(c, "Common_Ok");
        var wrong = string.Join(" ", SheetErrors(c));
        Type(c, Field(c, "FirewallWindow_10"), "IGMP");
        var refs = PickFrom(c, "FirewallWindow_12", "guest/office", "fw-rule-refs");
        PickFrom(c, "FwRule_Dest", "+dc/management");
        var igmp = Send();
        Open();
        Type(c, Field(c, "FirewallWindow_10"), "6");
        Type(c, Field(c, "Sec_DestPort"), "22");
        var six = Send();
        c.Check("프로토콜과 별칭", "이름·번호로 적고, 같은 이름의 별칭은 범위로 가른다", $"틀리면 '{wrong}' · {refs} · {igmp} | {six}",
            wrong == L.T("Sec_ProtoInvalid") && refs == "+dc/management dc/office guest/office +sdn/vnet100-all" &&
            igmp.EndsWith("type=in enable=1 action=ACCEPT proto=igmp source=guest/office dest=+dc/management") && six.EndsWith("proto=6 dport=22"));

        Open();
        var before = $"{Has("Sec_DestPort")}/{Has("FwRule_IcmpType")}";
        PickFrom(c, "FirewallWindow_10", "ipv6-icmp", "fw-rule-protocols");
        var after = $"{Has("Sec_DestPort")}/{Has("FwRule_IcmpType")}";
        Type(c, Field(c, "FwRule_IcmpType"), L.T("Sec_IcmpPing")[..1]);
        c.Pump(300);
        c.Shot("fw-rule-icmp");
        var found = string.Join(" ", Offered(c).Select(i => $"{i.DataContext}"));
        PickFrom(c, "FwRule_IcmpType", "echo-request");
        var ping = Send();
        c.Check("ICMP 유형", "ICMP 일 때만 포트 대신 보이고, 설명으로 찾아 고른다", $"포트/유형 {before} → {after} · 찾은 것 {found} · {ping}",
            before == "True/False" && after == "False/True" && found.StartsWith("echo-request echo-reply") && ping.EndsWith("proto=ipv6-icmp icmp-type=echo-request"));
        await HomeAsync(c, home);

        await OpenNodeAsync(c, "pve2", "GuestTab_Firewall");
        c.WaitFor(() => HasRow(c, "8006"));
        Open();
        var node = Items("FirewallWindow_07");
        Combo(c, "FirewallWindow_07").SelectedIndex = 2;
        Combo(c, "FirewallWindow_08").SelectedIndex = 2;
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Shot("fw-rule-forward");
        var refused = HasText(c, "Sec_ForwardNoReject") && Requests(c).Count == 0;
        Combo(c, "FirewallWindow_08").SelectedIndex = 1;
        var forward = Send();
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Vnets");
        c.WaitFor(() => HasRow(c, "vnet100"));
        SelectRow(c, "vnet100");
        Act(c, "GuestTab_Firewall");
        c.WaitFor(() => HasRow(c, "8006"));
        Open();
        var vnet = $"{Items("FirewallWindow_07")} · {Items("FirewallWindow_08")}";
        faces += $" VNet {Has("FwRule_Iface")}";
        Dialogs.HandleBack();
        await HomeAsync(c, home);
        var (inOut, forwardName) = ($"{L.T("Choice_FwIn")} {L.T("Choice_FwOut")}", L.T("Choice_FwForward"));
        c.Check("쓸 수 있는 방향과 동작", "게스트는 수신·송신, VNet 은 전달만, 전달에는 거부가 없음", $"게스트 {guest} | 노드 {node} | VNet {vnet} · 막음 {refused} · {forward}",
            guest == inOut && node == $"{inOut} {forwardName}" && vnet == $"{forwardName} · {L.T("Choice_FwAccept")} {L.T("Choice_FwDrop")}" &&
            refused && forward.EndsWith("type=forward enable=1 action=DROP"));

        bool CanInsert() => Visible<Button>(c).Any(b => LabelOf(b) == L.T("FwRule_InsertGroup") ||
            b.Flyout is MenuFlyout menu && menu.Items.OfType<MenuItem>().Any(item => item.Header as string == L.T("FwRule_InsertGroup")));

        await OpenDatacenterAsync(c, "GuestTab_Firewall");
        c.Pump(500);
        var datacenter = CanInsert();
        Click(c, "DcFirewall_Groups");
        c.WaitFor(() => HasRow(c, "monitoring"));
        SelectRow(c, "monitoring");
        Act(c, "DcFirewall_Rules");
        c.WaitFor(() => HasRow(c, "9100"));
        c.Shot("fw-group-rules");
        var group = CanInsert();
        Open();
        c.Shot("fw-group-rule-add");
        faces += $" 보안 그룹 {Has("FwRule_Iface")}";
        Dialogs.HandleBack();
        await HomeAsync(c, home);
        c.Check("여러 곳이 함께 쓰는 규칙", "보안 그룹에는 다른 그룹을 못 넣고, 그룹과 VNet 의 규칙에는 인터페이스 칸이 없다",
            $"그룹 넣기 데이터센터 {datacenter} 보안 그룹 {group} · 인터페이스 {faces}",
            datacenter && !group && faces == "게스트 True VNet False 보안 그룹 False");
    }

    /// <summary>옵션 — 게스트·노드 옵션과 같은 목록이라 휴대폰은 누르면 바로 고친다. 로그 속도 제한은 칸을 나눈다.</summary>
    private static async Task OptionsAsync(CheckContext c, Page? home)
    {
        string[] added = ["Dc2_ConntrackTimeout", "Dc2_TcpFlagsLog", "Dc2_SmurfLog"];
        await OpenAsync("pve2", "DcFirewall_LogIn");
        var missing = added.Where(key => !Find(key)).ToList();
        c.Check("노드 방화벽 옵션", "연결 추적 시간과 두 필터의 로그 수준도 있음", missing.Count == 0 ? "모두 있음" : $"없음 {string.Join(" ", missing)}", missing.Count == 0);

        Find("DcFirewall_LogOut");
        c.Shot("fw-node-options");
        var direct = Edit("DcFirewall_LogOut");
        c.Shot("fw-option-edit");
        var log = direct ? Send(() => Combo(c, "DcFirewall_LogOut").SelectedIndex = 7) : null; // info
        c.Check("방화벽 옵션 고치기", "휴대폰은 줄을 누르면 바로 고치는 창, 고친 것만 digest 와 함께", $"바로 {direct} · {(log is null ? "" : Text(log))}",
            log is not null && log["log_level_out"] == "info" && log.ContainsKey("digest") && !log.ContainsKey("log_level_in"));
        await HomeAsync(c, home);

        await OpenAsync(null, "DcFirewall_LogRateLimit");
        var before = $"{HardwareChecks.FindRow(c, L.T("DcFirewall_LogRateLimit"))}";
        c.Shot("fw-options");
        Edit("DcFirewall_LogRateLimit");
        c.Shot("fw-log-limit");
        var split = FieldOrNull(c, "Dc2_LogRate") is not null;
        var limit = split
            ? Send(() =>
            {
                Type(c, Field(c, "Dc2_LogRate"), "100");
                Combo(c, "Dc2_LogRateUnit").SelectedItem = L.T("Dc2_Per_minute");
            })
            : null;
        c.Check("로그 속도 제한", "읽을 수 있는 글로 보이고, 수·기간·한꺼번에 허용할 수를 칸으로 고침", $"{before} · {(limit is null ? "글자 칸" : Text(limit))}",
            before.Contains(L.T("Dc2_LogRateText", 10, L.T("Dc2_Per_second"), 20)) && limit?["log_ratelimit"] == "enable=1,burst=20,rate=100/minute");
        await HomeAsync(c, home);

        async Task OpenAsync(string? node, string firstKey)
        {
            if (node is null) await OpenDatacenterAsync(c, "GuestTab_Firewall");
            else await OpenNodeAsync(c, node, "GuestTab_Firewall");
            ClickAt(c, Visible<RadioButton>(c).First(b => LabelOf(b) == L.T("GuestTab_Options")));
            c.WaitFor(() => HasText(c, firstKey));
        }

        bool Find(string key) // 휴대폰은 화면 밖의 줄을 만들지 않는다
        {
            if (Visible<TextBox>(c).FirstOrDefault(t => t.PlaceholderText == L.T("TableTab_Filter")) is { } filter) filter.Text = L.T(key);
            c.Pump(400);
            return HasText(c, key);
        }

        bool Edit(string key)
        {
            SelectRow(c, L.T(key));
            if (c.Desktop) Click(c, "Action_Edit");
            c.WaitFor(() => Dialogs.Sheet is not null);
            c.Pump(300);
            return Dialogs.Sheet is FormSheet;
        }

        IReadOnlyDictionary<string, string> Send(Action change)
        {
            change();
            ClearRequests(c);
            Click(c, "Common_Ok");
            Confirm(c);
            c.WaitFor(() => Dialogs.Sheet is null);
            return Requests(c, clear: true).Single();
        }
    }

    /// <summary>목록에 없는 지금 값 — 다른 칸만 고쳐도 말없이 바뀌거나 지워지지 않는다.</summary>
    private static async Task OddValuesAsync(CheckContext c, Page? home)
    {
        c.Fake("odd_values=1");
        c.Fake("fw_no_macros=1");
        await OpenNodeAsync(c, "pve2", "GuestTab_Firewall");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("멀티캐스트") == true));
        var igmp = Edit(c, "멀티캐스트", ("FirewallWindow_13", "IGMP"));
        var macro = Edit(c, "관리망에서 SSH", ("FirewallWindow_13", "관리 SSH"));
        c.Shot("fw-rules-icmp");
        var ping = Edit(c, "핑만", ("FirewallWindow_13", "핑"), "fw-rule-old-icmp");
        c.Check("옛 ICMP 규칙", "포트 칸에 적힌 유형을 유형으로 옮겨 보냄 — 모든 ICMP 를 여는 규칙이 되지 않음", Text(ping),
            ping["proto"] == "icmp" && ping.GetValueOrDefault("icmp-type") == "echo-request" && !ping.ContainsKey("dport") && ping["delete"].Split(',').Contains("dport"));
        var number = Edit(c, "핑", ("FwRule_IcmpType", "8"));
        c.Check("ICMP 유형 번호", "서버가 번호를 받는 포트 칸으로 보냄", Text(number),
            number["proto"] == "icmp" && number.GetValueOrDefault("dport") == "8" && !number.ContainsKey("icmp-type") && number["delete"].Split(',').Contains("icmp-type"));
        c.Fake("fw_no_macros=0");
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "GuestTab_Backup");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("21:00") == true));
        var job = Edit(c, "21:00", ("Table_Comment", "DB"));
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "GuestTab_Options");
        c.WaitFor(() => HasText(c, "DcOpt_Crs"));
        SelectRow(c, L.T("DcOpt_Crs")); // 휴대폰은 누르면 바로 열린다
        if (c.Desktop) Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(300);
        c.Shot("crs-odd");
        ClickAt(c, CheckBoxOf(c, "DcOpt_CrsRebalance"));
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        var crs = Requests(c, clear: true).Single();
        await HomeAsync(c, home);
        c.Fake("odd_values=0");
        c.Check("목록에 없는 값", "다른 칸만 고치면 프로토콜·매크로·꺼진 저장소·CRS 방식은 그대로 — 지울 목록에도 없음", $"{Text(igmp)} | {Text(macro)} | {Text(job)} | {Text(crs)}",
            igmp["proto"] == "igmp" && !igmp["delete"].Split(',').Contains("proto") &&
            macro["macro"] == "SSH" && !macro["delete"].Split(',').Contains("macro") && job["storage"] == "archive" && crs["crs"].Contains("ha=dynamic"));
    }

    private static DataGridColumnHeader Header(CheckContext c, string key) => Visible<DataGridColumnHeader>(c).First(h => LabelOf(h) == L.T(key));

    private static CheckBox? Switch(CheckContext c) =>
        Visible<CheckBox>(c).FirstOrDefault(b => (b.Content as string)?.StartsWith(L.T("FirewallWindow_03")) == true);

    private static Button Apply(CheckContext c) => Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T("FirewallWindow_02"));
}
