using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;
using static UiSnapshot.Checks.SecurityChecks;

namespace UiSnapshot.Checks;

/// <summary>여러 화면에 걸친 것과 데이터센터 — <c>CHECK_ONLY=digest,rows</c> 처럼 몇 묶음만 볼 수 있다.</summary>
public static partial class CommonChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("CHECK_ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        (string, Func<CheckContext, Page?, Task>)[] groups = [("digest", DigestAsync), ("rows", RowsAsync), ("quick", QuickAsync), ("move", MoveRuleAsync),
            ("numbers", NumbersAsync), ("acl", PermissionsAsync), ("sdn", SdnStatusAsync), ("names", NamesAsync), ("ha", HaNodesAsync), ("mapping", MappingAsync), ("cluster", ClusterAsync), ("ceph", CephAsync), ("storage", StorageTypesAsync)];
        foreach (var (name, check) in groups)
        {
            if (only?.Contains(name) == false) continue;
            await check(c, home);
            await HomeAsync(c, home);
        }
    }

    /// <summary>서버가 그 버전인 것처럼 — 앱은 접속할 때 읽은 버전을 쓰므로 다시 읽는다.</summary>
    private static async Task UseVersionAsync(CheckContext c, string version)
    {
        c.Fake("pve_version=" + version);
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    private static string Status(CheckContext c) =>
        TextBlocks(c).FirstOrDefault(t => t.Classes.Contains("DialogStatus"))?.Text ?? "";

    /// <summary>표의 줄이나 카드의 글 — 한 줄에 하나씩.</summary>
    private static List<string> Rows(CheckContext c) => (c.Desktop ? Visible<DataGridRow>(c).Cast<Control>() : Visible<ListBoxItem>(c))
        .Select(row => string.Join(" ", row.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Text?.Length > 0).Select(t => t.Text)))
        .ToList();

    /// <summary>창 안의 하위 탭 — 표의 칸에도 같은 글이 있을 수 있다.</summary>
    private static void OpenSubTab(CheckContext c, string key)
    {
        c.WaitFor(() => HasText(c, key));
        ClickAt(c, TextBlocks(c).Last(t => t.Text == L.T(key) && t.FindAncestorOfType<DataGrid>() is null));
    }

    /// <summary>PC 는 줄을 두 번 누르고, 휴대폰은 카드를 눌러 시트에서 고른다.</summary>
    private static void OpenRow(CheckContext c, string text, string sheetKey)
    {
        SelectRow(c, text);
        if (c.Desktop)
        {
            var cell = TextBlocks(c).First(t => t.Text?.Contains(text) == true && t.FindAncestorOfType<DataGridRow>() is not null);
            var at = cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), c.Window)!.Value;
            for (var i = 0; i < 2; i++)
            {
                c.Window.MouseDown(at, MouseButton.Left);
                c.Window.MouseUp(at, MouseButton.Left);
            }
        }
        else
        {
            c.WaitFor(() => Dialogs.Sheet is not null);
            Click(c, sheetKey);
        }

        c.Pump(500);
    }

    // ---------------------------------------------------------------- 그사이 바뀐 것

    /// <summary>고치기는 읽은 digest 를 함께 보내고, 그사이 바뀌었으면 덮어쓰지 않고 적은 값을 둔 채 알린다.</summary>
    private static async Task DigestAsync(CheckContext c, Page? home)
    {
        await UseVersionAsync(c, "9.1.2");
        (string Tab, string? SubTab, string? Inside, string Row, string Field)[] editors =
        [
            ("GuestTab_Firewall", "DcFirewall_Groups", null, "monitoring", "Table_Comment"),
            ("GuestTab_Firewall", "DcFirewall_Aliases", null, "mgmt", "Table_Comment"),
            ("GuestTab_Firewall", "DcFirewall_IpSets", null, "blocked", "Table_Comment"),
            ("GuestTab_Firewall", "DcFirewall_IpSets", "trusted", "203.0.113.99", "Table_Comment"),
            ("DcTab_Sdn", "SdnRoute_Tab", "pl-internal", "10.0.0.0/", "SdnRoute_Prefix"),
            ("DcTab_Sdn", "SdnRoute_RouteMaps", null, "rm-in", "SdnRoute_Set"),
            ("DcTab_Realms", null, null, "corp-ad", "Table_Comment")
        ];
        foreach (var (tab, subTab, inside, row, field) in editors)
        {
            await OpenDatacenterAsync(c, tab);
            if (subTab == "SdnRoute_RouteMaps") OpenSubTab(c, "SdnRoute_Tab");
            if (subTab is not null) OpenSubTab(c, subTab);
            if (inside is not null)
            {
                c.WaitFor(() => HasRow(c, inside));
                c.Pump(300);
                OpenRow(c, inside, subTab == "SdnRoute_Tab" ? "SdnRoute_Entries" : "TableTab_Open");
            }

            c.WaitFor(() => HasRow(c, row));
            c.Pump(300);
            var name = $"{L.T(subTab ?? tab)}{(inside is null ? "" : $" {inside}")}";
            var text = field switch { "SdnRoute_Prefix" => "10.0.0.0/10", "SdnRoute_Set" => "key=metric,value=9", _ => "고친 설명" };
            var saved = Text(Edit(c, row, (field, text)));
            c.WaitFor(() => HasRow(c, row));
            c.Pump(300);

            c.Fake("stale=1");
            SelectRow(c, row);
            Act(c, "Action_Edit");
            c.WaitFor(() => FieldOrNull(c, field) is not null);
            Type(c, Field(c, field), text + "1");
            Click(c, "Common_Ok");
            Confirm(c);
            c.WaitFor(() => SheetError(c).Length > 0);
            if (field == "Table_Comment") c.Shot($"digest-{subTab ?? tab}{(inside is null ? "" : "-entry")}");
            var (refused, kept) = (SheetError(c), Field(c, field).Text);
            c.Fake("stale=0");
            Dialogs.CloseSheet();
            c.WaitFor(() => HasText(c, "Digest_Changed"));
            c.Check($"그사이 바뀐 것 — {name}", "digest 를 보내고, 바뀌었으면 적은 값을 둔 채 알리고 닫으면 다시 읽음",
                $"{saved} | {refused} · {kept} | {Status(c)}",
                saved.Contains("digest=") && refused == L.T("FormDialog_Outdated") && kept == text + "1" && Status(c) == L.T("Digest_Changed"));
            await HomeAsync(c, home);
        }

        await UseVersionAsync(c, "9.0.10");
    }

    // ---------------------------------------------------------------- 두 번 누르기

    /// <summary>줄을 두 번 누르면 그 줄의 보기·편집이 열린다. 되돌리기·복원처럼 바꾸는 일은 열지 않는다.</summary>
    private static async Task RowsAsync(CheckContext c, Page? home)
    {
        c.Fake("node=pve1&storage=esxi&type=esxi&content=import", "storage");
        c.Fake("volid=esxi:ha-datacenter/ds1/web-01/web-01.vmx&content=import&format=vmx&size=34359738368", "volume");
        await c.Wait(c.Cluster.RefreshAsync(false));
        (string Name, Func<Task> Open, string Row, string ActionKey, string Shown)[] tables =
        [
            ("스냅숏", () => OpenAsync(c, 100, "snapshots"), "before-upgrade", "SnapshotDialog_EditNote", L.T("SnapshotDialog_EditNoteTitle", "before-upgrade")),
            ("게스트 백업", () => OpenAsync(c, 100, "backup"), "web-01 주간", "BackupList_ShowConfig", "creation-qemu"),
            ("저장소 백업", () => OpenStorageAsync(c, "local", "GuestTab_Backup"), "200 · dns", "BackupList_ShowConfig", "hostname: dns"),
            ("업데이트", () => OpenNodeAsync(c, "pve1", "NodeTab_Updates"), "qemu-server", "NodeApt_Changelog", "fix storage refresh"),
            ("디스크", () => OpenNodeAsync(c, "pve1", "NodeTab_Disks"), "/dev/sda", "NodeDisks_Smart", "Power_On_Hours"),
            ("복제", () => OpenNodeAsync(c, "pve1", "DcTab_Replication"), c.Desktop ? "100-0" : "100 web-01 → pve2", "Action_Edit", L.T("DcReplication_EditTitle", "100-0")),
            ("ACME 계정", () => OpenDatacenterAsync(c, "DcTab_Acme"), "default", "DcAcme_ViewAccount", "admin@example.com"),
            ("ESXi 게스트", () => OpenStorageAsync(c, "esxi", "StorageContent_ImportTab"), "web-01.vmx", "Import_Action", L.T("Import_TargetStorage"))
        ];
        foreach (var (name, open, row, actionKey, shown) in tables)
        {
            await open();
            c.WaitFor(() => HasRow(c, row));
            c.Pump(300);
            ClearRequests(c);
            OpenRow(c, row, actionKey);
            c.WaitFor(() => Shows(c, shown));
            c.Shot($"open-row-{actionKey}");
            c.Check($"줄 열기 — {name}", $"PC 는 두 번 눌러, 휴대폰은 시트에서 '{L.T(actionKey)}' 이(가) 열리고 서버에 쓰지 않음", $"{Shows(c, shown)} · 요청 {Requests(c).Count}건",
                Shows(c, shown) && Requests(c).Count == 0);
            Dialogs.CloseSheet();
            await HomeAsync(c, home);
        }
    }

    // ---------------------------------------------------------------- 간편 설정의 확인 창

    /// <summary>저장하기 전에 무엇이 어떤 값으로 바뀌는지 보인다 — 네트워크는 칸마다, 장치가 없던 게스트면 새 장치의 값 모두.</summary>
    private static async Task QuickAsync(CheckContext c, Page? home)
    {
        async Task Open(int vmid)
        {
            await OpenAsync(c, vmid, "hardware");
            Click(c, "GuestHardware_Quick");
            c.WaitFor(() => HasText(c, "GuestSettingsWindow_M02"));
            c.Pump(300);
        }

        string Lines()
        {
            Click(c, "AppSettingsWindow_12");
            c.WaitFor(() => Dialogs.Current is not null);
            c.Pump(200);
            return Dialogs.Current!.Message.Split("\n\n")[^1].Replace("\n", " / ");
        }

        await Open(200);
        Type(c, Field(c, "CreateGuestWindow_09"), "2048");
        Type(c, Field(c, "IP"), "192.168.1.20/24");
        var lines = Lines();
        c.Shot("quick-confirm-ct");
        Dialogs.Current!.CancelCommand.Execute(null);
        c.Pump(300);
        c.Check("간편 설정 — CT", "메모리와 주소", lines,
            lines == $"{L.T("CreateGuestWindow_09")}: 1024 → 2048 / IP: 192.168.10.53/24 → 192.168.1.20/24");
        await LeaveAsync(c, home);

        FakeConfig(c, 100, "net0=");
        await Open(100);
        Type(c, Field(c, "GuestSettingsWindow_21"), "30");
        lines = Lines();
        c.Shot("quick-confirm-new-nic");
        Dialogs.Current!.CancelCommand.Execute(null);
        c.Pump(300);
        c.Check("간편 설정 — 네트워크 장치가 없던 VM", "새로 생기는 장치의 값을 모두 보임", lines,
            lines == string.Join(" / ", $"{L.T("GuestSettingsWindow_17")}: vmbr0", $"{L.T("GuestSettingsWindow_18")}: {L.T("Choice_NicVirtio")}", $"{L.T("GuestSettingsWindow_21")}: 30"));
        await LeaveAsync(c, home);
        FakeConfig(c, 100, "net0=virtio=BC:24:11:AA:BB:CC,bridge=vmbr0,firewall=1,tag=10");

        await Open(100);
        Type(c, Field(c, "CreateGuestWindow_08"), "6");
        Type(c, Field(c, "GuestSettingsWindow_21"), "20");
        ClickAt(c, Visible<CheckBox>(c).Single());
        ClearRequests(c);
        lines = Lines();
        c.Shot("quick-confirm");
        Dialogs.Current!.CancelCommand.Execute(null);
        c.Pump(300);
        var cancelled = Requests(c).Count;
        Click(c, "AppSettingsWindow_12");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Pump(500);
        var sent = Text(Requests(c).Single());
        c.Check("간편 설정 — VM", "바뀐 칸만 전 값 → 새 값으로 묻고, 취소하면 보내지 않음", $"{lines} · 취소 {cancelled}건 · {sent}",
            lines == string.Join(" / ", $"{L.T("CreateGuestWindow_08")}: 4 → 6", $"{L.T("GuestSettingsWindow_21")}: 10 → 20", $"{L.T("FirewallWindow_01")}: {L.T("FormChange_Off")}") &&
            cancelled == 0 && sent.Contains("cores=6") && sent.Contains("tag=20") && !sent.Contains("memory="));
    }

    /// <summary>고친 것을 버리고 처음 화면으로.</summary>
    private static async Task LeaveAsync(CheckContext c, Page? home)
    {
        while (c.Nav.CurrentPage != home)
        {
            await BackAsync(c);
            if (Dialogs.Current is not null) Confirm(c);
        }
    }

    // ---------------------------------------------------------------- 방화벽 규칙 옮기기

    /// <summary>[자리 옮기기…] — 고른 자리로 한 번 묻고 한 번 보낸다. 제자리인 곳은 고를 수 없다.</summary>
    private static async Task MoveRuleAsync(CheckContext c, Page? home)
    {
        const string rules = "PUT /nodes/pve1/qemu/101/firewall/rules/";
        await OpenAsync(c, 101, "firewall");
        c.WaitFor(() => HasRow(c, "8006"));
        c.Pump(300);

        (List<string> Places, string Sent) Move(string row, Func<string, bool> place, string? shot = null)
        {
            SelectRow(c, row);
            Act(c, "Cm_RuleMove");
            c.WaitFor(() => Dialogs.Sheet is FormSheet);
            c.Pump(300);
            var combo = Combo(c, "Cm_RulePlace");
            var places = combo.Items.OfType<string>().ToList();
            if (shot is not null)
            {
                combo.IsDropDownOpen = true;
                c.Pump(300);
                c.Shot(shot);
                combo.IsDropDownOpen = false;
            }

            combo.SelectedIndex = places.FindIndex(p => place(p));
            c.Pump(200);
            return (places, Ask(c, () => Click(c, "Common_Ok")));
        }

        SelectRow(c, "멀티캐스트");
        Act(c, "Cm_RuleMove");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(300);
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("rule-move-empty");
        c.Check("규칙 자리 옮기기 — 고르지 않음", "보내지 않고 고르라고 함", $"{SheetError(c)} · 요청 {Requests(c).Count}건",
            SheetError(c) == L.T("FormDialog_RequiredPick", L.T("Cm_RulePlace")) && Requests(c).Count == 0);
        Dialogs.HandleBack();
        c.Pump(300);

        var (places, down) = Move("멀티캐스트", p => p.StartsWith(L.T("Cm_RuleBefore", 6, "")), "rule-move");
        c.WaitFor(() => HasText(c, "FwRule_Moved", 2, 5));
        c.Shot("rule-moved");
        var moved = Status(c);
        var (_, bottom) = Move("8006", p => p == L.T("Cm_RuleBottom"));
        var (first, up) = Move("데이터베이스", p => p == L.T("Cm_RuleTop"));
        c.Check("규칙 자리 옮기기", "제자리는 빼고 보이며, 여러 칸을 한 번 묻고 한 번에 — 맨 아래는 규칙 개수, 맨 위는 0",
            $"{string.Join(" | ", places)} · {down} · {moved} · {bottom} · {up}",
            places.Count == 6 && places[0] == L.T("Cm_RuleTop") && places[^1] == L.T("Cm_RuleBottom") && !places.Exists(p => p.StartsWith(L.T("Cm_RuleBefore", 2, "")) || p.StartsWith(L.T("Cm_RuleBefore", 3, ""))) &&
            down.Contains(L.T("Cm_RulePlace")) && down.Contains(rules + "2 moveto=6 digest=") && moved == L.T("FwRule_Moved", 2, 5) &&
            bottom.Contains(rules + "1 moveto=7 digest=") && up.Contains(rules + "3 moveto=0 digest=") &&
            new[] { down, bottom, up }.All(sent => sent.Split("PUT ").Length == 2));

        SelectRow(c, "DNS");
        Act(c, "Cm_RuleMove");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(300);
        Combo(c, "Cm_RulePlace").SelectedIndex = 0;
        c.Fake("stale=1");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetError(c).Length > 0);
        var refused = SheetError(c);
        c.Fake("stale=0");
        Dialogs.CloseSheet();
        c.WaitFor(() => HasText(c, "Digest_Changed"));
        c.Check("규칙 자리 옮기기 — 그사이 바뀜", "옮기지 않고 알린 뒤 다시 읽음", $"{refused} | {Status(c)}",
            refused == L.T("FormDialog_Outdated") && Status(c) == L.T("Digest_Changed"));
    }

    // ---------------------------------------------------------------- 숫자 칸

    /// <summary>디스크 크기와 MTU 는 숫자 자판으로 적고, 범위를 벗어나면 그 칸 아래에 알린다.</summary>
    private static async Task NumbersAsync(CheckContext c, Page? home)
    {
        await OpenAsync(c, 100, "hardware");
        Click(c, "GuestHardware_All");
        c.WaitFor(() => HasText(c, "Hw_Memory"));
        c.Pump(300);

        TextBox Add(string itemKey, string fieldKey)
        {
            ClickMenu(c, "Hw_AddMenu", itemKey);
            c.WaitFor(() => Dialogs.Sheet is FormSheet);
            c.Pump(300);
            if (FieldOrNull(c, fieldKey) is null) Click(c, "FormDialog_Advanced");
            return Field(c, fieldKey);
        }

        // 틀린 값 → 칸 아래의 글, 맞는 값 → 보낸 글
        (string Refused, string Sent) Send(string fieldKey, string wrong, string right, string? shot = null)
        {
            Type(c, Field(c, fieldKey), wrong);
            Click(c, "Common_Ok");
            c.Pump(200);
            if (shot is not null) c.Shot(shot);
            var refused = SheetError(c);
            Type(c, Field(c, fieldKey), right);
            return (refused, Ask(c, () => Click(c, "Common_Ok")));
        }

        var disk = TextInputOptions.GetContentType(Add("HwAdd_HardDisk", "HwEd_DiskSizeGib"));
        var (refused, sent) = Send("HwEd_DiskSizeGib", "0", "1.5x");
        c.Check("새 디스크 크기", "소수점 있는 숫자 자판, 0 은 막고 글자는 지움", $"{disk} · {refused} · {sent}",
            disk == TextInputContentType.Number && refused == L.T("FormDialog_NumberRange", 0.001, 131072) && sent.Contains("local-lvm:1.5"));

        var mtu = TextInputOptions.GetContentType(Add("HwAdd_Network", "HwEd_Mtu"));
        (refused, sent) = Send("HwEd_Mtu", "100", "9000", "number-mtu");
        c.Check("네트워크 장치 MTU", "숫자 자판, 100 은 막음", $"{mtu} · {refused} · {sent}",
            mtu == TextInputContentType.Digits && refused == L.T("HwEd_MtuRange") && sent.Contains("mtu=9000"));
        await HomeAsync(c, home);

        await OpenStorageAsync(c, "local-lvm", "StorageContent_Images");
        c.WaitFor(() => HasText(c, "AllocDisk_Action"));
        List<string> made = [];
        foreach (var size in new[] { "32", "0.5" })
        {
            Click(c, "AllocDisk_Action");
            c.WaitFor(() => Dialogs.Sheet is FormSheet);
            Type(c, Field(c, "Table_Guest"), "100");
            Type(c, Field(c, "AllocDisk_FileName"), "vm-100-disk-9");
            Type(c, Field(c, "HwEd_DiskSizeGib"), size);
            disk = TextInputOptions.GetContentType(Field(c, "HwEd_DiskSizeGib"));
            if (size == "0.5") c.Shot("number-alloc");
            made.Add(Ask(c, () => Click(c, "Common_Ok")));
        }

        c.Check("빈 디스크 만들기", "GiB 로 적고, 서버에는 정수에 단위를 붙여", $"{disk} · {string.Join(" | ", made)}",
            disk == TextInputContentType.Number && made[0].Contains("size=32G") && made[1].Contains("size=512M"));
    }
}
