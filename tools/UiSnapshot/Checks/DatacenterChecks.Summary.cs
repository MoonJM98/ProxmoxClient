using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Datacenter;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    /// <summary>데이터센터 요약 — VM·CT 수, 노드의 주소와 구독, 클러스터 ID, 합계에 넣을 저장소.</summary>
    private static async Task SummaryAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await UseVersionAsync(c, "9.3.1");
        c.Fake("node_level=pve1:b");
        await OpenDatacenterAsync(c, "GuestTab_Summary");
        var model = (ClusterSummaryViewModel)Visible<ClusterSummaryView>(c).First().DataContext!;
        c.WaitFor(() => model.ClusterId is not null);
        c.Pump(300);
        c.Shot("summary");
        var guests = model.Tiles[1].Detail;
        c.Check("요약 — 게스트", "VM 과 CT 를 나눠 셈", guests.Replace("\n", " / "), guests == string.Join("\n",
            L.T("Dc2_KindRunning", "VM", 2) + L.T("Dc2_AndStopped", 1) + L.T("Main2_AndTemplates", 1), L.T("Dc2_KindRunning", "CT", 1)));
        var nodes = string.Join(" / ", model.Nodes.Select(n => $"{n.Node.Node} {n.Detail}"));
        c.Check("요약 — 노드", "주소와 구독이 보이고, 서로 다르면 흐린 안내", $"{nodes} · {model.NodeNote}",
            nodes == $"pve1 192.168.10.11 · {L.T("Dc2_Subscription", "Basic")} / pve2 192.168.10.12 · {L.T("Dc2_NoSubscription")}"
            && HasText(c, "Dc2_MixedSubscription"));

        Click(c, "Common_Copy");
        c.WaitFor(() => Dialogs(c).Length > 0);
        c.Check("요약 — 클러스터 ID", "보이고 복사됨", $"{model.ClusterId} · {Dialogs(c)}",
            Texts(c).Contains("ID 8d3c1f0a6b2e4c5d") && Dialogs(c) == L.T("Common_Copied"));

        var whole = model.Tiles[4];
        Click(c, "Dc2_Choose");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        Visible<CheckBox>(c).First(box => LabelOf(box).Contains("nas (pve2)")).IsChecked = false;
        c.Pump(200);
        c.Shot("summary-storages");
        Click(c, "Common_Ok");
        c.WaitFor(() => model.Tiles[4] != whole);
        c.Pump(300);
        c.Shot("summary-counted");
        var saved = GuestListStore.Load(c.Session.Profile.Id).UncountedStorages;
        c.Check("요약 — 저장소 합계", "뺀 저장소를 세지 않고 그렇게 보임, 이 기기에 저장", $"{whole.Value} → {model.Tiles[4].Value} · {model.Tiles[4].Detail.Replace("\n", " / ")}",
            model.Tiles[4].Detail.EndsWith(L.T("Dc2_CountedOf", 3, 2), StringComparison.Ordinal) && saved is ["storage/pve2/nas"]);

        c.Session.UncountedStorages = [];
        c.Fake("node_level=-");
        await HomeAsync(c, home);

        c.Fake("cluster_status_fail=1");
        await OpenDatacenterAsync(c, "GuestTab_Summary");
        var hidden = (ClusterSummaryViewModel)Visible<ClusterSummaryView>(c).First().DataContext!;
        c.WaitFor(() => hidden.IsLoaded);
        c.Pump(300);
        c.Shot("summary-no-status");
        var unknown = $"{hidden.Name} · {hidden.Quorum?.Name}";
        c.Fake("cluster_status_fail=0");
        await c.Wait(hidden.RefreshAsync());
        var known = $"{hidden.Name} · {hidden.Quorum?.Name}";
        c.Fake("cluster_status_fail=1");
        await c.Wait(hidden.RefreshAsync());
        c.Fake("cluster_status_fail=0");
        c.Check("요약 — 클러스터 상태를 못 읽음", "'묶이지 않은 서버'라고 하지 않고, 읽은 적이 있으면 그것을 그대로", $"{unknown} → {known} → {hidden.Name} · {hidden.Quorum?.Name}",
            unknown == $"{c.Session.DisplayName} · " && known.EndsWith(L.T("Tables_Quorate"), StringComparison.Ordinal) && known == $"{hidden.Name} · {hidden.Quorum?.Name}");
        await HomeAsync(c, home);
        await UseVersionAsync(c, "9.0.10");
        await OpenDatacenterAsync(c, "GuestTab_Summary");
        var older = (ClusterSummaryViewModel)Visible<ClusterSummaryView>(c).First().DataContext!;
        c.WaitFor(() => older.IsLoaded);
        c.Check("9.2 전의 요약", "ID 도 구독 안내도 없음", "", older.ClusterId is null && older.NodeNote is null && !HasText(c, "Common_Copy"));
        await HomeAsync(c, home);
    }

    /// <summary>클러스터 로그 — 시각은 초까지, 경고·오류만 골라 본다. 프로세스 번호는 휴대폰이면 상세에만.</summary>
    private static async Task LogAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "ClusterLog_Tab");
        c.WaitFor(() => HasText(c, "Dc2_LogErrors") && Rows(c) == 6);
        c.Pump(300);
        c.Shot("log");
        var first = string.Join(" · ", RowText(c, "[status] crit: cpg_send_message failed: 6"));
        c.Check("클러스터 로그", "맨 위 줄의 시각에 초가 있고, 경고도 우리말 · 프로세스 번호는 PC 만 줄에 보임", first,
            System.Text.RegularExpressions.Regex.IsMatch(first, @"\d{2}:\d{2}:\d{2}") && first.Contains("981") == c.Desktop
            && HasText(c, "Tables_State_warning"));
        Click(c, "Dc2_LogWarnings");
        var warnings = Rows(c);
        Click(c, "Dc2_LogErrors");
        c.Shot("log-errors");
        c.Check("클러스터 로그 — 골라 보기", "경고 이상은 두 줄, 오류만은 한 줄", $"{warnings} · {Rows(c)}", warnings == 2 && Rows(c) == 1);
        Click(c, "Cluster_FilterAll");
        c.Check("클러스터 로그 — 전체", "다시 모두 보임", $"{Rows(c)}", Rows(c) == 6);
    }

    /// <summary>표에 보이는 줄 수 — 로그의 시각이 든 칸으로 센다.</summary>
    private static int Rows(CheckContext c) => TextBlocks(c).Count(t => System.Text.RegularExpressions.Regex.IsMatch(t.Text ?? "", @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}"));
}
