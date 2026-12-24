using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드의 시스템·방화벽 로그 — 조건·기간·더 옛 줄.</summary>
public static partial class NodeChecks
{
    /// <summary>9.3 전 서버 — 기간과 옛 줄만.</summary>
    private static async Task LogsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Syslog");
        c.WaitFor(() => LogText(c).Length == 500);
        c.Pump(300);
        c.Shot("log");
        c.Check("9.0 서버의 시스템 로그", "거를 수 없는 조건은 숨기고 기간만", $"칩 {Visible<RadioButton>(c).Count()}개 · {string.Join(" ", Asked(c))}",
            !Visible<RadioButton>(c).Any(chip => chip.Classes.Contains("chip")) && !HasButton(c, "Tables_Conditions") && Asked(c).Single() == "lastentries=500");

        await ReadOlderAsync(c, "endcursor", 1002); // 두 줄짜리 기록이 둘
        await ReadOlderAsync(c, "endcursor", 1203);
        ScrollLog(c, 0);
        c.Pump(300);
        c.Check("맨 처음", "더 읽을 것이 없으면 묻지 않음", $"{LogText(c).Length}줄", LogText(c).Length == 1203);

        // 처음 줄이 이미 보이는 동안 새 줄이 와도 앞뒤가 섞이지 않는다
        c.Fake("syslog_extra=2");
        await c.Wait(Visible<LogTab>(c).First().ReloadAsync());
        c.Pump(300);
        c.Check("이어 받기", "새 줄만 청해 뒤에 붙임", $"{LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            LogText(c).Length == 1205 && Asked(c).Single().StartsWith("startcursor="));
        c.Fake("syslog_extra=0");

        PickPeriod(c, "Nh_LogHour");
        c.WaitFor(() => LogText(c).Length < 200);
        c.Pump(300);
        c.Shot("log-hour");
        c.Check("최근 1시간", "since 로 청함", $"{LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            LogText(c).Length is > 150 and < 185 && Asked(c).Single().StartsWith("since="));

        PickPeriod(c, "Tables_PeriodPick");
        c.Pump(500);
        c.Shot("log-pick");
        var hours = Visible<ComboBox>(c).Where(box => box.SelectedItem is string text && text.EndsWith(":00")).ToList();
        c.Check("날짜 고르기", "오늘 0시부터 24시까지로 시작", $"{string.Join(" ~ ", hours.Select(h => h.SelectedItem))} · {string.Join(" ", Asked(c))}",
            hours.Count == 2 && Asked(c).SequenceEqual([$"since={Epoch(DateTime.Today)}", $"until={Epoch(DateTime.Today.AddDays(1))}"]));
        Visible<CalendarDatePicker>(c).Last().SelectedDate = DateTime.Today.AddDays(-2);
        Visible<CalendarDatePicker>(c).First().SelectedDate = DateTime.Today.AddDays(-3);
        c.WaitFor(() => HasText(c, "Nh_LogEmptyPeriod"));
        c.Shot("log-empty");
        c.Check("기록이 없는 기간", "없다고 알림", $"{LogText(c).Length}줄", HasText(c, "Nh_LogEmptyPeriod"));

        Click(c, "Tables_ClearConditions");
        c.WaitFor(() => LogText(c).Length == 500);
        c.Check("조건 지우기", "최근 줄로 돌아옴", $"{LogText(c).Length}줄 · {string.Join(" ", Asked(c))}", Asked(c).Single() == "lastentries=500");
    }

    /// <summary>9.3 서버 — 심각도·서비스는 서버가 거른다.</summary>
    private static async Task JournalAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await SetVersionAsync(c, "9.3.1");
        await OpenNodeAsync(c, "pve1", "NodeTab_Syslog");
        c.WaitFor(() => LogText(c).Length > 499);
        c.Pump(300);
        c.Shot("journal");
        c.Check("9.3 서버의 시스템 로그", "나눈 값으로 받아 심각도까지", string.Join(" ", Asked(c)),
            Asked(c).SequenceEqual(["lastentries=500", "structured=1", "units=1"]) && LogText(c)[^1].Contains("CRON[3301]: (root)"));

        Click(c, "Nh_LogErrors");
        c.WaitFor(() => LogText(c).Length < 20);
        c.Pump(300);
        c.Shot("journal-errors");
        var lines = Visible<LogLine>(c).ToList();
        c.Check("오류만", "서버가 거르고 빨갛게 · 여러 줄 기록은 이어서", $"{string.Join(" ", Asked(c))} · {string.Join(" / ", LogText(c).Skip(3).Take(3))}",
            Asked(c).Contains("priority=3") && lines.All(l => ReferenceEquals(l.Foreground, Application.Current!.FindResource("BrushErr")))
            && LogText(c).Any(l => l.Contains("EXT4-fs error")) && LogText(c).Contains("    check the network"));

        Click(c, "Nh_LogWarnings");
        c.WaitFor(() => LogText(c).Any(l => l.Contains("not online")));
        c.Check("경고 이상", "경고는 노랗게", string.Join(" ", Asked(c)),
            Asked(c).Contains("priority=4") && Visible<LogLine>(c).Any(l => ReferenceEquals(l.Foreground, Application.Current!.FindResource("BrushWarn"))));

        Click(c, "Cluster_FilterAll");
        OpenConditions(c);
        var unit = Visible<ComboBox>(c).First(box => box.Items.Contains("pvedaemon.service"));
        unit.SelectedItem = "pvedaemon.service";
        c.WaitFor(() => LogText(c).All(l => l.Contains("pvedaemon")) && LogText(c).Length > 0);
        c.Pump(300);
        c.Shot("journal-unit");
        c.Check("서비스 고르기", "서버가 준 이름에서 골라 그 서비스만", $"{unit.Items.Count}개 · {LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            Asked(c).Contains("unit=pvedaemon.service") && !Asked(c).Contains("units=1") && LogText(c).Length > 250);

        // 거른 채로도 새 줄과 옛 줄을 잇는다
        c.Fake("syslog_extra=8");
        await c.Wait(Visible<LogTab>(c).First().ReloadAsync());
        c.Check("거른 채 이어 받기", "조건을 함께 보냄", string.Join(" ", Asked(c)),
            Asked(c).Contains("unit=pvedaemon.service") && Asked(c).Any(q => q.StartsWith("startcursor=")));
        c.Fake("syslog_extra=0");

        unit.SelectedIndex = 0;
        Type(c, Visible<TextBox>(c).First(box => box.PlaceholderText == L.T("Nh_LogProgram")), "pve*");
        c.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        c.WaitFor(() => Asked(c).Contains("service=pve*"));
        c.Pump(300);
        c.Check("프로그램 이름", "pve 로 시작하는 것만", string.Join(" ", Asked(c)), LogText(c).Length >= 500 && LogText(c).All(l => l.Contains(" pve") || l.StartsWith("    ")));
        Click(c, "Nh_LogKernelOnly");
        c.WaitFor(() => LogText(c).Length == 1);
        c.Shot("journal-kernel");
        c.Check("커널 기록만", "다른 조건은 보내지 않음", $"{string.Join(" ", Asked(c))} · {string.Join(" / ", LogText(c))}",
            Asked(c).Contains("kernel=1") && !Asked(c).Any(q => q.StartsWith("service=")) && LogText(c).Single().Contains("kernel: EXT4"));
        PickPeriod(c, "Nh_LogToday");
        var reads = LogReads(c);
        Click(c, "Tables_ClearConditions");
        c.WaitFor(() => LogText(c).Length > 499);
        c.Pump(300);
        c.Check("여러 조건 지우기", "한 번만 다시 읽음", $"{LogReads(c) - reads}번", LogReads(c) == reads + 1);
        await ReadOlderAsync(c, "endcursor", 1002);

        // 답이 오기 전에 조건을 바꾸면 그 답은 버린다 — 첫 답이 온 뒤에 청하는 것도 이름을 함께 청해야 한다
        await HomeAsync(c, home);
        c.Fake("syslog_hold=all");
        await OpenNodeAsync(c, "pve1", "NodeTab_Syslog");
        Click(c, "Nh_LogWarnings");
        c.Fake("syslog_hold=4");
        c.Pump(500);
        Click(c, "Nh_LogErrors");
        c.Fake("syslog_hold=");
        c.WaitFor(() => LogText(c).Length > 0);
        c.Pump(300);
        OpenConditions(c);
        var names = Visible<ComboBox>(c).First(box => box.Items.Contains(L.T("Nh_LogAllServices"))).Items;
        c.Shot("journal-slow");
        c.Check("답을 기다리다 등급을 잇따라 바꾸면", "서비스 이름을 다시 청해 채움", $"이름 {names.Count}개 · {string.Join(" ", Asked(c))}",
            names.Contains("pvedaemon.service") && Asked(c).Contains("priority=3") && Asked(c).Contains("units=1"));
        await SetVersionAsync(c, "9.0.10");
    }

    private static async Task FirewallLogAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenNodeAsync(c, "pve1", "GuestTab_Firewall");
        Click(c, "DcFirewall_Log");
        c.WaitFor(() => LogText(c).Length == 500);
        c.Pump(300);
        c.Shot("firewall-log");

        c.Fake("fw_log_fail=1");
        var reads = LogReads(c);
        ScrollLog(c, 0);
        c.Pump(1000);
        c.Check("옛 줄을 읽지 못하면", "까닭을 알리고 되풀이해 묻지 않음", $"{LogReads(c) - reads}번 · {LogStatus(c)}",
            LogReads(c) == reads + 1 && LogStatus(c).Contains("unable to open file") && LogText(c).Length == 500);
        c.Fake("fw_log_fail=0");
        await ReadOlderAsync(c, "start", 1000);

        c.Fake("fw_log_extra=3");
        await c.Wait(Visible<LogTab>(c).First().ReloadAsync());
        c.Check("새 방화벽 기록", "다음 줄부터 청해 붙임", $"{LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            LogText(c).Length == 1003 && Asked(c).Contains("start=1200") && LogText(c)[^1].Contains("SPT=41202"));

        c.Fake("fw_log_rotated=20");
        await c.Wait(Visible<LogTab>(c).First().ReloadAsync());
        c.Pump(300);
        c.Check("로그 파일이 바뀌면", "처음부터 다시 읽음", $"{LogText(c).Length}줄", LogText(c).Length == 20);
        c.Fake("fw_log_rotated=0");
        c.Fake("fw_log_extra=0");

        OpenConditions(c);
        PickPeriod(c, "Nh_LogHour");
        c.WaitFor(() => LogText(c).Length > 400);
        c.Pump(300);
        c.Shot("firewall-log-hour");
        c.Check("최근 1시간의 방화벽 기록", "since 로 청해 마지막 500줄", $"{LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            LogText(c).Length == 500 && Asked(c).Any(q => q.StartsWith("since=")) && Asked(c).Any(q => q.StartsWith("start=")));
        var since = Asked(c).First(q => q.StartsWith("since="));
        c.Pump(1100);
        ScrollLog(c, 0);
        c.WaitFor(() => LogText(c).Length > 500);
        c.Check("그 기간의 옛 줄", "처음 읽은 기간 그대로 이어 겹치지 않음", $"{LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            Asked(c).Contains(since) && LogText(c).Distinct().Count() == LogText(c).Length);

        Click(c, "Nh_LogBlocked");
        c.WaitFor(() => LogText(c).Length > 0 && !LogText(c).Any(l => l.Contains("ACCEPT")));
        c.Pump(300);
        c.Check("DROP·REJECT만", "허용한 기록은 빼고 최신 줄부터", $"{LogText(c).Length}줄 · 따라가기 {Visible<LogView>(c).First().IsFollowingTail}",
            LogText(c).All(l => l.Contains("DROP:")) && LogText(c).Length == 400 && Visible<LogView>(c).First().IsFollowingTail);

        Click(c, "Tables_ClearConditions");
        Click(c, "Cluster_FilterAll");
        c.WaitFor(() => LogText(c).Any(l => l.Contains("ACCEPT")));
        c.Fake("fw_log_fail=1");
        Click(c, "Nh_LogBlocked");
        c.Pump(500);
        c.Fake("fw_log_fail=0");
        await c.Wait(Visible<LogTab>(c).First().ReloadAsync());
        c.Pump(300);
        ScrollLog(c, 0);
        c.WaitFor(() => LogText(c).Length > 400);
        c.Check("조건을 바꾸다 실패한 뒤", "다시 읽으면 고른 조건의 줄만 · 옛 줄도 이어짐", $"{LogText(c).Length}줄",
            LogText(c).Length == 960 && LogText(c).All(l => l.Contains("DROP:")));

        c.Fake("fw_log_quiet=1");
        Click(c, "Cluster_FilterAll");
        c.WaitFor(() => LogText(c).Any(l => l.Contains("ACCEPT")));
        c.Fake("fw_log_delay_ms=300");
        Click(c, "Nh_LogBlocked");
        c.WaitFor(() => Asked(c).Contains("limit=700"));
        c.Check("찾는 동안", "없다고 하지 않음", $"{LogText(c).Length}줄", HasText(c, "StorageGraph_Loading") && !HasText(c, "Nh_LogEmpty"));
        c.Fake("fw_log_fail=1");
        c.WaitFor(() => LogStatus(c).Contains("unable to open file"));
        var shown = LogText(c).Length;
        c.Fake("fw_log_fail=0");
        c.Fake("fw_log_delay_ms=0");
        await c.Wait(Visible<LogTab>(c).First().ReloadAsync());
        c.WaitFor(() => LogText(c).Length == 2);
        c.Check("막은 기록이 드물면", "화면이 찰 때까지 옛 줄을 이어 읽음 · 실패했으면 다음에 읽을 때 이어서",
            $"{shown} → {LogText(c).Length}줄 · {string.Join(" ", Asked(c))}",
            shown == 0 && LogText(c).Length == 2 && LogText(c).All(l => l.Contains("DROP:")) && Asked(c).Contains("limit=700"));

        c.Fake("fw_log_extra=60000");
        c.Fake("fw_log_delay_ms=150");
        Click(c, "Cluster_FilterAll");
        c.WaitFor(() => LogText(c).Any(l => l.Contains("ACCEPT")));
        reads = LogReads(c);
        Click(c, "Nh_LogBlocked");
        c.WaitFor(() => LogReads(c) > reads + 2);
        await HomeAsync(c, home);
        c.Pump(500);
        var left = LogReads(c);
        c.Pump(1000);
        c.Check("이어 읽는 중에 떠나면", "더 묻지 않음", $"떠날 때까지 {left - reads}번 · 그 뒤 {LogReads(c) - left}번", LogReads(c) == left);
        c.Fake("fw_log_delay_ms=0");
        c.Fake("fw_log_extra=0");
        c.Fake("fw_log_quiet=0");

        await SetVersionAsync(c, "8.0.4");
        await OpenNodeAsync(c, "pve1", "GuestTab_Firewall");
        Click(c, "DcFirewall_Log");
        c.WaitFor(() => LogText(c).Length == 500);
        c.Check("8.0 서버", "모르는 기간은 두지 않음", $"고르는 칸 {Visible<ComboBox>(c).Count()}개", !Visible<ComboBox>(c).Any() && !HasButton(c, "Tables_Conditions"));
        await SetVersionAsync(c, "9.0.10");

        await HomeAsync(c, home);
        await OpenNodeAsAsync(c, "pve1", "GuestTab_Firewall", "Sys.Audit");
        c.Check("로그 권한이 없는 사용자", "방화벽 로그 탭이 없음", string.Join(" · ", SubTabNames(c)),
            SubTabNames(c).Contains(L.T("GuestTab_Options")) && !SubTabNames(c).Contains(L.T("DcFirewall_Log")));
        await HomeAsync(c, home);
        await OpenNodeAsAsync(c, "pve1", "DcTab_Ceph", "Sys.Audit");
        c.WaitFor(() => SubTabNames(c).Contains(L.T("CephTab_Osd")));
        c.Check("Ceph 로그도", "탭이 없음", string.Join(" · ", SubTabNames(c)), !SubTabNames(c).Contains(L.T("DcFirewall_Log")));
        await HomeAsync(c, home);
        await OpenNodeAsAsync(c, "pve1", "NodeTab_Network", "Sys.Audit");
        await HomeAsync(c, home);
        var tabs = UiTabs(c, "Sys.Audit");
        c.Check("시스템 로그 탭", "Sys.Syslog 가 있을 때만", string.Join(" ", tabs), !tabs.Contains("syslog") && UiTabs(c, "Sys.Syslog").Contains("syslog"));
    }

    // ------------------------------------------------------------ 도우미

    internal static string[] LogText(CheckContext c) =>
        Visible<LogView>(c).FirstOrDefault()?.Text is { Length: > 0 } text ? text.ReplaceLineEndings("\n").Split('\n') : [];

    /// <summary>서버가 마지막으로 받은 로그 조건.</summary>
    private static List<string> Asked(CheckContext c)
    {
        var read = c.Session.Api.GetObjectAsync("__fake/log_query");
        c.WaitFor(() => read.IsCompleted);
        return read.Result.Select(p => $"{p.Key}={p.Value}").ToList();
    }

    /// <summary>서버에 로그를 청한 횟수.</summary>
    private static int LogReads(CheckContext c)
    {
        var read = c.Session.Api.GetObjectAsync("__fake/log_reads");
        c.WaitFor(() => read.IsCompleted);
        return int.Parse(read.Result["count"]);
    }

    private static string LogStatus(CheckContext c) =>
        ((DockPanel)Visible<LogTab>(c).First().Content!).Children.OfType<TextBlock>().First(t => DockPanel.GetDock(t) == Dock.Bottom).Text ?? "";

    private static long Epoch(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds();

    private static void OpenConditions(CheckContext c)
    {
        if (!c.Desktop && !Visible<ComboBox>(c).Any()) Click(c, "Tables_Conditions");
    }

    private static void PickPeriod(CheckContext c, string key)
    {
        Visible<ComboBox>(c).First(box => box.Items.Contains(L.T("Nh_LogHour"))).SelectedItem = L.T(key);
        c.Pump(300);
    }

    private static ScrollViewer LogScroll(CheckContext c) =>
        Visible<LogView>(c).First().GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is ItemsControl);

    private static void ScrollLog(CheckContext c, double y)
    {
        LogScroll(c).Offset = new Vector(0, y);
        c.Pump(200);
    }

    /// <summary>위로 올려 옛 줄을 읽게 하고, 읽던 줄이 화면의 같은 자리에 있는지 본다.</summary>
    private static async Task ReadOlderAsync(CheckContext c, string cursor, int lines)
    {
        await Task.CompletedTask;
        var scroll = LogScroll(c);
        ScrollLog(c, scroll.Viewport.Height * 2);
        var before = LogText(c).Length;
        scroll.Offset = new Vector(0, 40);
        scroll.UpdateLayout();
        var reading = First();
        c.WaitFor(() => LogText(c).Length > before);
        c.Pump(300);
        var after = First();
        c.Shot("log-older");
        c.Check("위로 올리면 옛 줄", "앞에 붙고 읽던 줄은 그 자리", $"{before} → {LogText(c).Length}줄 · {Math.Abs(after.Y - reading.Y):0.0}px · {string.Join(" ", Asked(c))}",
            LogText(c).Length == lines && Asked(c).Any(q => q.StartsWith(cursor + "=")) && after.Text == reading.Text && Math.Abs(after.Y - reading.Y) < 2);

        (string? Text, double Y) First() =>
            Visible<LogLine>(c).Select(l => (l.Text, l.TranslatePoint(default, scroll)!.Value.Y)).Where(l => l.Y >= 0).MinBy(l => l.Y);
    }

    internal static async Task SetVersionAsync(CheckContext c, string version)
    {
        c.Fake("pve_version=" + version);
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    private static bool HasRadio(CheckContext c, string key) => Visible<RadioButton>(c).Any(b => LabelOf(b) == L.T(key));
}
