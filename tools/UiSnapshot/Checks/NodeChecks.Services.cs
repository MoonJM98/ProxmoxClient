using Avalonia.Controls;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드의 시스템 서비스 — 로그, 할 수 있는 작업, 설치되지 않은 것.</summary>
public static partial class NodeChecks
{
    private static async Task ServicesAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenNodeAsync(c, "pve1", "NodeTab_Services");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "pveproxy"));
        c.Pump(300);
        c.Shot("services");
        c.Check("설치되지 않은 서비스", "감추고 몇 개 가운데인지 알림", $"{TextBlocks(c).Any(t => t.Text == "syslog")} · {CountText(c)}",
            TextBlocks(c).All(t => t.Text != "syslog") && CountText(c) == L.T("TableTab_FilteredCount", 12, 14));

        var showAll = Visible<CheckBox>(c).Single(box => LabelOf(box) == L.T("Nh_ShowMissingServices"));
        ClickAt(c, showAll);
        c.Pump(300);
        c.Shot("services-all");
        c.Check("확인란을 켜면", "설치되지 않은 것도", CountText(c), CountText(c) == L.T("TableTab_Count", 14));
        if (!c.Desktop) c.Check("카드", "시작 방식과 설명", CardText(c, "chrony"), CardText(c, "chrony").Contains($"{L.T("Nh_UnitEnabled")} · chrony, an NTP"));
        ClickAt(c, showAll);
        c.Pump(300);

        // 할 수 있는 작업 — 서버가 거절하는 것은 누를 수 없다
        var actions = new[] { "corosync", "pveproxy", "pvescheduler", "spiceproxy" }.Select(name => $"{name} {string.Join("·", ServiceActions(c, name))}").ToList();
        var expected = new[]
        {
            $"corosync {Join("Nh_ServiceLog", "NodeServices_Restart", "NodeServices_Reload", "NodeServices_Stop")}",
            $"pveproxy {Join("Nh_ServiceLog", "NodeServices_Restart", "NodeServices_Reload")}",
            $"pvescheduler {Join("Nh_ServiceLog", "NodeServices_Start")}", $"spiceproxy {L.T("Nh_ServiceLog")}"
        };
        c.Check("서비스마다 할 수 있는 작업", "핵심 서비스는 [중지] 없음, 막아 둔 것은 로그만", string.Join(" / ", actions), actions.SequenceEqual(expected));
        if (c.Desktop)
        {
            Choose(c, "pveproxy");
            var stop = Visible<Button>(c).First(b => LabelOf(b) == L.T("NodeServices_Stop"));
            c.Shot("services-core");
            c.Check("꺼진 [중지]", "까닭을 툴팁으로", $"{ToolTip.GetTip(stop)}", ToolTip.GetTip(stop) as string == L.T("Nh_ServiceNoStop"));
        }

        ClearRequests(c);
        Choose(c, "pvescheduler");
        Click(c, "NodeServices_Start");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("services-start");
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("시작", "어느 노드의 무엇인지 한 번 묻고 보냄", $"{asked} · {Text(Requests(c).Single())}",
            asked == L.T("NodeServices_Confirm", L.T("NodeServices_Start"), "pvescheduler", "pve1") && Text(Requests(c).Single()).StartsWith("POST /nodes/pve1/services/pvescheduler/start"));
        c.WaitFor(() => HasText(c, "NodeServices_Done"));

        // 9.3 전 서버: 저널을 거르지 못하므로 줄 번호로 나눠 읽는다
        c.Fake("syslog_extra=1600");
        if (c.Desktop)
        {
            OpenRow(c, "pvestatd"); // 두 번 누르기
        }
        else
        {
            Choose(c, "pvestatd");
            Click(c, "Nh_ServiceLog");
        }

        c.WaitFor(() => LogText(c).Length == 500);
        c.Pump(300);
        c.Shot("service-log");
        c.Check("서비스 로그", "그 서비스의 마지막 줄부터", $"{(c.Nav.CurrentPage as ContentPage)?.Header} · {LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            LogText(c).All(l => l.Contains("pvestatd[1011]")) && Asked(c).SequenceEqual(["service=pvestatd", "start=202", "limit=600"]));
        await ReadOlderAsync(c, "start", 702); // 두 줄짜리 기록이 셋
        c.Fake("syslog_extra=0");

        await HomeAsync(c, home);
        await SetVersionAsync(c, "9.3.1");
        await OpenNodeAsync(c, "pve1", "NodeTab_Services");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "pvedaemon"));
        Choose(c, "pvedaemon");
        Click(c, "Nh_ServiceLog");
        c.WaitFor(() => LogText(c).Length > 200);
        c.Pump(300);
        c.Shot("service-journal");
        c.Check("9.3 서버의 서비스 로그", "저널을 그 서비스로 거르고 심각도도 고름", $"{LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            Asked(c).SequenceEqual(["lastentries=500", "structured=1", "unit=pvedaemon"]) && HasRadio(c, "Nh_LogErrors"));
        await SetVersionAsync(c, "9.0.10");

        await HomeAsync(c, home);
        await OpenNodeAsAsync(c, "pve1", "NodeTab_Services", "Sys.Audit");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "pveproxy"));
        c.Check("보기 권한만 있는 사용자", "할 수 있는 작업이 없음", string.Join("·", ServiceActions(c, "pveproxy")), ServiceActions(c, "pveproxy").Count == 0);
        Choose(c, "pveproxy");
        c.Shot("services-reader");
        c.Check("보기 권한만 있는 사용자의 [다시 시작]", "모자란 권한을 알리며 꺼짐", WhyOff(c, "NodeServices_Restart"), WhyOff(c, "NodeServices_Restart") == Needs("Sys.Modify"));
        if (!c.Desktop) AppServices.Dialogs.HandleBack();
    }

    /// <summary>서비스를 고른다 — 안내 글에도 서비스 이름이 있어 똑같은 글자만 찾는다. 휴대폰은 상세 시트가 뜬다.</summary>
    private static void Choose(CheckContext c, string name)
    {
        // 휴대폰 목록은 보이는 카드만 만든다
        if (!c.Desktop && Visible<ListBox>(c).First() is var list) list.ScrollIntoView(list.Items.First(item => ((TableRow)item!)["name"] == name)!);
        c.Pump(100);
        ClickAt(c, TextBlocks(c).First(t => t.Text == name));
        c.Pump(300);
    }

    private static string Join(params string[] keys) => string.Join("·", keys.Select(key => L.T(key)));

    /// <summary>표 아래의 개수.</summary>
    private static string CountText(CheckContext c) =>
        Visible<TextBlock>(c).LastOrDefault(t => t.Classes.Contains("DialogStatus"))?.Text ?? "";

    internal static string CardText(CheckContext c, string title) =>
        string.Join(" ", Visible<ListBoxItem>(c).Select(Texts).First(texts => texts.Contains(title)));

    /// <summary>고른 서비스에 누를 수 있는 작업 — PC 는 표 위의 단추, 휴대폰은 상세 시트.</summary>
    private static List<string> ServiceActions(CheckContext c, string name)
    {
        Choose(c, name);
        var keys = new[] { "Nh_ServiceLog", "NodeServices_Start", "NodeServices_Restart", "NodeServices_Reload", "NodeServices_Stop" };
        var names = keys.Where(key => Visible<Button>(c).Any(b => LabelOf(b) == L.T(key) && b.IsEffectivelyEnabled)).Select(key => L.T(key)).ToList();
        if (c.Desktop) return names;

        c.Shot("service-sheet-" + name);
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        return names;
    }
}
