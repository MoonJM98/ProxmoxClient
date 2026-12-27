using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     게스트 하드웨어·옵션·그래프 — 저장할 때 서버로 가는 내용까지 본다.
///     환경 변수 ONLY=agent 처럼 쉼표로 일부만 돌릴 수 있다.
/// </summary>
public static class HardwareChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Task>)[]
                 {
                     ("tabs", TabsAsync), ("rows", RowsAsync), ("brief", BriefAsync), ("refresh", RefreshAsync), ("agent", AgentAsync),
                     ("boot", BootOrderAsync), ("reassign", ReassignAsync), ("modes", ModesAsync), ("narrow", NarrowAsync),
                     ("formats", FormatsAsync), ("state", StateStorageAsync), ("ct-cores", CtCoresAsync), ("graphs", GraphsAsync),
                     ("addresses", AddressesAsync), ("tags", TagsAsync), ("cloudinit", CloudInitAsync), ("bridge", BridgeAsync),
                     ("fold", FoldAsync), ("snapshot", SnapshotAsync), ("network", CtNetworkAsync), ("monitor", MonitorAsync),
                     ("memory", MemoryAsync), ("hidden", HiddenAsync), ("machine", MachineAsync), ("keep", KeepUnknownAsync), ("iso", IsoDownAsync)
                 })
        {
            if (only is not null && !only.Contains(name)) continue;

            foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.Close();
            try
            {
                await check(c);
            }
            catch (Exception ex) // 한 묶음이 막혀도 나머지는 본다
            {
                c.Shot("stuck-" + name);
                Console.WriteLine(ex.StackTrace);
                c.Check(name, "끝까지 진행", $"{ex.GetType().Name}: {ex.Message}", false);
                AppServices.Dialogs.CloseSheets(); // 적던 창은 뒤로 가기에 물어 끝나지 않는다
                while (AppServices.Dialogs.HandleBack()) c.Pump(200);
            }

            await HomeAsync(c, home);
        }
    }

    // ---------------------------------------------------------------- 하위 탭

    private static async Task TabsAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "hardware");
        c.WaitFor(() => HasText(c, "Hw_Memory"));
        c.Shot("all-devices");
        c.Check("하드웨어를 열면", "디스크·CD 가 든 목록부터", $"{Rows(c).Count}줄",
            FindRow(c, L.T("Hw_Disk", "scsi0")) is not null && FindRow(c, L.T("Hw_Cdrom", "ide2")) is not null && !HasText(c, "GuestSettingsWindow_16"));
        c.Check("재부팅해야 적용되는 것", "목록 위에 띠로", Visible<NoticeBar>(c).First().Text ?? "",
            Visible<NoticeBar>(c).First().Text == L.T("Guest2_AfterReboot", $"{L.T("Hw_Memory")}, {L.T("Hw_Serial", "serial0")}"));
        Click(c, "GuestHardware_Quick");
        await BackAsync(c);

        await OpenAsync(c, 200, "hardware");
        c.WaitFor(() => HasText(c, "GuestSettingsWindow_M02"));
        c.Check("다른 게스트", "마지막에 고른 탭으로", "간편 설정", HasText(c, "GuestSettingsWindow_16"));
        Click(c, "GuestHardware_All");
        c.WaitFor(() => HasText(c, "Ct_RootDisk"));
        c.Shot("ct-all-devices");
    }

    // ---------------------------------------------------------------- 줄의 모양과 작업

    /// <summary>줄의 [MAC 주소 복사] — PC 는 오른쪽 메뉴, 휴대폰은 상세 시트에 있다.</summary>
    private static async Task CopyMacAsync(CheckContext c, string row, string mac)
    {
        var copied = string.Empty;
        if (c.Desktop) copied = await CopyFromMenuAsync(c, ShowRow(c, row), "Hw_CopyMac", "copy-mac");
        else
        {
            PickRow(c, row);
            c.Shot("copy-mac");
            Click(c, "Hw_CopyMac");
            copied = await ClipboardAsync(c);
        }

        c.Check("네트워크 장치", "줄에서 MAC 주소만 복사", $"{row}: {copied}", copied == mac);
    }

    private static async Task RowsAsync(CheckContext c)
    {
        await OpenHardwareAsync(c, 100);
        ShowRow(c, L.T("Hw_Memory"));
        var memory = Notes(c).FirstOrDefault();
        ShowRow(c, L.T("Hw_Serial", "serial0"));
        c.Check("대기 중인 값", "값 아래에 재시작 후의 값, 지워질 값은 취소선", $"{memory} / {string.Join(" / ", Struck(c))}",
            memory == L.T("Gs_AfterRestart", c.Desktop ? "2.00 GiB/8.00 GiB [shares=1000]" : "8 GiB · " + L.T("Hw_BriefMinimum", "2 GiB")) &&
            Struck(c).SequenceEqual(["socket"]) &&
            Notes(c).Contains(L.T("Gs_AfterRestart", L.T("Gs_Gone"))));
        await CopyMacAsync(c, L.T("Hw_Net", "net0"), "BC:24:11:AA:BB:CC");

        if (c.Desktop)
        {
            c.Window.Width = 900;
            c.Pump(300);
            const string disk = "local-lvm:vm-100-disk-1,efitype=4m,pre-enrolled-keys=1,size=528K";
            var value = (TextBlock)ShowRow(c, disk);
            c.Window.MouseMove(value.TranslatePoint(new Point(20, 5), c.Window)!.Value);
            c.Pump(100);
            c.Shot("narrow");
            c.Check("좁은 창의 긴 값", "말줄임하고 툴팁은 전체 값", $"{ToolTip.GetTip(value)}",
                value.TextLayout.TextLines.Any(line => line.HasCollapsed) && ToolTip.GetTip(value) as string == disk);
            c.Window.Width = 1280;
            c.Pump(300);
        }

        PickRow(c, L.T("Hw_Disk", "scsi0"));
        c.Shot("row-disk");
        ClearRequests(c);
        RunRow(c, "Hw_Detach");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("detach-confirm");
        Confirm(c);
        c.WaitFor(() => HasText(c, "DeviceTable_Detached", "OK"));
        c.Check("분리", "한 번 묻고, 켜진 VM 은 서버 작업으로", Text(Requests(c).Single()),
            Requests(c).Single() is var detach && detach["method"] == "POST" && detach["delete"] == "scsi0" && detach["background_delay"] == "5" &&
            detach["digest"] == "abc" && FindRow(c, "scsi0") is null && FindRow(c, L.T("Hw_Unused", "1")) is not null);

        PickRow(c, L.T("Hw_Unused", "0"));
        ClearRequests(c);
        RunRow(c, "Hw_Remove");
        WaitForm(c);
        c.Shot("destroy-unused");
        Type(c, Field(c, AskName("unused0")), "unused0");
        Submit(c);
        c.WaitFor(() => HasText(c, "Hw_Removed"));
        c.Check("미사용 디스크 지우기", "이름을 적어야 지움", Text(Requests(c).Single()),
            Requests(c).Single()["delete"] == "unused0" && FindRow(c, L.T("Hw_Unused", "0")) is null);
        FakeConfig(c, 100, "scsi0=local-lvm:vm-100-disk-0,discard=on,iothread=1,size=32G,ssd=1");
        FakeConfig(c, 100, "unused0=local-lvm:vm-100-disk-3");
        Tick(c); // 누르는 사이에 표가 다시 만들어지지 않게
        c.WaitFor(() => FindRow(c, L.T("Hw_Unused", "0")) is not null);

        PickRow(c, L.T("Hw_Memory"));
        c.Check("고른 줄의 대기 값", "서버의 글 그대로", "", Shows(c, L.T("Gs_AfterRestart", "2.00 GiB/8.00 GiB [shares=1000]")));
        ClearRequests(c);
        RunRow(c, "OptionsTab_Revert");
        Confirm(c);
        c.WaitFor(() => HasText(c, "OptionsTab_Reverted", L.T("Hw_Memory")));
        c.Check("되돌리기", "그 줄의 대기 값만", Text(Requests(c).Single()), Requests(c).Single()["revert"] == "memory");
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 휴대폰 목록의 줄인 글

    private static async Task BriefAsync(CheckContext c)
    {
        const string disk = "local-lvm:vm-100-disk-0,discard=on,iothread=1,size=32G,ssd=1";
        await OpenHardwareAsync(c, 100);
        c.Shot("brief-vm");
        var rows = Rows(c);
        if (c.Desktop)
        {
            c.Check("PC 의 표", "웹 UI 와 같은 차례와 글", $"{rows[0]["header"]} … {TextBlocks(c).Count(t => t.Text == disk)}",
                rows[0]["header"] == L.T("Hw_Arch") && TextBlocks(c).Any(t => t.Text == disk));
            await BackAsync(c);
            return;
        }

        c.Check("휴대폰 목록의 차례", "메모리부터, 아키텍처는 맨 뒤", $"{rows[0]["header"]} … {rows[^1]["header"]}",
            rows[0]["header"] == L.T("Hw_Memory") && rows[^1]["header"] == L.T("Hw_Arch"));
        c.Check("그림", "메모리·프로세서·BIOS 가 서로 다름", $"{rows[0].Source["_icon"]} {rows[1].Source["_icon"]} {rows[2].Source["_icon"]}",
            rows.Take(3).Select(row => row.Source["_icon"]).Distinct().Count() == 3);

        foreach (var (header, brief) in new[]
                 {
                     (L.T("Hw_Processors"), L.T("Hw_BriefProcessors", 4, 1)), (L.T("Hw_Disk", "scsi0"), "32 GiB · local-lvm"),
                     (L.T("Hw_Cdrom", "ide2"), "debian-12.12.0-amd64-netinst.iso"), (L.T("Hw_Net", "net0"), "vmbr0 · VLAN 10 · BC:24:11:AA:BB:CC"),
                     (L.T("Hw_Unused", "0"), "local-lvm:vm-100-disk-3")
                 })
            c.Check(header, brief, BriefOf(c, header), BriefOf(c, header) == brief);

        PickRow(c, L.T("Hw_Disk", "scsi0"));
        c.Shot("brief-sheet");
        c.Check("상세 시트", "서버의 글 그대로", string.Join(" / ", TextBlocks(c).Select(t => t.Text)), Shows(c, disk));
        CloseSheet(c);
        await BackAsync(c);

        await OpenHardwareAsync(c, 200);
        c.Shot("brief-ct");
        c.Check("CT 의 마운트", "크기 · 저장소 · 경로", BriefOf(c, "(mp0)"), BriefOf(c, "(mp0)") == "8 GiB · nas · /mnt/data");
        await BackAsync(c);
    }

    /// <summary>카드의 제목 아래 요약.</summary>
    private static string BriefOf(CheckContext c, string header)
    {
        var title = ShowRow(c, header);
        return TextBlocks(c).First(t => t.DataContext == title.DataContext && t != title).Text!;
    }

    // ---------------------------------------------------------------- 다른 곳에서 바뀐 것

    private static async Task RefreshAsync(CheckContext c)
    {
        // 창 뒤에 있는 표도 본다
        string Bios() => c.Nav.CurrentPage!.GetVisualDescendants().SelectMany(v => v switch
        {
            DataGrid grid => grid.ItemsSource.OfType<TableRow>(),
            ListBox { ItemsSource: { } rows } => rows.OfType<TableRow>(),
            _ => []
        }).First(row => row["header"] == "BIOS")["value"];

        await OpenHardwareAsync(c, 100);
        if (c.Desktop) PickRow(c, L.T("Hw_Disk", "scsi0"));
        FakeConfig(c, 100, "bios=ovmf");
        Tick(c);
        c.Check("전체 장치", "다른 곳에서 바꾼 값이 보이고 고른 줄은 그대로", $"{(Visible<DataGrid>(c).FirstOrDefault()?.SelectedItem as TableRow)?["header"]}",
            TextBlocks(c).Any(t => t.Text?.Contains("OVMF") == true) &&
            (!c.Desktop || (Visible<DataGrid>(c).First().SelectedItem as TableRow)?["header"] == L.T("Hw_Disk", "scsi0")));

        var before = Rows(c);
        Tick(c);
        c.Check("바뀐 것이 없으면", "줄을 다시 만들지 않음", $"{Rows(c).Count}줄", Rows(c).SequenceEqual(before));

        PickRow(c, L.T("Hw_Memory"));
        RunRow(c, "Action_Edit");
        WaitForm(c);
        FakeConfig(c, 100, "bios=seabios");
        Tick(c);
        c.Check("창이 떠 있는 동안", "다시 읽지 않음", Bios(), Bios().Contains("OVMF"));
        CloseSheet(c);
        Tick(c);
        c.Check("창을 닫은 뒤", "몇 초 안에 저절로", Bios(), Bios() == "SeaBIOS");

        Click(c, "GuestHardware_Quick");
        c.WaitFor(() => HasText(c, "GuestSettingsWindow_M02"));
        var cores = Field(c, "CreateGuestWindow_08");
        FakeConfig(c, 100, "cores=5");
        Tick(c);
        c.Check("간편 설정", "고치지 않으면 다른 곳에서 바꾼 값으로", $"{cores.Text}", cores.Text == "5");
        Type(c, cores, "7");
        FakeConfig(c, 100, "cores=4");
        Tick(c);
        c.Check("고치는 중이면", "적은 것을 지우지 않음", $"{cores.Text}", cores.Text == "7");
        await BackAsync(c);

        await OpenAsync(c, 100, "options");
        c.WaitFor(() => Rows(c).Count > 0);
        FakeConfig(c, 100, "onboot=1");
        c.Fake("vmid=100&acpi=0&onboot=-", "pending");
        Tick(c);
        ShowRow(c, L.T("GuestOptions_Acpi"));
        c.Shot("options");
        c.Check("옵션", "재시작 후의 값이 값 아래에, 지워질 값은 취소선", $"{string.Join(" / ", Notes(c))} · {string.Join(" / ", Struck(c))}",
            Notes(c).Contains(L.T("Gs_AfterRestart", L.T("GuestOptions_No"))) &&
            Notes(c).Contains(L.T("Gs_AfterRestart", L.T("Gs_DefaultOf", L.T("GuestOptions_No")))) && Struck(c).SequenceEqual([L.T("GuestOptions_Yes")]));
        await BackAsync(c);

        await OpenAsync(c, 100, "snapshots");
        c.WaitFor(() => Rows(c).Count > 0);
        c.Fake("vmid=100&name=elsewhere", "snapshot");
        Tick(c);
        c.Check("스냅숏", "다른 곳에서 만든 것이 저절로 보임", $"{Rows(c).Count}줄", FindRow(c, "elsewhere") is not null);
        await BackAsync(c);

        var home = c.Nav.CurrentPage;
        await OpenDatacenterAsync(c, "GuestTab_Options");
        c.WaitFor(() => Rows(c).Count > 0);
        c.Fake("tag_ordering=alphabetical");
        Tick(c);
        c.Check("데이터센터 옵션", "다른 곳에서 바꾼 것이 저절로 보임", "", FindRow(c, $"{L.T("DcOpt_TagOrdering")}: {L.T("DcOpt_OrderAlpha")}") is not null);
        c.Fake("tag_ordering=config");
        await HomeAsync(c, home);

        // 재부팅하면 저절로
        await OpenHardwareAsync(c, 100);
        Click(c, "Guest2_RebootNow");
        Confirm(c);
        c.WaitFor(() => Notes(c).Count == 0 && !Visible<NoticeBar>(c).Any());
        c.Shot("rebooted");
        c.Check("재부팅이 끝나면", "적용된 값으로 바뀌고 띠가 사라짐", $"{Rows(c).Count}줄",
            Notes(c).Count == 0 && !Visible<NoticeBar>(c).Any() && FindRow(c, L.T("Hw_Serial", "serial0")) is null);
    }

    /// <summary>저절로 하는 새로 고침의 차례가 오게 — 검사에서는 타이머가 울리지 않아, 앱으로 돌아왔을 때처럼 부른다.</summary>
    internal static void Tick(CheckContext c)
    {
        var setForeground = typeof(AppLifecycle).GetMethod("SetForeground", BindingFlags.NonPublic | BindingFlags.Static)!;
        setForeground.Invoke(null, [false]);
        setForeground.Invoke(null, [true]);
        c.Pump(1000);
    }

    private static readonly IBrush Yellow = (IBrush)Application.Current!.FindResource("BrushWarn")!;

    /// <summary>값 아래의 노란 글.</summary>
    internal static List<string> Notes(CheckContext c) => [.. TextBlocks(c).Where(t => t.Foreground == Yellow).Select(t => t.Text!)];

    private static List<string> Struck(CheckContext c) =>
        [.. TextBlocks(c).Where(t => t.TextDecorations == TextDecorations.Strikethrough).Select(t => t.Text!)];

    // ---------------------------------------------------------------- 사용량 그래프

    private static async Task GraphsAsync(CheckContext c)
    {
        string[] four = [Graph("CPU", "CPU"), Graph(L.T("MainWindow_19"), "Gs_GraphUsed", "Gs_GraphTotal"),
            Graph(L.T("Graph_Network"), "Gs_GraphReceived", "Gs_GraphSent"), Graph(L.T("Graph_DiskIo"), "Gs_GraphRead", "Gs_GraphWritten")];
        if (c.Main is { } main)
        {
            main.SelectedGuest = main.Guests.First(g => g.VmId == 100);
            c.WaitFor(() => Graphs(c).Count == 4);
            c.Pump(300);
            c.Shot("graphs-main");
            c.Check("PC 상세", "네 장이 한 줄에, 방향마다 선 하나", string.Join(" ", Drawn(c)), Drawn(c).SequenceEqual(four) && Tops(c) == 1);

            var first = Graphs(c)[0];
            c.Window.MouseMove(first.TranslatePoint(new Point(first.Bounds.Width * 0.6, first.Bounds.Height / 2), c.Window)!.Value);
            c.Pump(200);
            c.Shot("graphs-hover");
            c.Check("한 장을 가리키면", "나머지도 같은 때의 값", string.Join(" ", Graphs(c).Select(g => g.Hover)),
                Graphs(c).All(g => g.Hover == first.Hover && g.Hover is not null));

            c.Window.Width = 900;
            c.Pump(500);
            c.Shot("graphs-main-narrow");
            c.Check("좁은 창", "두 장씩 두고 굴려서 봄", $"{Tops(c)}줄", Tops(c) == 2);
            c.Window.Width = 1280;

            main.SelectedGuest = main.Guests.First(g => g.VmId == 102);
            c.Pump(1000);
            c.Check("꺼져 있던 게스트", "그릴 값이 없으면 그래프도 없음", $"{Graphs(c).Count}장", Graphs(c).Count == 0);

            main.NavIndex = 1;
            c.WaitFor(() => Graphs(c).Count == 3);
            c.Pump(300);
            c.Shot("graphs-node");
            c.Check("노드", "디스크 IO 는 서버가 주지 않아 숨김", string.Join(" ", Drawn(c)), Drawn(c).SequenceEqual(four[..3]));
            main.NavIndex = 0;
            main.SelectedGuest = null;
        }

        if (c.Desktop) await OpenAsync(c, 100, "summary");
        else await c.Wait(AppServices.Navigator.PushViewAsync("그래프", FeatureRegistry.GuestFeatures.First(f => f.Id == "summary").Create(c.Session, Guest(c, 100))));
        c.WaitFor(() => Graphs(c).Count == 4);
        var hour = Graphs(c)[0].Timestamps![0];
        Graphs(c)[^1].BringIntoView();
        c.Pump(300);
        c.Shot("graphs");
        Click(c, "MainWindow_25");
        c.WaitFor(() => Graphs(c) is [var first, ..] && first.Timestamps![0] != hour);
        c.Shot("graphs-day");
        c.Check(c.Desktop ? "관리 창 요약" : "휴대폰", "기간 하나로 네 장이 함께 바뀜", string.Join(" ", Drawn(c)),
            Drawn(c).SequenceEqual(four) && Graphs(c).All(g => g.Timestamps![0] < hour) && Tops(c) == (c.Desktop ? 2 : 4));
        await BackAsync(c);

        string Graph(string title, params string[] lineKeys) => $"{title}[{string.Join("·", lineKeys.Select(key => key == "CPU" ? key : L.T(key)))}]";
    }

    private static List<GraphLine> Graphs(CheckContext c) => [.. Visible<GraphLine>(c)];

    /// <summary>그려진 그래프와 그 선 — 값이 있는 것만.</summary>
    private static List<string> Drawn(CheckContext c) =>
        [.. Graphs(c).Select(g => $"{g.Title}[{string.Join("·", g.Series!.Where(s => s.HasData).Select(s => s.Name))}]")];

    /// <summary>그래프가 몇 줄로 놓였는지.</summary>
    private static int Tops(CheckContext c) => Graphs(c).Select(g => g.Bounds.Top).Distinct().Count();

    // ---------------------------------------------------------------- IP 주소

    private static async Task AddressesAsync(CheckContext c)
    {
        if (!c.Desktop)
        {
            await PhoneAddressesAsync(c);
            return;
        }

        if (c.Main is { } main)
        {
            foreach (var (mode, text, hint) in new[] { ("silent", "Gs_AgentSilent", "Gs_AgentSilentHint"), ("denied", "Gs_NetworkRefused", "") })
            {
                c.Fake("guest_agent=" + mode);
                main.SelectedGuest = null;
                main.SelectedGuest = main.Guests.First(g => g.VmId == 100);
                c.WaitFor(() => HasText(c, text));
                c.Check($"PC 상세 — {mode}", "주소 자리에 까닭, 풍선 도움말에 할 일", $"{main.GuestAddressText} / {main.GuestAddressHint}",
                    HasText(c, text) && (hint == "" ? main.GuestAddressHint!.Contains("VM.GuestAgent.Audit") : main.GuestAddressHint == L.T(hint)));
            }

            c.Shot("address-main");
            c.Fake("guest_agent=many");
            main.SelectedGuest = null;
            main.SelectedGuest = main.Guests.First(g => g.VmId == 100);
            c.WaitFor(() => HasText(c, "Phone_MoreCount", 1));
            c.Pump(300);
            c.Shot("address-main-many");
            var copied = new List<string?>();
            foreach (var copy in Visible<Button>(c).Where(b => b.DataContext is string && b.Classes.Contains("copy")).ToList())
            {
                ClickAt(c, copy);
                copied.Add(await ClipboardAsync(c));
            }

            ClickAt(c, Visible<Button>(c).First(b => b.Content as string == L.T("Phone_MoreCount", 1)));
            c.WaitFor(() => Rows(c).Count == 3);
            c.Check("PC 상세 — 주소가 여럿", "두 개까지 하나씩 복사하고 나머지는 네트워크 카드 표에서", $"{string.Join(" · ", copied)} · 카드 {Rows(c).Count}개",
                copied.SequenceEqual(["192.168.10.21", "172.17.0.1"]));
            CloseSheet(c);
            main.SelectedGuest = null;
        }

        c.Fake("guest_agent=many");
        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => HasText(c, "Phone_MoreCount", 1));
        c.Shot("address-summary");
        c.Check("요약", "두 개까지 보이고 나머지는 눌러서", string.Join(" · ", TextBlocks(c).Select(t => t.Text).Where(t => t is "192.168.10.21" or "172.17.0.1" or "2001:db8::21")),
            HasText(c, "Phone_MoreCount", 1) && !TextBlocks(c).Any(t => t.Text == "2001:db8::21"));
        ClickAt(c, Visible<Button>(c).First(b => b.Content as string == L.T("Phone_MoreCount", 1)));
        c.WaitFor(() => Rows(c).Count == 3);
        c.Shot("address-cards");
        c.Check("네트워크 카드", "카드마다 MAC 과 주소", FindRow(c, "eth0")?.ToString() ?? "",
            FindRow(c, "eth0")?.ToString() is { } card && card.Contains("BC:24:11:AA:BB:CC") && card.Contains("192.168.10.21/24") && card.Contains("fe80::1/64, 2001:db8::21/64"));
        var addresses = TextBlocks(c).First(t => t.Text == "fe80::1/64, 2001:db8::21/64");
        var value = await CopyFromMenuAsync(c, addresses, "Tables_CopyValue");
        var line = await CopyFromMenuAsync(c, addresses, "Tables_CopyRow");
        c.Check("여러 주소의 [값 복사]", "주소마다 한 줄, [줄 복사]는 한 줄 그대로", $"{value?.Replace("\n", "⏎")} · {line?.Replace('\t', '|').Replace("\n", "⏎")}",
            value == "fe80::1/64\n2001:db8::21/64" && line?.EndsWith("\tfe80::1/64, 2001:db8::21/64") == true);
        CloseSheet(c);
        await BackAsync(c);

        c.Fake("guest_agent=silent");
        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => HasText(c, "Gs_AgentSilentHint"));
        c.Shot("address-silent");
        c.Check("답하지 않는 에이전트", "설치하라는 안내", "요약", HasText(c, "Gs_AgentSilentHint") && !HasText(c, "Gs_TurnAgentOn"));
        await BackAsync(c);

        c.Fake("guest_agent=0");
        FakeConfig(c, 100, "agent=0");
        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => HasText(c, "Gs_AgentOffHint"));
        c.Shot("address-off");
        c.Check("꺼진 에이전트", "그 자리에서 켤 수 있음", "요약", HasText(c, "Gs_AgentOffHint") && HasText(c, "Gs_TurnAgentOn"));
        ClearRequests(c);
        Click(c, "Gs_TurnAgentOn");
        WaitForm(c);
        ClickAt(c, CheckBoxOf(c, "Agent_Enabled"));
        SaveSheet(c);
        c.Check("에이전트 켜기", "옵션의 창으로 켬", Text(Requests(c).Single()), Requests(c).Single()["agent"] == "1");
        await BackAsync(c);

        await OpenAsync(c, 200, "summary");
        c.WaitFor(() => HasText(c, "Gs_NetworkDetails"));
        c.Shot("address-ct");
        c.Check("CT", "서버가 아는 주소", "요약", TextBlocks(c).Any(t => t.Text == "192.168.10.53"));
        await BackAsync(c);

        await OpenAsync(c, 102, "summary");
        c.Check("꺼진 게스트", "실행 중일 때 보인다고 알림", "요약", HasText(c, "Guest_AddressesStopped"));
        await BackAsync(c);
    }

    private static async Task PhoneAddressesAsync(CheckContext c)
    {
        foreach (var (mode, agent, hint) in new[] { ("silent", "1", "Gs_AgentSilentHint"), ("off", "0", "Gs_AgentOffHint"), ("many", "1", "") })
        {
            c.Fake("guest_agent=" + mode);
            FakeConfig(c, 100, "agent=" + agent);
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
            c.WaitFor(() => hint == "" ? TextBlocks(c).Any(t => t.Text == "192.168.10.21") : HasText(c, hint));
            c.Shot("address-" + mode);
            c.Check($"휴대폰 — {mode}", hint == "" ? "주소와 더 보기" : "까닭과 할 일", "첫 카드",
                hint == "" ? HasText(c, "Phone_MoreCount", 1) : HasText(c, hint));
            await BackAsync(c);
        }

        await OpenAsync(c, 100, "summary");
        c.WaitFor(() => HasText(c, "Phone_MoreCount", 1));
        c.Shot("address-summary");
        ClickAt(c, Visible<Button>(c).First(b => b.Content as string == L.T("Phone_MoreCount", 1)));
        c.WaitFor(() => Rows(c).Count == 3);
        c.Shot("address-cards");
        c.Check("휴대폰 — 네트워크 카드", "카드마다 MAC 과 주소", FindRow(c, "eth0")?.ToString() ?? "", FindRow(c, "eth0")?.ToString().Contains("BC:24:11:AA:BB:CC") == true);
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 태그

    private static async Task TagsAsync(CheckContext c)
    {
        c.Fake("tag_ordering=config");
        if (c.Desktop)
        {
            await OpenAsync(c, 100, "summary");
        }
        else
        {
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
            c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "prod"));
            c.Shot("tags-detail");
        }

        Click(c, "Guest2_TagsEdit");
        WaitForm(c);
        MoveUp(c, "prod");
        ClickAt(c, CheckBoxOf(c, "ops"));
        c.Shot("tags-order");
        ClearRequests(c);
        SaveSheet(c);
        c.Check("태그 순서", "위로 올린 것이 앞에", Text(Requests(c).Single()), Requests(c).Single()["tags"] == "prod;web;ops");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "ops"));
        c.Shot("tags-saved");
        c.Check("저장한 태그", "그 자리에서 바로 보임", "ops", TextBlocks(c).Any(t => t.Text == "ops"));

        c.Fake("tag_ordering=alphabetical");
        Click(c, "Guest2_TagsEdit");
        WaitForm(c);
        c.Shot("tags-sorted");
        c.Check("가나다순 데이터센터", "순서를 바꾸는 단추가 없음", "태그 창", !Visible<Button>(c).Any(b => ToolTip.GetTip(b) as string == L.T("BootOrder_Up")));
        CloseSheet(c);

        FakeConfig(c, 100, "tags=web_server;prod");
        var names = new List<string>();
        foreach (var ordering in new[] { "config", "alphabetical" })
        {
            c.Fake("tag_ordering=" + ordering);
            Click(c, "Guest2_TagsEdit");
            WaitForm(c);
            c.Shot("tags-underscore-" + ordering);
            names.Add(string.Join(" ", Visible<CheckBox>(c).Select(MainChecks.Shown)));
            CloseSheet(c);
        }

        c.Check("밑줄이 든 태그", "순서를 정하는 창에서도, 고르기만 하는 창에서도 그대로 보임", string.Join(" | ", names), names.All(text => text.Contains("web_server")));
        await BackAsync(c);
        FakeConfig(c, 100, "tags=web;prod");

        await c.Wait(FeatureRegistry.ClusterFeatures.First(f => f.Id == "create-ct").Run(c.Session));
        c.WaitFor(() => Visible<TextBox>(c).Any());
        ShowAdvanced(c);
        ClickAt(c, CheckBoxOf(c, "dev"));
        Type(c, Field(c, "Guest2_TagsNew"), "new1, bad!");
        Field(c, "Wz_Hostname").Focus();
        c.Pump(200);
        CheckBoxOf(c, "dev").BringIntoView();
        c.Pump(200);
        c.Shot("tags-wizard");
        c.Check("마법사", "있는 태그는 고르고 없는 태그는 적음", string.Join(" / ", SheetErrors(c)), SheetErrors(c).Contains(L.T("Guest2_TagInvalid", "bad!")));
        Click(c, "FormDialog_Advanced");
        c.Pump(300);
        Click(c, "Wizard_Next");
        c.Pump(300);
        c.Shot("tags-hidden-problem");
        c.Check("숨은 고급 칸이 틀림", "고급을 켜고 칸 아래에 알림", string.Join(" / ", SheetErrors(c)),
            CheckBoxOf(c, "FormDialog_Advanced").IsChecked == true && SheetErrors(c).Contains(L.T("Guest2_TagInvalid", "bad!")));
        await LeaveWizardAsync(c);
    }

    // ---------------------------------------------------------------- Cloud-Init

    private static async Task CloudInitAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "cloudinit");
        c.WaitFor(() => HasText(c, "CloudInit_NoDrive"));
        c.Shot("cloudinit-no-drive");
        c.Check("드라이브가 없는 VM", "목록 대신 안내와 추가 단추", "Cloud-Init", HasText(c, "CloudInit_NoDrive") && Rows(c).Count == 0 && !HasText(c, "OptionsTab_Hint"));
        ClearRequests(c);
        Click(c, "Gs_AddCloudInitDrive");
        WaitForm(c);
        c.Shot("cloudinit-add");
        SaveSheet(c);
        c.WaitFor(() => Rows(c).Count > 0);
        c.Shot("cloudinit-list");
        c.Check("드라이브를 추가하면", "그 자리에서 항목 목록이 나옴", Text(Requests(c).Single()), FindRow(c, L.T("CloudInit_User")) is not null
            && Requests(c).Single().Values.Any(v => v.Contains(":cloudinit")) && !HasText(c, "CloudInit_NoDrive"));

        FakeConfig(c, 100, "ipconfig0=ip=dhcp");
        Tick(c);
        c.WaitFor(() => FindRow(c, "(net0)")!.ToString().Contains("dhcp"));
        OpenRow(c, "(net0)");
        WaitForm(c);
        c.Check("IP 설정이 DHCP", "IPv4 주소와 게이트웨이 칸이 없음", IpShown(c), IpShown(c) == $"{L.T("IpConfig_V6Cidr")} {L.T("IpConfig_V6Gateway")}");
        Combo(c, "IpConfig_V4Mode").SelectedIndex = 0;
        c.Pump(200);
        Type(c, Field(c, "IpConfig_V4Cidr"), "192.168.0.10");
        Type(c, Field(c, "IpConfig_V6Cidr"), "192.168.0.10/24");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Shot("cloudinit-ip-errors");
        c.Check("형식이 틀린 주소", "칸마다 예를 보이고 보내지 않음", string.Join(" | ", SheetErrors(c)), Requests(c).Count == 0
            && SheetErrors(c).SequenceEqual([L.T("Guest2_BadCidr", "192.168.1.10/24"), L.T("Guest2_BadCidr", "2001:db8::10/64")]));
        Type(c, Field(c, "IpConfig_V4Cidr"), " ");
        Type(c, Field(c, "IpConfig_V6Cidr"), " ");
        Type(c, Field(c, "IpConfig_V4Gateway"), "192.168.0.1");
        Click(c, "Common_Ok");
        c.Check("게이트웨이만 적음", "주소도 적으라고 알림", SheetError(c), SheetError(c) == L.T("Gs_GatewayNeedsIp") && Requests(c).Count == 0);
        Type(c, Field(c, "IpConfig_V4Cidr"), "192.168.0.10/24");
        c.Shot("cloudinit-ip");
        SaveSheet(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("맞는 주소", "그대로 보냄", Text(Requests(c).Single()), Requests(c).Single()["ipconfig0"] == "ip=192.168.0.10/24,gw=192.168.0.1");
        NodeChecks.TableAction(c, "CloudInit_ShowPending");
        c.WaitFor(() => HasText(c, "CloudInit_PendingHint"));
        c.Shot("cloudinit-pending");
        c.Check("대기 값 안내", "화면의 단추 이름을 가리킴", L.T("CloudInit_PendingHint"),
            HasText(c, "CloudInit_PendingHint") && L.T("CloudInit_PendingHint").Contains($"'{L.T("CloudInit_Regenerate")}'"));
    }

    private static string IpShown(CheckContext c) =>
        Shown(c, "IpConfig_V4Cidr", "IpConfig_V4Gateway", "IpConfig_V6Cidr", "IpConfig_V6Gateway");

    // ---------------------------------------------------------------- CT 네트워크·DNS

    private static async Task CtNetworkAsync(CheckContext c)
    {
        FakeConfig(c, 200, "net0=name=eth0,bridge=vmbr0,hwaddr=BC:24:11:12:34:56,ip=dhcp,ip6=auto,tag=20");
        await OpenAsync(c, 200, "network");
        c.WaitFor(() => FindRow(c, "net0") is not null);
        c.Shot("network");
        c.Check("켜진 CT", "받은 주소와 받은 방법, 링크 로컬은 뺌", FindRow(c, "net0")!["address"],
            FindRow(c, "net0")!["address"] == "192.168.10.53/24 (DHCP), 2001:db8::53/64 (SLAAC)");
        await CopyMacAsync(c, "net0", "BC:24:11:12:34:56");

        OpenRow(c, "net0");
        WaitForm(c);
        c.Shot("network-dhcp");
        c.Check("DHCP·SLAAC", "주소와 게이트웨이 칸이 없음", IpShown(c), IpShown(c).Length == 0);
        Combo(c, "IpConfig_V4Mode").SelectedIndex = 0;
        c.Pump(200);
        Type(c, Field(c, "GuestSettingsWindow_19"), "BC:24");
        Type(c, Field(c, "GuestSettingsWindow_21"), "5000");
        Type(c, Field(c, "IpConfig_V4Cidr"), "192.168.10.60");
        Type(c, Field(c, "IpConfig_V4Gateway"), "192.168");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Shot("network-errors");
        c.Check("틀린 값", "칸마다 알리고 보내지 않음", string.Join(" | ", SheetErrors(c)), SheetErrors(c).Count == 4 && Requests(c).Count == 0);
        Type(c, Field(c, "GuestSettingsWindow_19"), "BC:24:11:12:34:56");
        Type(c, Field(c, "GuestSettingsWindow_21"), "30");
        Type(c, Field(c, "IpConfig_V4Cidr"), "192.168.10.60/24");
        Type(c, Field(c, "IpConfig_V4Gateway"), "192.168.10.1");
        SaveSheet(c);
        c.WaitFor(() => FindRow(c, "net0")?["address"].Contains(".60/24") == true);
        c.Shot("network-static");
        c.Check("고정 주소로", "적은 대로 보냄", Text(Requests(c).Single()),
            Requests(c).Single()["net0"] == "name=eth0,hwaddr=BC:24:11:12:34:56,bridge=vmbr0,tag=30,ip=192.168.10.60/24,gw=192.168.10.1,ip6=auto");
        c.Check("아직 전 주소를 쓰는 동안", "설정과 지금 주소를 함께", FindRow(c, "net0")!["address"],
            FindRow(c, "net0")!["address"].StartsWith(L.T("Gs_AddressNow", "192.168.10.60/24", "192.168.10.53/24")));
        await BackAsync(c);

        c.Fake("vmid=201&node=pve2&type=lxc&name=files", "add-guest");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenAsync(c, 201, "network");
        c.WaitFor(() => FindRow(c, "net0") is not null);
        c.Shot("network-stopped");
        c.Check("꺼진 CT", "설정한 방법만", FindRow(c, "net0")!["address"], FindRow(c, "net0")!["address"] == "IPv4 DHCP");
        await BackAsync(c);

        await OpenAsync(c, 200, "dns");
        OpenRow(c, L.T("GuestSettingsWindow_23"));
        WaitForm(c);
        Type(c, Field(c, "GuestSettingsWindow_25"), "my_corp.local");
        Type(c, Field(c, "GuestSettingsWindow_23"), "1.1.1.1 abc");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Shot("dns-errors");
        c.Check("CT DNS", "틀린 도메인과 서버를 짚어 알림", string.Join(" | ", SheetErrors(c)),
            SheetErrors(c).SequenceEqual([L.T("Guest2_BadDomain", "my_corp.local"), L.T("Guest2_BadDns", "abc")]) && Requests(c).Count == 0);
        CloseSheet(c);
        OpenRow(c, L.T("MainWindow_40"));
        WaitForm(c);
        Type(c, Field(c, "MainWindow_40"), "my_host");
        Click(c, "Common_Ok");
        c.Check("CT 호스트 이름", "쓸 수 없는 글자를 알림", SheetError(c), SheetError(c) == L.T("Guest2_BadName") && Requests(c).Count == 0);
        CloseSheet(c);
        await BackAsync(c);

        await OpenHardwareAsync(c, 100);
        OpenRow(c, L.T("Hw_Net", "net0"));
        WaitForm(c);
        ShowAdvanced(c);
        var virtio = Shown(c, "HwEd_Mtu", "HwEd_Multiqueue");
        Combo(c, "GuestSettingsWindow_18").SelectedIndex = 0;
        c.Pump(200);
        c.Shot("network-vm");
        c.Check("VM 네트워크의 MTU", "VirtIO 일 때만", $"{virtio} → {Shown(c, "HwEd_Mtu", "HwEd_Multiqueue")}",
            virtio.Contains(L.T("HwEd_Mtu")) && Shown(c, "HwEd_Mtu", "HwEd_Multiqueue") == L.T("HwEd_Multiqueue"));
        ClickAt(c, CheckBoxOf(c, "FormDialog_Advanced"));
        CloseSheet(c);
        await BackAsync(c);
    }

    // ---------------------------------------------------------------- 고르거나 적는 칸, 브리지

    private static async Task BridgeAsync(CheckContext c)
    {
        await OpenQuickAsync(c, 101);
        const string bridgeKey = "GuestSettingsWindow_17";
        c.WaitFor(() => AllOf(c, bridgeKey).Count > 0);
        var bridge = Field(c, bridgeKey);
        bridge.BringIntoView();
        c.Pump(200);
        c.Shot("bridge");
        c.Check("브리지 칸", "다른 칸과 같은 바탕", $"{bridge.Background} {bridge.Text}",
            Equals(bridge.Background, Combo(c, "GuestSettingsWindow_18").Background) && bridge.Text == "vmbr0");
        var labels = Unfold(c, bridgeKey);
        c.Shot("bridge-list");
        c.Check("브리지 목록", "꺼져 있는지와 메모 첫 줄", string.Join(" / ", labels),
            labels.SequenceEqual(["vmbr0 · 관리망", $"vmbr1 · {L.T("Tables_State_inactive")}", "vmbr2 · 저장소망 — IPv6 만"]));
        ClickAt(c, Offered(c)[1]);
        c.Check("고르면", "이름만 적힘", bridge.Text ?? "", bridge.Text == "vmbr1" && Offered(c).Count == 0);
        Type(c, bridge, "vmbr77");
        c.Shot("bridge-typed");
        ClearRequests(c);
        Click(c, "AppSettingsWindow_12");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("목록에 없는 브리지", "적은 대로 보냄", Text(Requests(c).Single()), Requests(c).Single()["net0"].Contains("bridge=vmbr77"));
        await BackAsync(c);

        await OpenHardwareAsync(c, 100);
        OpenRow(c, L.T("Hw_Net", "net0"));
        WaitForm(c);
        Combo(c, "GuestSettingsWindow_17").SelectedIndex = 1;
        c.Pump(200);
        c.Shot("bridge-form");
        ClearRequests(c);
        SaveSheet(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("네트워크 창의 브리지", "이름만 보냄", Text(Requests(c).Single()), Requests(c).Single()["net0"].Contains("bridge=vmbr1,"));

        // 서버에서 찾아보는 칸 — 펼칠 때 찾는다
        OpenRow(c, L.T("Hw_Pci", "hostpci0"));
        WaitForm(c);
        var types = Unfold(c, "HwEd_Mdev");
        c.Shot("suggest-list");
        c.Check("찾아보는 칸", "펼치면 찾아서 설명과 함께 보임", types[0], types.Count == 2 && types[0] == $"nvidia-63   {L.T("Gs_MdevFree", 2)} · GRID GP107-1Q");
        ClickAt(c, Offered(c)[1]);
        c.Shot("suggest-picked");
        c.Check("고르면", "값만 적힘", $"{Field(c, "HwEd_Mdev").Text}", Field(c, "HwEd_Mdev").Text == "nvidia-64" && Offered(c).Count == 0);
        CloseSheet(c);
        await BackAsync(c);

        // 이 앱만 여는 화면이라 이름으로 찾아 연다
        typeof(AppServices).Assembly.GetType("ProxmoxClient.UI.Views.Files.SshKeySetupWindow")!.GetMethod("ShowAsync")!
            .Invoke(null, ["/home/me/.ssh/id_ed25519", null, "root", false, false, AppServices.Navigator]);
        c.Pump(600);
        c.Shot("key-path");
        var path = Visible<AutoCompleteBox>(c).Single();
        c.Check("키 경로 칸", "고르거나 적는 칸", $"{path.Text}", path.Text == "/home/me/.ssh/id_ed25519");
    }

    // ---------------------------------------------------------------- 스냅숏을 만들기 전에

    private static async Task SnapshotAsync(CheckContext c)
    {
        foreach (var (vmid, warns) in new[] { (101, true), (100, false) })
        {
            await OpenAsync(c, vmid, "snapshots");
            c.WaitFor(() => Visible<Button>(c).Any());
            Click(c, "SnapshotDialog_08");
            c.WaitFor(() => HasText(c, "Gs_SnapshotRam", Format.Bytes(Guest(c, vmid).MaxMemBytes)));
            c.Shot($"snapshot-ram-{vmid}");
            c.Check($"{vmid} 메모리", "켜진 VM 은 담은 채 열리고 크기를 알림", $"{CheckBoxOf(c, "SnapshotDialog_09").IsChecked}",
                CheckBoxOf(c, "SnapshotDialog_09").IsChecked == true && HasText(c, "Gs_SnapshotRam", Format.Bytes(Guest(c, vmid).MaxMemBytes)));

            ClickAt(c, CheckBoxOf(c, "SnapshotDialog_09"));
            c.Shot($"snapshot-no-ram-{vmid}");
            var warned = TextBlocks(c).Any(t => t.Text?.Contains(L.T("Gs_SnapshotFiles")) == true);
            c.Check($"{vmid} 메모리를 뺌", warns ? "에이전트도 꺼져 있어 알림" : "에이전트가 켜져 있어 알리지 않음", $"{warned}", warned == warns);
            CloseSheet(c);
            await BackAsync(c);
        }

        c.Fake("no_snapshot=100");
        await OpenAsync(c, 100, "snapshots");
        c.WaitFor(() => HasText(c, "Gs_NoSnapshot"));
        c.Shot("snapshot-unsupported");
        var create = Visible<Button>(c).First(b => LabelOf(b).Contains(L.T("SnapshotDialog_08")));
        c.Check("만든 때", "날짜로 보임", FindRow(c, "weekly")!["created"], DateTime.TryParse(FindRow(c, "weekly")!["created"], out _));
        c.Check("찍을 수 없는 게스트", "까닭을 보이고 만들기를 끔", $"만들기 {create.IsEffectivelyEnabled}", HasText(c, "Gs_NoSnapshot") && !create.IsEffectivelyEnabled);
        await BackAsync(c);

        if (!c.Desktop)
        {
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
            c.WaitFor(() => HasText(c, "Gs_NoSnapshot"));
            create = Visible<Button>(c).First(b => LabelOf(b) == L.T("Snapshot_Create"));
            create.BringIntoView();
            c.Pump(300);
            c.Shot("snapshot-detail-unsupported");
            c.Check("휴대폰 상세", "까닭을 보이고 만들기를 끔", $"만들기 {create.IsEffectivelyEnabled}", HasText(c, "Gs_NoSnapshot") && !create.IsEffectivelyEnabled);
            await BackAsync(c);

            c.Fake("no_snapshot=0");
            await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 101))));
            c.Pump(500);
            Click(c, "Snapshot_Create");
            WaitForm(c);
            c.Shot("snapshot-detail-form");
            ClearRequests(c);
            Click(c, "Common_Ok");
            c.WaitFor(() => Requests(c).Count > 0);
            c.Check("휴대폰 상세에서 만들기", "메모리를 담아 보냄", Text(Requests(c).Single()), Requests(c).Single()["vmstate"] == "1");
            c.Pump(1500);
            await BackAsync(c);
        }

        c.Fake("no_snapshot=0");
    }

    // ---------------------------------------------------------------- 접는 구역, 고급

    private static async Task FoldAsync(CheckContext c)
    {
        void Toggle(Expander fold) => ClickAt(c, fold.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());

        await OpenHardwareAsync(c, 100);
        OpenRow(c, "scsi0");
        WaitForm(c);
        var fold = Visible<Expander>(c).Single();
        c.Shot("bandwidth-folded");
        c.Check("대역폭", "설정한 것이 없으면 접힌 채", $"{fold.IsExpanded}", !fold.IsExpanded && FieldOrNull(c, "HwEd_ReadIops") is null);

        Toggle(fold);
        Type(c, Field(c, "HwEd_ReadIops"), "5");
        Toggle(fold);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("bandwidth-problem");
        c.Check("접힌 칸이 틀림", "펼치고 칸 아래에 알림", SheetError(c), fold.IsExpanded && SheetError(c) == L.T("FormDialog_NumberMin", 10));

        Type(c, Field(c, "HwEd_ReadIops"), "500");
        Toggle(fold);
        ClearRequests(c);
        SaveSheet(c);
        c.Check("접은 채 저장", "적은 값을 보냄", Text(Requests(c).Single()), Requests(c).Single()["scsi0"].EndsWith("iops_rd=500"));

        OpenRow(c, "scsi0");
        WaitForm(c);
        c.Shot("bandwidth-open");
        c.Check("값이 있는 구역", "펼친 채 열림", Field(c, "HwEd_ReadIops").Text ?? "", Visible<Expander>(c).Single().IsExpanded && Field(c, "HwEd_ReadIops").Text == "500");
        ShowAdvanced(c);
        CloseSheet(c);

        OpenRow(c, L.T("Hw_Net", "net0"));
        WaitForm(c);
        c.Check("고급", "다른 창에서도 켜져 있음", $"{CheckBoxOf(c, "FormDialog_Advanced").IsChecked}", CheckBoxOf(c, "FormDialog_Advanced").IsChecked == true);
        ClickAt(c, CheckBoxOf(c, "FormDialog_Advanced"));
        CloseSheet(c);
    }

    /// <summary>고르기 칸을 화살표로 펼친다 — 적을 수도 있는 칸은 가운데를 누르면 글자를 고친다.</summary>
    /// <summary>적거나 고르는 칸의 목록을 펼친다 — 돌려주는 것은 보이는 글들.</summary>
    private static List<string> Unfold(CheckContext c, string labelKey)
    {
        ClickAt(c, ListButton(c, labelKey));
        c.WaitFor(() => Offered(c).Count > 0);
        return [.. Offered(c).Select(item => item.GetVisualDescendants().OfType<TextBlock>().First().Inlines!.Text!)];
    }

    // ---------------------------------------------------------------- 게스트 에이전트 옵션

    private static async Task AgentAsync(CheckContext c)
    {
        FakeConfig(c, 100, "agent=1,sync-time-on-resume=1,new-option=3");
        await OpenAsync(c, 100, "options");
        OpenRow(c, L.T("GuestOptions_Agent"));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Shot("agent-form");
        c.Check("켜져 있는 시각 맞추기", "서버 버전과 상관없이 보여 끌 수 있음", $"{SyncTime(c)?.IsChecked}", SyncTime(c)?.IsChecked == true);

        ClearRequests(c);
        ClickAt(c, CheckBoxOf(c, "Agent_Fstrim"));
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Check("에이전트 저장", "창에 없는 항목은 그대로 두고 바꾼 것만", Text(Requests(c).Single()),
            Requests(c).Single()["agent"] == "1,sync-time-on-resume=1,new-option=3,fstrim_cloned_disks=1");

        await BackAsync(c);
        FakeConfig(c, 100, "agent=1");
        await OpenAsync(c, 100, "options");
        OpenRow(c, L.T("GuestOptions_Agent"));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Check("모르는 서버", "9.3 전 서버에는 시각 맞추기 칸이 없음", $"{SyncTime(c)?.IsChecked}", SyncTime(c) is null);
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Check("바꾸지 않고 확인", "보내지 않음", $"요청 {Requests(c).Count}건", Requests(c).Count == 0);
    }

    private static async Task BootOrderAsync(CheckContext c)
    {
        FakeConfig(c, 100, "boot=order=scsi0;net0");
        await OpenAsync(c, 100, "options");
        OpenRow(c, L.T("GuestSettingsWindow_09"));
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        c.Pump(200);
        MoveUp(c, "net0");
        c.Shot("boot-order");
        ClearRequests(c);
        SaveSheet(c);
        c.Check("부팅 순서", "켠 것만 위에서부터", Text(Requests(c).Single()), Requests(c).Single()["boot"] == "order=net0;scsi0");
    }

    private static CheckBox? SyncTime(CheckContext c) => Visible<CheckBox>(c).FirstOrDefault(b => b.Content as string == L.T("Gs_AgentSyncTime"));

    // ---------------------------------------------------------------- 디스크 소유자 변경

    private static async Task ReassignAsync(CheckContext c)
    {
        c.Fake("vmid=104&node=pve1&type=qemu&name=mail", "add-guest");
        await OpenHardwareAsync(c, 100);
        PickRow(c, L.T("Hw_Disk", "scsi0"));
        RunRow(c, "Hw_DiskReassign", "Hw_DiskMenu");
        WaitForm(c);
        c.Shot("reassign-empty");
        c.Check("처음 연 창", "받을 게스트를 고르지 않은 채, 자리는 아직 못 고름",
            $"{Combo(c, "HwDisk_TargetGuest").SelectedIndex} / {Combo(c, "Gs_TargetSlot").PlaceholderText}",
            Combo(c, "HwDisk_TargetGuest").SelectedIndex < 0 && Combo(c, "Gs_TargetSlot").PlaceholderText == L.T("Gs_PickAboveFirst"));
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Check("고르지 않고 확인", "보내지 않고 알림", string.Join(" / ", SheetErrors(c)),
            Requests(c).Count == 0 && SheetErrors(c).Contains(L.T("FormDialog_RequiredPick", L.T("HwDisk_TargetGuest"))));

        c.Fake("config_denied=101");
        Combo(c, "HwDisk_TargetGuest").SelectedIndex = 0;
        c.WaitFor(() => SheetErrors(c).Any(text => text.Contains("VM.Audit")));
        c.Shot("reassign-denied");
        Click(c, "Common_Ok");
        c.Check("설정을 볼 수 없는 게스트", "까닭을 알리고 보내지 않음", string.Join(" / ", SheetErrors(c)),
            Combo(c, "Gs_TargetSlot").ItemCount == 0 && Requests(c).Count == 0 && AppServices.Dialogs.Current is null);
        c.Fake("config_denied=0");
        CloseSheet(c);

        PickRow(c, L.T("Hw_Disk", "scsi0"));
        RunRow(c, "Hw_DiskReassign", "Hw_DiskMenu");
        WaitForm(c);
        Combo(c, "HwDisk_TargetGuest").SelectedIndex = 0;
        c.WaitFor(() => Combo(c, "Gs_TargetSlot").SelectedIndex == 0);
        var slots = Combo(c, "Gs_TargetSlot").Items.OfType<string>().ToList();
        c.Shot("reassign");
        c.Check("받을 게스트", "이름과 상태를 보임", $"{Combo(c, "HwDisk_TargetGuest").SelectedItem}",
            Combo(c, "HwDisk_TargetGuest").SelectedItem as string == L.T("Gs_GuestChoice", 101, "db-01", L.T("Status_Running")));
        c.Check("연결할 자리", "쓰는 자리는 빼고 같은 버스의 첫 빈 자리부터", $"{slots[0]} … {slots[^1]}",
            slots[0] == "scsi2" && !slots.Contains("scsi0") && !slots.Contains("scsi1") && slots.Contains("virtio0") && slots[^1].StartsWith("unused0"));
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("reassign-confirm");
        var message = AppServices.Dialogs.Current?.Message ?? string.Empty;
        c.Check("확인 글", "넘기는 게스트·받는 게스트·자리", message.Replace("\n", " / "),
            message.Contains("VM 100 web-01") && message.Contains("VM 101 db-01") && message.Contains("scsi2") && message.Contains("vm-100-disk-0"));
        Confirm(c);
        c.WaitFor(() => HasText(c, "Hw_TaskDone"));
        c.Check("보낸 내용", "두 게스트의 digest 까지", Text(Requests(c).Single()),
            Requests(c).Single() is var r && r["path"].EndsWith("/100/move_disk") && r["target-vmid"] == "101" && r["target-disk"] == "scsi2"
            && r["disk"] == "scsi0" && r["digest"] == "abc" && r["target-digest"] == "aaa");

        c.Fake("slow_config=101");
        PickRow(c, L.T("Hw_Disk", "scsi0"));
        RunRow(c, "Hw_DiskReassign", "Hw_DiskMenu");
        WaitForm(c);
        Combo(c, "HwDisk_TargetGuest").SelectedIndex = 0;
        c.Pump(100);
        Combo(c, "HwDisk_TargetGuest").SelectedIndex = 1;
        c.Pump(2500);
        ClearRequests(c);
        SaveSheet(c);
        c.Check("받을 게스트를 바로 바꿈", "앞서 고른 게스트의 답이 늦게 와도 고른 게스트의 digest", Text(Requests(c).Single()),
            Requests(c).Single() is var late && late["target-vmid"] == "104" && late["target-disk"] == "scsi1" && late["target-digest"] == "ddd");
        c.Fake("slow_config=");

        // 연결하지 않은 디스크는 연결하지 않은 채로만 넘긴다
        PickRow(c, L.T("Hw_Unused", "0"));
        RunRow(c, "Hw_DiskReassign", "Hw_DiskMenu");
        WaitForm(c);
        Combo(c, "HwDisk_TargetGuest").SelectedIndex = 0;
        c.WaitFor(() => Combo(c, "Gs_TargetSlot").SelectedIndex == 0);
        slots = Combo(c, "Gs_TargetSlot").Items.OfType<string>().ToList();
        c.Check("미사용 디스크", "연결하지 않는 자리만", string.Join(" · ", slots), slots.Count == 1 && slots[0].StartsWith("unused0"));
        CloseSheet(c);
        await BackAsync(c);

        c.Fake("vmid=201&node=pve2&type=lxc&name=files", "add-guest");
        await OpenHardwareAsync(c, 200);
        PickRow(c, "mp0");
        RunRow(c, "Hw_DiskReassign", "Ct_VolumeMenu");
        WaitForm(c);
        c.WaitFor(() => Combo(c, "Gs_TargetSlot").SelectedIndex == 0);
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Hw_TaskDone"));
        c.Check("CT 볼륨", "하나뿐인 게스트는 골라져 있고 첫 빈 자리로", Text(Requests(c).Single()),
            Requests(c).Single() is var ct && ct["path"].EndsWith("/200/move_volume") && ct["target-vmid"] == "201" && ct["target-volume"] == "mp1"
            && ct["volume"] == "mp0" && ct["target-digest"] == "ccc");
    }

    // ---------------------------------------------------------------- 고른 방식의 칸만 보이기

    private static async Task ModesAsync(CheckContext c)
    {
        await OpenHardwareAsync(c, 102);
        PickRow(c, L.T("Hw_Cdrom", "ide2"));
        RunRow(c, "Action_Edit");
        WaitForm(c);
        c.Shot("cd-empty");
        c.Check("빈 CD 드라이브", "ISO 를 고르는 것부터", $"{Combo(c, "HwEd_CdMedia").SelectedItem} · {Shown(c, "DeviceTable_Iso")}",
            Combo(c, "HwEd_CdMedia").SelectedIndex == 0 && Shown(c, "DeviceTable_Iso").Length > 0);
        Combo(c, "HwEd_CdMedia").SelectedIndex = 2;
        c.Pump(200);
        c.Check("미디어 없음", "ISO 칸이 사라짐", $"'{Shown(c, "DeviceTable_Iso")}'", Shown(c, "DeviceTable_Iso").Length == 0);
        Combo(c, "HwEd_CdMedia").SelectedIndex = 0;
        c.Pump(200);
        ClearRequests(c);
        PickFrom(c, "DeviceTable_Iso", "local:iso/debian-12.12.0-amd64-netinst.iso", "cd-iso", typed: "netinst");
        SaveSheet(c);
        c.Check("ISO 넣기", "고른 ISO 가 들어감", Text(Requests(c).Single()),
            Requests(c).Single()["ide2"] == "local:iso/debian-12.12.0-amd64-netinst.iso,media=cdrom");

        ClickMenu(c, "Hw_AddMenu", "HwAdd_Usb");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        string[] usb = ["HwEd_MappedDevice", "HwEd_UsbDeviceId", "HwEd_UsbPortPath"];
        var shown = new List<string>();
        for (var mode = 0; mode < 4; mode++)
        {
            Combo(c, "HwEd_UsbMode").SelectedIndex = mode;
            c.Pump(200);
            shown.Add(Shown(c, usb));
        }

        c.Check("USB 연결 방식", "고른 방식의 칸 하나만", string.Join(" | ", shown), shown.SequenceEqual(["", .. usb.Select(k => L.T(k))]));
        Type(c, Field(c, "HwEd_UsbPortPath"), "없음");
        Click(c, "Common_Ok");
        c.Check("USB 포트 형식", "칸 아래에 예를 보임", SheetError(c), SheetError(c) == L.T("HwEd_UsbPortInvalid"));
        c.Shot("usb-port");
        Combo(c, "HwEd_UsbMode").SelectedIndex = 2;
        c.Pump(200);
        ClearRequests(c);
        Combo(c, "HwEd_UsbDeviceId").SelectedIndex = 0;
        c.Shot("usb-device");
        SaveSheet(c);
        c.Check("USB 장치", "숨은 칸의 값은 빼고 저장", Text(Requests(c).Single()), Requests(c).Single()["usb0"].StartsWith("host="));

        ClickMenu(c, "Hw_AddMenu", "HwAdd_Pci");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        string[] pci = ["HwEd_MappedDevice", "HwEd_PciDevice"];
        shown = [Shown(c, pci) + CheckShown(c, "HwEd_AllFunctions")];
        Combo(c, "HwEd_PciMode").SelectedIndex = 1;
        c.Pump(200);
        c.Shot("pci-raw");
        shown.Add(Shown(c, pci) + CheckShown(c, "HwEd_AllFunctions"));
        c.Check("PCI 장치 종류", "매핑이면 매핑만, 원시 장치면 장치와 모든 기능", string.Join(" | ", shown),
            shown.SequenceEqual([L.T("HwEd_MappedDevice") + "False", L.T("HwEd_PciDevice") + "True"]));
        CloseSheet(c);

        ClickMenu(c, "Hw_AddMenu", "HwAdd_HardDisk");
        c.WaitFor(() => AppServices.Dialogs.IsSheetOpen);
        ShowAdvanced(c);
        shown.Clear();
        foreach (var slot in new[] { "scsi1", "sata0", "virtio0" })
        {
            Combo(c, "HwEd_BusDevice").SelectedItem = slot;
            c.Pump(200);
            shown.Add($"{slot} {CheckShown(c, "HwEd_IoThread")}/{CheckShown(c, "HwEd_Ssd")}/{CheckShown(c, "HwEd_ReadOnly")}");
        }

        c.Shot("disk-virtio");
        c.Check("새 디스크 옵션", "고른 버스가 쓰는 것만(IO 스레드/SSD/읽기 전용)", string.Join(" | ", shown),
            shown.SequenceEqual(["scsi1 True/True/True", "sata0 False/True/False", "virtio0 True/False/True"]));
        ShowAdvanced(c, false); // 앱이 기억한다
        CloseSheet(c);
    }

    /// <summary>가장 좁은 휴대폰(360)에서 창의 칸이 화면 밖으로 나가지 않는가.</summary>
    private static async Task NarrowAsync(CheckContext c)
    {
        if (c.Desktop) return;

        var width = c.Window.Width;
        c.Window.Width = 360;
        await OpenHardwareAsync(c, 100);
        foreach (var (name, open) in new (string, Action)[]
                 {
                     ("list", () => { }), ("cd", () => OpenRow(c, L.T("Hw_Cdrom", "ide2"))), ("pci", () => OpenRow(c, L.T("Hw_Pci", "hostpci0"))),
                     ("disk", () => ClickMenu(c, "Hw_AddMenu", "HwAdd_HardDisk")), ("usb", () => ClickMenu(c, "Hw_AddMenu", "HwAdd_Usb")),
                     ("network", () => OpenRow(c, L.T("Hw_Net", "net0")))
                 })
        {
            open();
            if (name != "list") WaitForm(c);
            c.Shot("narrow-" + name);
            var outside = Visible<Control>(c).Where(x => x is TextBox or ComboBox or Button or CheckBox or TextBlock
                && x.TranslatePoint(new Point(x.Bounds.Width, 0), c.Window) is { X: > 360.5 }).Select(LabelOf).ToList();
            c.Check($"폭 360 — {name}", "화면 밖으로 나간 칸이 없음", string.Join(" / ", outside), outside.Count == 0);
            if (name != "list") CloseSheet(c);
        }

        await BackAsync(c);
        c.Window.Width = width;
        c.Pump(300);
    }

    private static string Shown(CheckContext c, params string[] labelKeys) =>
        string.Join(" ", labelKeys.Where(k => HasText(c, k)).Select(k => L.T(k)));

    private static bool CheckShown(CheckContext c, string labelKey) => Visible<CheckBox>(c).Any(b => b.Content as string == L.T(labelKey));

    // ---------------------------------------------------------------- 디스크 형식

    private static async Task FormatsAsync(CheckContext c)
    {
        c.Fake("more_storages=1");
        await OpenHardwareAsync(c, 100);
        ClickMenu(c, "Hw_AddMenu", "HwAdd_HardDisk");
        WaitForm(c);
        ShowAdvanced(c);
        c.Shot("formats-single");
        var disks = Combo(c, "Table_Storage").Items.OfType<string>().Select(s => s.Split(' ')[0]).ToList();
        c.Check("디스크를 담을 저장소", "메모리 상태만 되는 곳은 빼고", string.Join(" ", disks), disks.SequenceEqual(["iscsi", "local-lvm", "nas-vm", "san"]));
        var qcow2 = L.T("Gs_FormatSnapshots", "qcow2");
        List<string> shown = [];
        foreach (var storage in new[] { "local-lvm", "san", "nas-vm" })
        {
            PickStorage(c, "Table_Storage", storage);
            shown.Add(Formats(c));
        }

        c.Shot("formats-disk");
        c.Check("새 디스크 형식", "저장소가 받는 것만 권하는 것부터, 하나뿐이면 보여 주기만", string.Join(" | ", shown),
            shown.SequenceEqual(["[raw] (고정)", $"[{qcow2}] raw", $"[{qcow2}] raw vmdk"]));
        Combo(c, "HwEd_Format").SelectedIndex = 1;
        PickStorage(c, "Table_Storage", "san");
        shown = [Formats(c)];
        PickStorage(c, "Table_Storage", "local-lvm");
        PickStorage(c, "Table_Storage", "nas-vm");
        shown.Add(Formats(c));
        c.Check("저장소를 바꾸면", "직접 고른 형식은 그대로, 아니면 권하는 형식", string.Join(" | ", shown),
            shown.SequenceEqual([$"{qcow2} [raw]", $"[{qcow2}] raw vmdk"]));
        ClearRequests(c);
        SaveSheet(c);
        c.Check("보낸 디스크", "보인 형식대로", Text(Requests(c).Single()), Requests(c).Single()["scsi1"].StartsWith("nas-vm:32,format=qcow2"));

        ClickMenu(c, "Hw_AddMenu", "HwAdd_HardDisk");
        WaitForm(c);
        PickStorage(c, "Table_Storage", "iscsi");
        c.WaitFor(() => Combo(c, "Gs_ExistingVolume").ItemCount == 2);
        c.Shot("formats-iscsi");
        c.Check("있는 볼륨만 붙이는 저장소", "크기·형식 대신 볼륨을, 고르지 않은 채", Shown(c, "HwEd_DiskSizeGib", "HwEd_Format", "Gs_ExistingVolume"),
            Shown(c, "HwEd_DiskSizeGib", "HwEd_Format", "Gs_ExistingVolume") == L.T("Gs_ExistingVolume") && Combo(c, "Gs_ExistingVolume").SelectedIndex < 0);
        Combo(c, "Gs_ExistingVolume").SelectedIndex = 1;
        ClearRequests(c);
        SaveSheet(c);
        c.Check("붙인 볼륨", "고른 볼륨을 새 자리에", Text(Requests(c).Single()), Requests(c).Single().Values.Any(v => v.StartsWith("iscsi:0.0.2.scsi-")));

        foreach (var (format, sent) in new (int, string?)[] { (0, null), (1, "qcow2") })
        {
            PickRow(c, L.T("Hw_Disk", "scsi0"));
            RunRow(c, "Hw_DiskMove", "Hw_DiskMenu");
            WaitForm(c);
            PickStorage(c, "HwEd_TargetStorage", "nas-vm");
            if (format == 0)
            {
                c.Shot("formats-move");
                c.Check("옮길 때", "지금 형식부터, 새로 만들 수 없는 저장소는 빼고 알림", Formats(c),
                    Formats(c) == $"[{L.T("HwEd_FormatKeep", "raw")}] {qcow2} vmdk" && !Combo(c, "HwEd_TargetStorage").Items.OfType<string>().Any(s => s.StartsWith("iscsi"))
                    && TextBlocks(c).Any(t => t.Text?.Contains(L.T("Gs_StorageSkipped", "iscsi")) == true));
            }

            Combo(c, "HwEd_Format").SelectedIndex = format;
            ClearRequests(c);
            SaveSheet(c);
            c.WaitFor(() => HasText(c, "Hw_TaskDone"));
            c.Check("옮기기", sent is null ? "그대로면 형식을 적지 않음" : "고른 형식으로", Text(Requests(c).Single()),
                Requests(c).Single() is var r && r["storage"] == "nas-vm" && r.GetValueOrDefault("format") == sent && r.GetValueOrDefault("digest") == "abc");
        }

        PickRow(c, L.T("Hw_Disk", "scsi0"));
        RunRow(c, "Hw_DiskResize", "Hw_DiskMenu");
        WaitForm(c);
        var size = TextBlocks(c).Any(t => t.Text?.StartsWith(L.T("HwDisk_SizeNow", 32)) == true);
        Type(c, Field(c, "HwDisk_SizeIncrement"), "8");
        c.Shot("disk-resize");
        var (asked, grown) = SaveAndRead(c);
        c.WaitFor(() => HasText(c, "Hw_TaskDone"));
        c.Check("늘리기", "지금 크기와 늘린 뒤 크기를 보이고, 그 자리의 디스크가 바뀌었으면 서버가 거절하도록 digest 와 함께", $"{asked} · {Text(grown)}",
            size && asked.EndsWith(L.T("HwDisk_SizeAfter", 32, 40)) && grown["disk"] == "scsi0" && grown["size"] == "+8G" && grown.GetValueOrDefault("digest") == "abc");

        await BackAsync(c);
        await c.Wait(FeatureRegistry.ClusterFeatures.First(f => f.Id == "create-vm").Run(c.Session));
        c.WaitFor(() => Visible<TextBox>(c).Any());
        ShowAdvanced(c);
        Click(c, "Wizard_Next");
        c.WaitFor(() => HasText(c, "DeviceTable_Iso"));
        c.Pump(500);
        PickFrom(c, "DeviceTable_Iso", AllOf(c, "DeviceTable_Iso")[0]);
        Click(c, "Wizard_Next");
        c.Pump(500);
        Click(c, "Wizard_Next");
        c.WaitFor(() => HasText(c, "HwEd_DiskSizeGib"));
        PickStorage(c, "Table_Storage", "nas-vm");
        c.Shot("formats-wizard");
        c.Check("만들기 마법사", "같은 규칙, 새로 만들 수 없는 저장소는 알림", Formats(c),
            Formats(c) == $"[{qcow2}] raw vmdk" && HasText(c, "Gs_StorageSkipped", "iscsi"));
        await LeaveWizardAsync(c);
        c.Fake("more_storages=0");
    }

    private static void PickStorage(CheckContext c, string labelKey, string storage)
    {
        Combo(c, labelKey).SelectedIndex = Combo(c, labelKey).Items.Select(LabelOfItem).ToList().FindIndex(s => s.StartsWith(storage + " "));
        c.Pump(300);
    }

    /// <summary>형식 선택지 — 고른 것은 [ ] 안에.</summary>
    private static string Formats(CheckContext c)
    {
        var box = Combo(c, "HwEd_Format");
        var items = box.Items.Select((item, i) => i == box.SelectedIndex ? $"[{LabelOfItem(item)}]" : LabelOfItem(item));
        return string.Join(" ", items) + (box.IsEnabled ? "" : " (고정)");
    }

    /// <summary>입력 창의 목록은 글자, 마법사의 목록은 항목이다.</summary>
    private static string LabelOfItem(object? item) => (item is ComboBoxItem box ? box.Content : item) as string ?? string.Empty;

    // ---------------------------------------------------------------- VM 상태 저장소 · 총 코어

    private static async Task StateStorageAsync(CheckContext c)
    {
        c.Fake("more_storages=1");
        await OpenAsync(c, 100, "options");
        OpenRow(c, L.T("GuestOptions_VmState"));
        WaitForm(c);
        c.Shot("state-storage");
        var box = Combo(c, "GuestOptions_VmState");
        c.Check("VM 상태 저장소", "자동부터, 메모리 상태를 담을 수 있는 것만", string.Join(" | ", box.Items),
            box.SelectedIndex == 0 && box.Items.OfType<string>().Select(s => s.Split(' ')[0]).SequenceEqual([L.T("VmState_Auto").Split(' ')[0], "local-lvm", "nas-vm", "states"]));
        box.SelectedIndex = 2;
        ClearRequests(c);
        SaveSheet(c);
        c.Check("고른 저장소", "이름을 보냄", Text(Requests(c).Single()), Requests(c).Single()["vmstatestorage"] == "nas-vm");

        OpenRow(c, L.T("GuestOptions_VmState"));
        WaitForm(c);
        Combo(c, "GuestOptions_VmState").SelectedIndex = 0;
        ClearRequests(c);
        SaveSheet(c);
        c.Check("자동으로", "설정을 지움", Text(Requests(c).Single()), Requests(c).Single()["delete"] == "vmstatestorage");

        FakeConfig(c, 100, "vmstatestorage=old-nas");
        Tick(c);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "old-nas"));
        OpenRow(c, L.T("GuestOptions_VmState"));
        WaitForm(c);
        c.Check("목록에 없는 지금 값", "그대로 골라 둠", $"{Combo(c, "GuestOptions_VmState").SelectedItem}",
            Combo(c, "GuestOptions_VmState").SelectedItem as string == L.T("FormDialog_NotInList", "old-nas"));
        CloseSheet(c);
        c.Fake("no_storages=1");
        OpenRow(c, L.T("GuestOptions_VmState"));
        WaitForm(c);
        c.Shot("state-storage-failed");
        c.Check("목록을 못 읽으면", "까닭을 알리고 적게 함", $"{FieldOrNull(c, "GuestOptions_VmState")?.Text}",
            FieldOrNull(c, "GuestOptions_VmState")?.Text == "old-nas" && TextBlocks(c).Any(t => t.Text?.Contains("got timeout") == true));
        CloseSheet(c);
        c.Fake("no_storages=0");
        c.Fake("more_storages=0");
        await BackAsync(c);

        await OpenHardwareAsync(c, 100);
        OpenRow(c, L.T("Hw_Processors"));
        WaitForm(c);
        List<string> totals = [Total(c)];
        Type(c, Field(c, "HwEd_Sockets"), "2");
        Type(c, Field(c, "HwEd_Cores"), "6");
        totals.Add(Total(c));
        c.Shot("total-cores");
        Type(c, Field(c, "HwEd_Cores"), " ");
        totals.Add(Total(c));
        c.Check("총 코어", "적는 동안 바뀌고, 셈할 수 없으면 없음", string.Join(" → ", totals),
            totals[1] == L.T("Gs_TotalCores", 12) && totals[0].Length > 0 && totals[0] != totals[1] && totals[2] == "");
        CloseSheet(c);
    }

    private static string Total(CheckContext c) =>
        TextBlocks(c).SelectMany(t => (t.Text ?? "").Split('\n')).FirstOrDefault(line => line.StartsWith(L.T("Gs_TotalCores", 1)[..2])) ?? "";

    // ---------------------------------------------------------------- 모니터

    private static async Task MonitorAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "monitor");
        TextBox Input() => Visible<TextBox>(c).First(t => !t.IsReadOnly);
        string Output() => Visible<TextBox>(c).First(t => t.IsReadOnly).Text ?? "";
        ClearRequests(c);
        Type(c, Input(), "info status");
        Click(c, "MonitorTab_Run");
        c.WaitFor(() => Output().Contains("running"));
        c.Shot("monitor");
        c.Check("보기만 하는 명령", "묻지 않고 바로 결과", $"{Text(Requests(c).Single())} → {Output().Trim().Replace("\n", " / ")}",
            AppServices.Dialogs.Current is null && Requests(c).Single()["command"] == "info status" && Output().Contains("VM status: running"));

        ClearRequests(c);
        Type(c, Input(), "stop");
        Click(c, "MonitorTab_Run");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("monitor-confirm");
        var asked = AppServices.Dialogs.Current!;
        c.Check("그 밖의 명령", "명령과 대상을 보이고 물음", asked.Message.Replace("\n", " / "),
            asked.Message.Contains("VM 100 web-01") && asked.Message.EndsWith("\nstop") && !asked.IsDestructive);
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        c.Check("취소하면", "보내지 않고 적은 명령이 남음", $"{Input().Text} · 요청 {Requests(c).Count}건", Input().Text == "stop" && Requests(c).Count == 0);

        Click(c, "MonitorTab_Run");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Pump(300);
        c.Check("확인하면", "보내고 칸을 비움", $"{Text(Requests(c).Single())} · '{Input().Text}'", Requests(c).Single()["command"] == "stop" && Input().Text == "");

        Type(c, Input(), "system_reset");
        Click(c, "MonitorTab_Run");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("monitor-stops");
        c.Check("VM 이 꺼지는 명령", "빨간 확인", AppServices.Dialogs.Current!.Message.Replace("\n", " / "),
            AppServices.Dialogs.Current!.IsDestructive && AppServices.Dialogs.Current!.Message.Contains(L.T("Gs_MonitorStops")));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
    }

    // ---------------------------------------------------------------- 최소 메모리

    private static async Task MemoryAsync(CheckContext c)
    {
        await OpenHardwareAsync(c, 102);
        OpenRow(c, L.T("Hw_Memory"));
        WaitForm(c);
        ShowAdvanced(c);
        TypeByLetter(c, Field(c, "HwEd_MemoryMiB"), "16384");
        c.Shot("memory-follow");
        var shown = Field(c, "HwEd_MinMemory").Text;
        var (message, sent) = SaveAndRead(c);
        c.Check("최소를 정하지 않은 VM 의 메모리", "최소 메모리 칸도 눈앞에서 같이 바뀌고 확인 글에도 보임", $"{shown} · {message} · {Text(sent)}",
            shown == "16384" && message.Contains($"{L.T("HwEd_MinMemory")}: 8192 → 16384") && sent["memory"] == "16384" && !sent.ContainsKey("balloon"));

        OpenRow(c, L.T("Hw_Memory"));
        WaitForm(c);
        Type(c, Field(c, "HwEd_MemoryMiB"), "16384");
        Type(c, Field(c, "HwEd_MinMemory"), "8192");
        (_, sent) = SaveAndRead(c);
        c.Check("전 메모리를 최소로 적음", "적은 대로 보냄", Text(sent), sent["memory"] == "16384" && sent.GetValueOrDefault("balloon") == "8192");
        await BackAsync(c);

        FakeConfig(c, 100, "balloon=1024");
        await OpenHardwareAsync(c, 100);
        OpenRow(c, L.T("Hw_Memory"));
        WaitForm(c);
        TypeByLetter(c, Field(c, "HwEd_MemoryMiB"), "10240");
        c.Shot("memory-own-minimum");
        shown = Field(c, "HwEd_MinMemory").Text;
        ShowAdvanced(c, false);
        (_, sent) = SaveAndRead(c);
        c.Check("최소를 1024 로 정한 VM 에 10240 을 침", "치는 동안 1024 를 지나가도 정한 최소는 그대로", $"{shown} · {Text(sent)}",
            shown == "1024" && sent["memory"] == "10240" && !sent.ContainsKey("balloon") && !sent.ContainsKey("delete"));
    }

    // ---------------------------------------------------------------- 접어 둔 고급 칸이 저장을 막을 때

    private static async Task HiddenAsync(CheckContext c)
    {
        foreach (var set in new[] { "balloon=1024", "sockets=1", "cores=4", "vcpus=4", "machine=q35,viommu=intel" }) FakeConfig(c, 100, set);
        await OpenHardwareAsync(c, 100);
        foreach (var (row, hidden, problem, change) in new (string, string, string, Action)[]
                 {
                     ("Hw_Memory", "HwEd_MinMemory", L.T("HwEd_BalloonRange"), () => Type(c, Field(c, "HwEd_MemoryMiB"), "512")),
                     ("Hw_Processors", "HwEd_Vcpus", L.T("HwEd_VcpusRange", 1), () => Type(c, Field(c, "HwEd_Cores"), "1")),
                     ("Hw_Machine", "HwEd_Viommu", L.T("HwEd_IntelViommuQ35"), () => Combo(c, "Hw_Machine").SelectedIndex = 0)
                 })
        {
            OpenRow(c, L.T(row));
            WaitForm(c);
            var folded = !HasText(c, hidden);
            change();
            ClearRequests(c);
            Click(c, "Common_Ok");
            c.Pump(300);
            c.Shot("hidden-" + row);
            c.Check($"{L.T(row)} — 접힌 칸과 맞지 않음", "그 칸을 펼쳐 까닭과 함께 보임. 앞 창에서 펼친 것은 이어지지 않음", $"접힘 {folded} → 보임 {HasText(c, hidden)} · {SheetError(c)}",
                folded && HasText(c, hidden) && SheetError(c) == problem && Requests(c).Count == 0 && AppServices.Dialogs.Current is null);
            CloseSheet(c);
        }
    }

    // ---------------------------------------------------------------- 머신 버전

    private static async Task MachineAsync(CheckContext c)
    {
        FakeConfig(c, 100, "machine=pc-i440fx-9.2");
        await OpenHardwareAsync(c, 100);
        OpenRow(c, L.T("Hw_Machine"));
        WaitForm(c);
        ShowAdvanced(c);
        c.Shot("machine");
        var versions = Combo(c, "HwEd_MachineVersion").Items.OfType<string>().Skip(1).ToList();
        c.Check("머신 버전", "종류마다 높은 버전이 위로", string.Join(" ", versions),
            versions.SequenceEqual(["pc-q35-10.1", "pc-q35-9.2+pve1", "pc-q35-9.2", "pc-i440fx-10.1", "pc-i440fx-9.2"]));

        ShowAdvanced(c, false);
        Combo(c, "Hw_Machine").SelectedIndex = 1;
        c.Pump(200);
        var (message, sent) = SaveAndRead(c);
        c.Check("버전을 고정한 VM 의 종류", "같은 번호의 그 종류로 바뀌고, 접혀 있어도 확인 글에 보임", $"{message} · {Text(sent)}",
            message.Contains("pc-i440fx-9.2 → pc-q35-9.2") && sent["machine"] == "pc-q35-9.2");

        FakeConfig(c, 100, "machine=pc-i440fx-8.0");
        Tick(c);
        OpenRow(c, L.T("Hw_Machine"));
        WaitForm(c);
        Combo(c, "Hw_Machine").SelectedIndex = 1;
        c.Pump(200);
        (_, sent) = SaveAndRead(c);
        c.Check("그 종류에 없는 번호", "최신으로", Text(sent), sent["machine"] == "q35");
    }

    // ---------------------------------------------------------------- 창에 없는 설정

    /// <summary>명령줄로 정해 둔 것처럼 앱의 창에 없는 설정은 다른 것을 고쳐도 남는가.</summary>
    private static async Task KeepUnknownAsync(CheckContext c)
    {
        FakeConfig(c, 100, "machine=pc-q35-9.2,viommu=virtio,aw-bits=48,enable-s3=1");
        FakeConfig(c, 100, "net1=virtio=BC:24:11:AA:BB:DD,bridge=vmbr0,firewall=1,host-tunnel=1,trunks=10;20");
        FakeConfig(c, 100, "hostpci0=0000:01:00,pcie=1,driver=keep,legacy-igd=1,romfile=gpu.rom");
        await OpenHardwareAsync(c, 100);
        foreach (var (row, key, change, expected) in new (string, string, Action, string)[]
                 {
                     (L.T("Hw_Machine"), "machine", () =>
                     {
                         ShowAdvanced(c);
                         Combo(c, "HwEd_Viommu").SelectedIndex = 0;
                         ShowAdvanced(c, false);
                     }, "pc-q35-9.2,enable-s3=1"),
                     (L.T("Hw_Net", "net1"), "net1", () => ClickAt(c, CheckBoxOf(c, "FirewallWindow_01")), "virtio=BC:24:11:AA:BB:DD,bridge=vmbr0,host-tunnel=1,trunks=10;20"),
                     (L.T("Hw_Pci", "hostpci0"), "hostpci0", () => ClickAt(c, CheckBoxOf(c, "HwEd_PrimaryGpu")), "0000:01:00,pcie=1,driver=keep,legacy-igd=1,romfile=gpu.rom,x-vga=1")
                 })
        {
            ClearRequests(c);
            OpenRow(c, row);
            WaitForm(c);
            Click(c, "Common_Ok");
            c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
            c.Check($"{row} — 바꾸지 않고 확인", "보내지 않음", $"요청 {Requests(c).Count}건", Requests(c).Count == 0 && AppServices.Dialogs.Current is null);

            OpenRow(c, row);
            WaitForm(c);
            change();
            c.Pump(200);
            var (_, sent) = SaveAndRead(c);
            c.Check($"{row} — 하나만 바꿈", "창에 없는 설정은 그대로", Text(sent), sent[key] == expected);
        }
    }

    // ---------------------------------------------------------------- 읽을 수 없는 ISO 저장소

    private static async Task IsoDownAsync(CheckContext c)
    {
        c.Fake("guest_storage_down=nas");
        await OpenHardwareAsync(c, 102);
        OpenRow(c, L.T("Hw_Cdrom", "ide2"));
        WaitForm(c);
        c.Shot("iso-storage-down");
        var isos = AllOf(c, "DeviceTable_Iso");
        c.Check("ISO 저장소 하나가 꺼져 있음", "읽은 저장소의 ISO 로 열고, 못 읽은 저장소와 까닭을 칸 아래에", string.Join(" ", isos),
            isos.Count > 0 && isos.All(iso => iso.StartsWith("local:")) && Shows(c, "storage 'nas' is not online"));
        PickFrom(c, "DeviceTable_Iso", "local:iso/ubuntu-24.04.2-live-server-amd64.iso", typed: "ubuntu");
        ClearRequests(c);
        SaveSheet(c);
        c.Check("읽은 ISO 넣기", "그대로 넣음", Text(Requests(c).Single()), Requests(c).Single()["ide2"] == "local:iso/ubuntu-24.04.2-live-server-amd64.iso,media=cdrom");

        c.Fake("node=pve2&storage=ova&type=nfs&content=import", "storage");
        c.Fake("guest_storage_down=ova");
        ClickMenu(c, "Hw_AddMenu", "HwAdd_ImportDisk");
        WaitForm(c);
        c.Shot("import-storage-down");
        c.Check("디스크 이미지 저장소가 꺼져 있음", "창은 열리고 까닭을 칸 아래에", $"이미지 {Combo(c, "HwEd_ImportImage").ItemCount}개", Shows(c, "storage 'ova' is not online"));
        CloseSheet(c);
        c.Fake("guest_storage_down=");
    }

    // ---------------------------------------------------------------- CT 코어

    private static async Task CtCoresAsync(CheckContext c)
    {
        await OpenQuickAsync(c, 200);
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == L.T("Gs_CtCoresHint", 16)));
        Type(c, Field(c, "CreateGuestWindow_08"), " ");
        c.Shot("ct-cores");
        c.Check("CT 코어 안내", "비우면 모두, 더 크게 적어도 노드의 수까지", $"{Field(c, "CreateGuestWindow_08").PlaceholderText}",
            HasText(c, "Gs_CtCoresHint", 16) && Field(c, "CreateGuestWindow_08").PlaceholderText == L.T("Ct_Unlimited"));
        ClearRequests(c);
        Type(c, Field(c, "CreateGuestWindow_08"), "64");
        Click(c, "AppSettingsWindow_12");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("CT 코어 64", "노드보다 많아도 저장", Text(Requests(c).Single()), Requests(c).Single()["cores"] == "64");
        await BackAsync(c);

        await OpenQuickAsync(c, 100);
        c.WaitFor(() => HasText(c, "HostLimit_Cores", 16, 2));
        ClearRequests(c);
        Type(c, Field(c, "CreateGuestWindow_08"), "64");
        Click(c, "AppSettingsWindow_12");
        c.Check("VM 코어 64", "시작할 수 없으므로 막음", $"요청 {Requests(c).Count}건",
            Requests(c).Count == 0 && HasText(c, "HostLimit_TooManyCores", 64, 16));
        await BackAsync(c);

        await c.Wait(FeatureRegistry.ClusterFeatures.First(f => f.Id == "create-ct").Run(c.Session));
        c.WaitFor(() => Visible<TextBox>(c).Any());
        Type(c, Field(c, "Wz_Hostname"), "ct1");
        Type(c, Field(c, "Wz_Password"), "secret1");
        Type(c, Field(c, "Wz_ConfirmPassword"), "secret1");
        Click(c, "Wizard_Next");
        c.WaitFor(() => HasText(c, "Wz_Template"));
        c.Pump(500);
        PickFrom(c, "Wz_Template", AllOf(c, "Wz_Template")[0]);
        Click(c, "Wizard_Next");
        c.Pump(300);
        Click(c, "Wizard_Next");
        c.WaitFor(() => HasText(c, "Gs_CtCoresHint", 16));
        Type(c, Field(c, "HwEd_Cores"), " ");
        c.Shot("ct-cores-wizard");
        Click(c, "Wizard_Next");
        c.Pump(300);
        c.Check("마법사의 CT 코어", "비워도 다음으로 — 모든 코어", string.Join(" / ", SheetErrors(c)),
            HasText(c, "Wz_SwapMiB") && SheetErrors(c).Count == 0);
        await LeaveWizardAsync(c);
    }

    // ---------------------------------------------------------------- 함께 쓰는 것

    /// <summary>하드웨어의 간편 설정을 연다.</summary>
    private static async Task OpenQuickAsync(CheckContext c, int vmid)
    {
        await OpenAsync(c, vmid, "hardware");
        Click(c, "GuestHardware_Quick");
        c.WaitFor(() => HasText(c, "GuestSettingsWindow_M02"));
    }

    /// <summary>마법사에 적은 것을 버리고 나온다.</summary>
    private static async Task LeaveWizardAsync(CheckContext c)
    {
        await c.Wait(AppServices.Navigator.PopAsync());
        if (AppServices.Dialogs.Current is not null) Confirm(c);
        c.Pump(500);
    }

    /// <summary>고급 칸을 보이거나 접는다 — 눌러서 바꾼 것은 앱이 기억한다.</summary>
    private static void ShowAdvanced(CheckContext c, bool show = true)
    {
        if (CheckBoxOf(c, "FormDialog_Advanced").IsChecked != show) ClickAt(c, CheckBoxOf(c, "FormDialog_Advanced"));
        c.Pump(200);
    }

    /// <summary>한 글자씩 친다 — 치는 동안 지나가는 값에도 다른 칸이 따라 바뀐다.</summary>
    private static void TypeByLetter(CheckContext c, TextBox box, string text)
    {
        Type(c, box, text[..1]);
        foreach (var letter in text[1..])
        {
            c.Window.KeyTextInput($"{letter}");
            c.Pump(100);
        }
    }

    /// <summary>순서를 정하는 목록에서 그 줄을 한 칸 올린다.</summary>
    private static void MoveUp(CheckContext c, string value)
    {
        var row = (Panel)Visible<CheckBox>(c).First(b => b.Tag as string == value).Parent!;
        ClickAt(c, row.Children.OfType<Button>().First(b => ToolTip.GetTip(b) as string == L.T("BootOrder_Up")));
    }

    /// <summary>창의 값을 보내고 닫힐 때까지 기다린다.</summary>
    internal static void SaveSheet(CheckContext c)
    {
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Pump(800);
    }

    /// <summary>창의 값을 보내고 확인 창의 글과 보낸 요청을 돌려준다.</summary>
    private static (string Message, IReadOnlyDictionary<string, string> Sent) SaveAndRead(CheckContext c)
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        var message = AppServices.Dialogs.Current!.Message.Replace("\n", " / ");
        Confirm(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Pump(800);
        return (message, Requests(c).Single());
    }

    /// <summary>하드웨어의 전체 장치 표를 연다.</summary>
    internal static async Task OpenHardwareAsync(CheckContext c, int vmid)
    {
        await OpenAsync(c, vmid, "hardware");
        Click(c, "GuestHardware_All");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == L.T("Hw_Memory")));
        c.Pump(300);
    }

    /// <summary>고른 줄에 하는 작업 — PC 는 단추나 메뉴로, 휴대폰은 상세 시트의 단추로.</summary>
    internal static void RunRow(CheckContext c, string actionKey, string? menuKey = null)
    {
        if (c.Desktop && menuKey is not null) ClickMenu(c, menuKey, actionKey);
        else Click(c, actionKey);
    }

    /// <summary>입력 창이 뜰 때까지 — 휴대폰은 상세 시트가 먼저 닫힌다.</summary>
    internal static void WaitForm(CheckContext c)
    {
        c.WaitFor(() => AppServices.Dialogs.Sheet is FormSheet);
        c.Pump(200);
    }

    /// <summary>표의 줄을 연다 — PC 는 [편집], 휴대폰은 카드를 누르면 바로 열린다.</summary>
    internal static void OpenRow(CheckContext c, string text)
    {
        PickRow(c, text);
        if (c.Desktop || HasText(c, "Action_Edit")) Click(c, "Action_Edit");
    }

    /// <summary>표의 줄을 누른다 — 휴대폰은 상세 시트(바로 여는 목록이면 편집 창)가 뜬다.</summary>
    internal static void PickRow(CheckContext c, string text)
    {
        ClickAt(c, ShowRow(c, text));
        c.Pump(300);
    }

    /// <summary>줄이 보이게 굴린다 — 화면 밖의 줄은 만들어져 있지 않다.</summary>
    private static Control ShowRow(CheckContext c, string text)
    {
        c.WaitFor(() => FindRow(c, text) is not null);
        var row = FindRow(c, text) ?? throw new InvalidOperationException($"표에 '{text}' 줄이 없습니다");
        var grid = Visible<DataGrid>(c).LastOrDefault();
        grid?.ScrollIntoView(row, null);
        Cards(c)?.ScrollIntoView(row);
        c.Pump(200);
        Control Cell() => TextBlocks(c).First(t => t.DataContext == row && t.Text?.Contains(text) == true);
        // 높이가 다른 줄이 섞이면 줄이 다 나오게 굴리지 못한다
        if (grid is not null)
        {
            var top = Cell().TranslatePoint(default, grid)!.Value.Y;
            var header = grid.GetVisualDescendants().OfType<DataGridColumnHeadersPresenter>().First().Bounds.Height;
            var step = top < header ? 3 : top + Cell().Bounds.Height > grid.Bounds.Height ? -3 : 0;
            c.Window.MouseWheel(grid.TranslatePoint(new Point(50, 100), c.Window)!.Value, new Vector(0, step));
            c.Pump(200);
        }

        return Cell();
    }

    internal static TableRow? FindRow(CheckContext c, string text) => Rows(c).Find(row => row.ToString().Contains(text));

    private static List<TableRow> Rows(CheckContext c) =>
        (Visible<DataGrid>(c).LastOrDefault()?.ItemsSource ?? Cards(c)?.ItemsSource)?.OfType<TableRow>().ToList() ?? [];

    private static ListBox? Cards(CheckContext c) => Visible<ListBox>(c).LastOrDefault(l => l.Classes.Contains("cards"));

    internal static void CloseSheet(CheckContext c)
    {
        AppServices.Dialogs.HandleBack();
        c.Pump(100);
        if (AppServices.Dialogs.IsDialogOpen) Confirm(c); // 두 칸 이상 적은 창은 버릴지 묻는다
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen);
        c.Pump(300);
    }
}
