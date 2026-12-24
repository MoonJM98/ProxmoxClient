using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     노드 관리 — 서버 설정을 바꾸는 화면은 가짜 서버가 받은 요청 내용까지 본다.
///     환경 변수 ONLY=network 처럼 쉼표로 일부만 돌릴 수 있다.
/// </summary>
public static partial class NodeChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Task>)[]
                 {
                     ("status", StatusAsync), ("actions", ActionsAsync), ("services", ServicesAsync), ("logs", LogsAsync),
                     ("journal", JournalAsync), ("firewall-log", FirewallLogAsync), ("updates", UpdatesAsync),
                     ("network", NetworkAsync), ("vlan", VlanAsync), ("pending", PendingAsync), ("dns", DnsAsync), ("hosts", HostsAsync),
                     ("acme", AcmeAsync), ("certificates", CertificatesAsync), ("disks", DisksAsync), ("pools", PoolsAsync),
                     ("options", OptionsAsync), ("replication", ReplicationAsync)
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
                for (var i = 0; i < 5 && AppServices.Dialogs.HandleBack(); i++) c.Pump(200);
            }

            await HomeAsync(c, home);
        }
    }

    // ---------------------------------------------------------------- DNS

    private static async Task DnsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Dns");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "example.local"));
        c.Shot("dns");

        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "NodeDns_Server3") is not null);
        c.Shot("dns-edit");
        Type(c, Field(c, "GuestSettingsWindow_25"), "lab.example.com");
        var sent = Send(c);
        c.Check("검색 도메인만 바꾸기", "DNS 서버도 함께 보내 남긴다", Text(sent),
            Text(sent) == "PUT /nodes/pve1/dns search=lab.example.com dns1=192.168.10.1 dns2=1.1.1.1");
        c.Check("바꾼 DNS", "다시 읽어 보임", string.Join(" · ", TextBlocks(c).Select(t => t.Text).Where(t => t is "lab.example.com" or "1.1.1.1")),
            TextBlocks(c).Any(t => t.Text == "lab.example.com") && TextBlocks(c).Any(t => t.Text == "1.1.1.1"));

        // 줄을 두 번 누르거나(PC) 눌러도(휴대폰) 같은 창이 열린다
        OpenRow(c, "1.1.1.1");
        c.WaitFor(() => FieldOrNull(c, "NodeDns_Server2") is not null);
        Field(c, "NodeDns_Server2").Clear();
        Type(c, Field(c, "NodeDns_Server3"), "10.1");
        Click(c, "Common_Ok");
        c.Check("주소가 아닌 값", "칸 아래에 알리고 보내지 않음", SheetError(c), SheetError(c) == L.T("Nh_BadAddress", "10.1"));
        Field(c, "NodeDns_Server3").Clear();
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("dns-confirm");
        var asked = AppServices.Dialogs.Current!.Message.Replace("\n", " / ");
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Sheet is null);
        c.Check("서버 하나만 지우기", "지워지는 서버를 묻고 나머지는 남긴다", $"{asked} · {Text(Requests(c).Single())}",
            asked.Contains("1.1.1.1 →") && Text(Requests(c).Single()) == "PUT /nodes/pve1/dns search=lab.example.com dns1=192.168.10.1");
        c.Pump(500);

        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "NodeDns_Server3") is not null);
        c.Fake("dns3=9.9.9.9", "dns");
        Type(c, Field(c, "GuestSettingsWindow_25"), "other.example.com");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => SheetErrors(c).Count > 0);
        c.Check("그사이 바뀐 DNS", "보내지 않고 알림", $"{SheetError(c)} · 요청 {Requests(c).Count}개",
            SheetError(c) == L.T("FormDialog_Outdated") && Requests(c).Count == 0);
        Click(c, "Common_Cancel");
        c.WaitFor(() => HasText(c, "Digest_Changed"));
        c.Shot("dns-outdated");
        c.Check("닫으면", "다시 읽은 값 · 저장하지 않았다는 글은 주의 색", $"{string.Join(" · ", TextBlocks(c).Select(t => t.Text).Where(t => t == "9.9.9.9"))} · 주의 색 {WarnsNotSaved(c)}",
            TextBlocks(c).Any(t => t.Text == "9.9.9.9") && WarnsNotSaved(c));
    }

    // ---------------------------------------------------------------- 도우미

    /// <summary>'저장하지 않았다'는 글이 주의 색인가 — 초록이면 저장된 것으로 안다.</summary>
    private static bool WarnsNotSaved(CheckContext c) =>
        TextBlocks(c).Any(t => t.Text == L.T("Digest_Changed") && $"{t.Foreground}" == $"{Application.Current!.FindResource("BrushWarn")}");

    private static List<string> UiTabs(CheckContext c, params string[] privileges) =>
        NodeNavigator.Tabs(c.Session, "pve1", new PermissionsInfo { Privileges = privileges.ToHashSet() }).Select(tab => tab.Id).ToList();

    /// <summary>권한이 적은 사용자가 보는 노드 관리 창.</summary>
    internal static Task OpenNodeAsAsync(CheckContext c, string node, string tabKey, params string[] privileges)
    {
        var tabs = NodeNavigator.Tabs(c.Session, node, new PermissionsInfo { Privileges = privileges.ToHashSet() });
        return OpenWindowAsync(c, new NavWindow(node, tabs, null, "node"), tabKey);
    }

    internal static string Needs(string privilege) => L.T("Rs_NeedsPrivilege", privilege);

    /// <summary>단추가 꺼진 까닭 — PC 는 툴팁, 손가락 화면은 글. 좁아서 아이콘만 남은 단추는 낭독기가 읽는 이름으로 찾는다.</summary>
    internal static string WhyOff(CheckContext c, string key)
    {
        var button = Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T(key) || AutomationProperties.GetName(b) == L.T(key));
        var why = button is null ? SecurityChecks.WhyNot(c, key) : button.IsEffectivelyEnabled ? null : ToolTip.GetTip(button) as string;
        if (why is null) return "켜짐";
        if (why.Length == 0) return "없음";
        return c.Desktop ? why : TextBlocks(c).Select(t => t.Text).FirstOrDefault(t => t?.StartsWith(Needs("")) == true) ?? $"글이 없음: {why}";
    }

    /// <summary>이름 대신 꺼진 까닭으로 읽히는 단추와 [더 보기] 안의 작업.</summary>
    internal static List<Control> SpokenAsReason(CheckContext c)
    {
        var controls = Visible<Button>(c).ToList<Control>();
        foreach (var more in Visible<Button>(c).Where(b => b is { Flyout: MenuFlyout, IsEffectivelyEnabled: true }).ToList())
        {
            ClickAt(c, more);
            controls.AddRange(((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>());
            more.Flyout.Hide();
            c.Pump(200);
        }

        return controls.Where(control => ControlAutomationPeer.CreatePeerForElement(control).GetName().StartsWith(Needs(""))).ToList();
    }

    /// <summary>표 위의 작업 — 넘치는 것은 [더 보기] 안에 있다.</summary>
    internal static void TableAction(CheckContext c, string key)
    {
        var label = L.T(key);
        var menu = Visible<Button>(c).FirstOrDefault(b => b.Flyout is MenuFlyout flyout
                                                          && flyout.Items.OfType<MenuItem>().Any(i => i.Header as string == label));
        if (menu is null) Click(c, key);
        else ClickMenuItem(c, menu, label);
    }

    /// <summary>줄을 연다 — PC 는 두 번 누르기, 휴대폰은 카드 누르기.</summary>
    internal static void OpenRow(CheckContext c, string text)
    {
        var cell = TextBlocks(c).First(t => t.Text == text);
        ClickAt(c, cell);
        if (!c.Desktop) return;

        var at = cell.TranslatePoint(new Point(cell.Bounds.Width / 2, cell.Bounds.Height / 2), c.Window)!.Value;
        for (var i = 0; i < 2; i++)
        {
            c.Window.MouseDown(at, MouseButton.Left);
            c.Window.MouseUp(at, MouseButton.Left);
        }

        c.Pump(300);
    }

    /// <summary>입력 창의 [확인]과 쓰기 확인을 거쳐 서버가 받은 요청 하나.</summary>
    /// <param name="typed">창에서 이름을 적어 이미 확인한 작업 — 다시 묻지 않는다.</param>
    internal static IReadOnlyDictionary<string, string> Send(CheckContext c, bool typed = false)
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        if (!typed) Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Sheet is null);
        c.Pump(500);
        return Requests(c).Single();
    }
}
