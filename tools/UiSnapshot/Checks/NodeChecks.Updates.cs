using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>업데이트와 APT 저장소 — 업데이트를 받지 못하는 설정을 알리는지, 권한에 맞는 것만 보이는지.</summary>
public static partial class NodeChecks
{
    private static async Task UpdatesAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenNodeAsync(c, "pve1", "NodeTab_Updates");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "libc6"));
        c.Pump(300);
        c.Shot("updates");
        c.Check("저장소가 멀쩡하면", "안내 없음", Notice(c), Notice(c).Length == 0);
        const string kernel = "proxmox-kernel-6.17.4-1-pve-signed";
        var packages = c.Desktop
            ? RowTexts(c, "pve-manager", kernel).Select(row => string.Join(" | ", row.Take(4))).ToList()
            : [CardText(c, "pve-manager"), CardText(c, kernel)];
        c.Check("받을 패키지", "휴대폰 카드도 지금 → 새 버전", string.Join(" / ", packages), packages.SequenceEqual(c.Desktop
            ? ["pve-manager | 9.0.10 | 9.0.11 | Proxmox VE management tools", $"{kernel} |  | 6.17.4-1 | Proxmox Kernel Image (signed)"]
            : ["pve-manager 9.0.10 → 9.0.11", $"{kernel} {L.T("Nh_NewPackage", "6.17.4-1")}"]));

        // 구독 없이 기업용 저장소
        await HomeAsync(c, home);
        c.Fake("no_subscription=1");
        await OpenNodeAsync(c, "pve1", "NodeTab_Updates");
        c.WaitFor(() => Notice(c).Length > 0);
        c.Pump(300);
        c.Shot("updates-no-subscription");
        c.Check("구독 없는 기업용 저장소", "업데이트 화면 위에 알림", Notice(c), Notice(c) == L.T("Nh_AptNeedsSubscription", ""));

        Click(c, "Nh_AptShowRepositories");
        c.WaitFor(() => HasText(c, "Nh_RepoNeedsSubscription"));
        c.Pump(300);
        c.Shot("repositories");
        c.Check("[저장소 보기]", "저장소 하위 탭으로 · 그 줄에 까닭", $"{Notice(c)} · {OnChip(c)}",
            OnChip(c) == L.T("NodeApt_Repositories") && HasText(c, "Nh_RepoNeedsSubscription"));

        RowAction(c, "enterprise.proxmox.com", "NodeApt_Toggle");
        Confirm(c);
        c.WaitFor(() => Notice(c) == L.T("Nh_AptNoRepository"));
        c.Pump(300);
        c.Shot("repositories-none");
        c.Check("기업용을 끄면", "받을 저장소가 없다고 붉게", $"{Notice(c)} · {Text(Requests(c).Last())[..60]}",
            Notice(c) == L.T("Nh_AptNoRepository") && Text(Requests(c).Last()).Contains("index=0 enabled=0 digest="));

        Click(c, "NodeApt_AddStandard");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        c.Pump(300);
        Combo(c, "NodeApt_Repository").SelectedItem = "Enterprise";
        c.Pump(200);
        var off = HasText(c, "Nh_RepoNowOff") && HasText(c, "Nh_RepoAboutEnterprise");
        Combo(c, "NodeApt_Repository").SelectedItem = "No-Subscription";
        c.Pump(200);
        c.Shot("repository-add");
        c.Check("표준 저장소 추가", "고른 것의 지금 상태와 쓰임새", $"기업용 꺼짐 {off} · 무구독 없음 {HasText(c, "Nh_RepoNowMissing")}",
            off && HasText(c, "Nh_RepoNowMissing") && HasText(c, "Nh_RepoAboutFree") && !HasText(c, "Nh_RepoNowOff") && !HasText(c, "Nh_RepoAboutTest"));
        var sent = Text(Send(c));
        c.WaitFor(() => HasText(c, "Nh_RepoNotForProduction"));
        c.Pump(300);
        c.Shot("repositories-free");
        c.Check("무구독 저장소를 쓰면", "저장소 화면에서만 권하지 않는다고 알림", $"{sent[..60]} · {Notice(c)}",
            sent.StartsWith("PUT /nodes/pve1/apt/repositories handle=no-subscription digest=") && Notice(c) == L.T("Nh_AptFree", ""));
        ClickAt(c, Visible<RadioButton>(c).First(r => LabelOf(r) == L.T("NodeTab_Updates")));
        await c.Wait(Visible<TableTab>(c).First().ReloadAsync());
        c.Pump(500);
        c.Check("업데이트 화면", "받고 있으므로 안내가 사라짐", Notice(c), Notice(c).Length == 0);

        // 서버가 찾은 문제
        await HomeAsync(c, home);
        c.Fake("apt_error=1&apt_old_suite=1");
        await OpenNodeAsync(c, "pve1", "GuestTab_Summary");
        c.WaitFor(() => Notice(c).Length > 0);
        c.Pump(300);
        c.Shot("summary-repositories");
        c.Check("노드 요약", "읽지 못한 파일과 서버의 경고를 그대로", Notice(c).Replace("\n", " / "),
            Notice(c).Contains("extra.list: line 3: malformed entry") && Notice(c).Contains("debian.sources: old suite 'bookworm' configured!"));
        Click(c, "Nh_AptShowRepositories");
        c.WaitFor(() => HasText(c, "Nh_RepoCheck"));
        c.Pump(300);
        c.Shot("repositories-problems");
        c.Check("요약의 [저장소 보기]", "업데이트 탭의 저장소로", OnChip(c), OnChip(c) == L.T("NodeApt_Repositories") && HasText(c, "Nh_RepoCheck"));
        c.Fake("apt_error=0&apt_old_suite=0&no_subscription=0");

        // 권한
        await HomeAsync(c, home);
        await OpenNodeAsAsync(c, "pve1", "NodeTab_Updates", "Sys.Audit");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("deb.debian.org") == true));
        c.Pump(300);
        c.Shot("updates-reader");
        c.Check("9.0 에서 볼 권한만", "저장소만 보이고 바꾸는 단추는 없음", $"{string.Join(" ", Chips(c))} · 추가 {HasButton(c, "NodeApt_AddStandard")}",
            Chips(c).SequenceEqual([L.T("NodeApt_Repositories")]) && !HasButton(c, "NodeApt_AddStandard") && !HasButton(c, "NodeApt_Toggle"));

        await HomeAsync(c, home);
        await SetVersionAsync(c, "9.3.1");
        await OpenNodeAsAsync(c, "pve1", "NodeTab_Updates", "Sys.Audit");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "libc6"));
        c.Pump(300);
        c.Shot("updates-reader-9.3");
        c.Check("9.3 에서 볼 권한만", "업데이트 목록과 버전은 보이고 새로 받기·업그레이드는 없음", string.Join(" ", Chips(c)),
            Chips(c).Count == 2 && HasButton(c, "NodeApt_Versions") && !HasButton(c, "NodeUpdates_RefreshRepo")
            && !HasButton(c, "NodeApt_Changelog") && !HasButton(c, "NodeApt_Upgrade"));
        await SetVersionAsync(c, "9.0.10");

        c.Check("권한이 없으면", "업데이트 탭도 없음", string.Join(" ", UiTabs(c, "Sys.Console")), !UiTabs(c, "Sys.Console").Contains("updates"));
    }

    private static string Notice(CheckContext c) => Visible<NoticeBar>(c).FirstOrDefault()?.Text ?? "";

    private static List<string> Chips(CheckContext c) => Visible<RadioButton>(c).Select(LabelOf).ToList();

    private static string OnChip(CheckContext c) => LabelOf(Visible<RadioButton>(c).First(r => r.IsChecked == true));

    /// <summary>글이 든 줄을 골라 작업을 누른다 — 휴대폰은 카드를 누르면 뜨는 시트에서.</summary>
    private static void RowAction(CheckContext c, string text, string actionKey)
    {
        ClickAt(c, TextBlocks(c).First(t => t.Text?.Contains(text) == true));
        c.Pump(300);
        ClearRequests(c);
        if (c.Desktop) TableAction(c, actionKey);
        else Click(c, actionKey);
    }
}
