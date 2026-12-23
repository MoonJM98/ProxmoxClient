using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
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
