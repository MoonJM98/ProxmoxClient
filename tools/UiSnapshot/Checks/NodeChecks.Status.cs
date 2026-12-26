using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Node;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드 상태 — PC 메인의 노드 탭, 휴대폰 노드 화면, 노드 관리의 요약.</summary>
public static partial class NodeChecks
{
    private static async Task StatusAsync(CheckContext c)
    {
        await ShowNodeAsync(c, "pve1");
        c.WaitFor(() => StatusLines(c).Length > 5);
        c.Pump(300);
        c.Shot("status");
        c.Check("노드 상태", "IO 지연·버전·부팅 방식까지", StatusLines(c),
            StatusLines(c).Contains(L.T("Nh_IoWait") + " 3.4%") && StatusLines(c).Contains(L.T("Nh_PveVersion") + " 9.0.10")
            && StatusLines(c).Contains("6.14.8-2-pve") && !StatusLines(c).Contains("PREEMPT") && StatusLines(c).Contains("UEFI · " + L.T("Nh_SecureBoot"))
            && StatusLines(c).Contains("2 GiB") && StatusLines(c).Contains("EPYC"));

        var copied = new List<string?>();
        foreach (var copy in Visible<Button>(c).Where(b => b.DataContext is NodeInfoLine).ToList())
        {
            ClickAt(c, copy);
            copied.Add(await ClipboardAsync(c));
        }

        c.Check("노드 정보의 [복사]", "CPU · 커널 · PVE 버전", string.Join(" | ", copied), copied.SequenceEqual(["AMD EPYC 7302P 16-Core Processor", "6.14.8-2-pve", "9.0.10"]));

        await LeaveNodeAsync(c);
        c.Fake("old_node_status=1");
        await ShowNodeAsync(c, "pve2");
        c.WaitFor(() => StatusLines(c).Contains("6.14.8"));
        c.Pump(300);
        c.Shot("status-old");
        c.Fake("old_node_status=0");
        c.Check("옛 서버", "없는 값은 줄도 없음", StatusLines(c),
            StatusLines(c).Contains("6.14.8") && !new[] { "Nh_IoWait", "Nh_PveVersion", "Nh_BootMode", "Nh_KsmShared" }.Any(key => StatusLines(c).Contains(L.T(key))));

        await LeaveNodeAsync(c);
        await OpenNodeAsync(c, "pve2", "GuestTab_Summary");
        c.WaitFor(() => StatusLines(c).Contains(L.T("Nh_LegacyBios")));
        c.Shot("status-summary");
        c.Check("노드 관리의 요약", "같은 값 · KSM 이 없으면 숨김", StatusLines(c),
            StatusLines(c).Contains(L.T("Nh_IoWait")) && StatusLines(c).Contains(L.T("Nh_LegacyBios")) && !StatusLines(c).Contains(L.T("Nh_KsmShared")));
        c.WaitFor(() => Graphs().Count > 0);
        c.Pump(300);
        c.Shot("status-summary-graphs");
        c.Check("노드 관리의 그래프", "메인의 노드 탭과 같은 그래프", string.Join(" · ", Graphs()), Graphs().SequenceEqual(["CPU", L.T("MainWindow_19"), L.T("Graph_Network")]));

        c.Fake("report_fail=1");
        Click(c, "NodeReport_Action");
        c.WaitFor(() => Shows(c, "got timeout"));
        c.Fake("report_fail=0");
        c.Fake("old_node_status=1");
        await c.Wait(AppServices.Navigator.PushViewAsync("다른 화면", new Border()));
        await BackAsync(c); // 돌아오면 상태를 새로 읽는다
        c.WaitFor(() => !StatusLines(c).Contains(L.T("Nh_IoWait")));
        c.Shot("status-report-failed");
        c.Check("시스템 보고서 실패", "상태를 새로 읽어도 까닭이 남음", string.Join(" ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("timeout") == true)),
            !StatusLines(c).Contains(L.T("Nh_IoWait")) && Shows(c, "got timeout"));
        c.Fake("old_node_status=0");
        HardwareChecks.Tick(c);
        c.Check("앱으로 돌아오면", "요약을 바로 다시 읽음", StatusLines(c), StatusLines(c).Contains(L.T("Nh_IoWait")));

        var summary = c.Nav.CurrentPage;
        Click(c, "NodeReport_Action");
        c.WaitFor(() => c.Nav.CurrentPage != summary);
        c.Pump(300);
        await BackAsync(c);
        c.Check("다시 만든 시스템 보고서", "앞의 실패가 남지 않음", $"실패 글 {Shows(c, "got timeout")}", c.Nav.CurrentPage == summary && !Shows(c, "got timeout"));

        List<string?> Graphs() => Visible<GraphLine>(c).Select(graph => graph.Title).ToList();
    }

    /// <summary>PC 는 메인 화면의 노드 탭, 휴대폰은 노드 화면.</summary>
    internal static async Task ShowNodeAsync(CheckContext c, string node)
    {
        if (c.Main is { } main)
        {
            main.NavIndex = 1;
            main.SelectedNode = main.Nodes.First(n => n.Node == node);
        }
        else
            await c.Wait(AppServices.Navigator.PushAsync(new NodeDetailViewModel(c.Session, c.Cluster.Nodes.First(n => n.Node == node),
                c.Cluster.Guests.Where(g => g.Node == node).ToList())));

        c.Pump(500);
    }

    private static async Task LeaveNodeAsync(CheckContext c)
    {
        if (c.Main is null) await BackAsync(c);
    }

    private static string StatusLines(CheckContext c)
    {
        var view = Visible<NodeStatusView>(c).FirstOrDefault();
        return view is null ? "" : string.Join(" ", TextBlocks(c).Where(t => Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(view, t)).Select(t => t.Text));
    }
}
