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
        c.Check("밖에 보이는 단추", "[업그레이드]는 휴대폰에서도 '더 보기'에 숨지 않음", "", HasText(c, "NodeApt_Upgrade"));
        const string kernel = "proxmox-kernel-6.17.4-1-pve-signed";
        var packages = c.Desktop
            ? RowTexts(c, "pve-manager", kernel).Select(row => string.Join(" | ", row.Take(4))).ToList()
            : [CardText(c, "pve-manager"), CardText(c, kernel)];
        c.Check("받을 패키지", "휴대폰 카드도 지금 → 새 버전", string.Join(" / ", packages), packages.SequenceEqual(c.Desktop
            ? ["pve-manager | 9.0.10 | 9.0.11 | Proxmox VE management tools", $"{kernel} |  | 6.17.4-1 | Proxmox Kernel Image (signed)"]
            : ["pve-manager 9.0.10 → 9.0.11", $"{kernel} {L.T("Nh_NewPackage", "6.17.4-1")}"]));

        await PackageVersionsAsync(c);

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
        c.Check("[저장소 보기]", "저장소 하위 탭으로 · 그 줄에 까닭", $"{Notice(c)} · {OnSubTab(c)}",
            OnSubTab(c) == L.T("NodeApt_Repositories") && HasText(c, "Nh_RepoNeedsSubscription"));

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
        ClickAt(c, SubTab(c, "NodeTab_Updates"));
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
        c.Check("요약의 [저장소 보기]", "업데이트 탭의 저장소로", OnSubTab(c), OnSubTab(c) == L.T("NodeApt_Repositories") && HasText(c, "Nh_RepoCheck"));
        c.Fake("apt_error=0&apt_old_suite=0&no_subscription=0");

        // 권한
        await HomeAsync(c, home);
        await OpenNodeAsAsync(c, "pve1", "NodeTab_Updates", "Sys.Audit");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("deb.debian.org") == true));
        c.Pump(300);
        c.Shot("updates-reader");
        c.Check("9.0 에서 볼 권한만", "저장소만 보이고, 바꾸는 단추는 까닭을 알리며 꺼짐", $"{string.Join(" ", SubTabNames(c))} · {WhyOff(c, "NodeApt_AddStandard")}",
            SubTabNames(c).SequenceEqual([L.T("NodeApt_Repositories")]) && WhyOff(c, "NodeApt_AddStandard") == Needs("Sys.Modify"));

        await HomeAsync(c, home);
        await PrivilegeChecks.SignInAsync(c, "alice@pve", "Sys.Audit,Sys.Modify,Sys.Console");
        await OpenNodeAsync(c, "pve1", "NodeTab_Updates");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "libc6"));
        c.Pump(300);
        c.Shot("updates-not-root");
        c.Check("root@pam 이 아닌 관리자", "[업그레이드]는 까닭을 알리며 꺼지고, 목록은 새로 받을 수 있음", $"{WhyOff(c, "NodeApt_Upgrade")} · {WhyOff(c, "NodeUpdates_RefreshRepo")}",
            WhyOff(c, "NodeApt_Upgrade").Contains(Needs("root@pam")) && WhyOff(c, "NodeUpdates_RefreshRepo") == "켜짐" && HasText(c, "NodeUpdates_RefreshRepo"));
        await PrivilegeChecks.SignInAsync(c, "root@pam", "0");

        await HomeAsync(c, home);
        await SetVersionAsync(c, "9.3.1");
        await OpenNodeAsAsync(c, "pve1", "NodeTab_Updates", "Sys.Audit");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "libc6"));
        c.Pump(300);
        c.Shot("updates-reader-9.3");
        c.Check("9.3 에서 볼 권한만", "업데이트 목록·버전·이력은 보이고, 새로 받기는 까닭을 알리며 꺼짐", $"{string.Join(" ", SubTabNames(c))} · {WhyOff(c, "NodeUpdates_RefreshRepo")} · {WhyOff(c, "NodeApt_Versions")}",
            SubTabNames(c).Count == 3 && WhyOff(c, "NodeUpdates_RefreshRepo").StartsWith(Needs("Sys.Modify")) && WhyOff(c, "NodeApt_Versions") == "켜짐");
        c.Check("화면 낭독기", "꺼진 작업도 까닭이 아니라 제 이름으로 읽힘", string.Join(" / ", SpokenAsReason(c).Select(LabelOf)), SpokenAsReason(c).Count == 0);
        await SetVersionAsync(c, "9.0.10");

        c.Check("권한이 없으면", "업데이트 탭도 없음", string.Join(" ", UiTabs(c, "Sys.Console")), !UiTabs(c, "Sys.Console").Contains("updates"));
    }

    /// <summary>서버의 Version 은 받을 수 있는 버전이라, 설치된 것(OldVersion)과 다를 때 드러난다.</summary>
    private static async Task PackageVersionsAsync(CheckContext c)
    {
        TableAction(c, "NodeApt_Versions");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "zfsutils-linux"));
        c.Pump(300);
        c.Shot("package-versions");
        string installed = L.T("Nh_PackageInstalled"), missing = L.T("Nh_PackageMissing"), broken = L.T("Nh_PackageBroken");
        var rows = c.Desktop
            ? RowTexts(c, "proxmox-ve", "pve-manager", "ceph", "zfsutils-linux").Select(row => string.Join(" | ", row.Take(4))).ToList()
            : [CardText(c, "pve-manager"), CardText(c, "ceph"), CardText(c, "zfsutils-linux")];
        c.Check("패키지 버전", "받을 버전이 아니라 설치된 버전 · 설치하지 않은 것은 비움 · PC 는 실행 중인 버전도", string.Join(" / ", rows), rows.SequenceEqual(c.Desktop
            ?
            [
                $"proxmox-ve | 9.0.0 | 6.14.8-1-pve | {installed}", $"pve-manager | 9.0.10 | 9.0.10/a1b2c3d4 | {installed}",
                $"ceph |  |  | {missing}", $"zfsutils-linux | 2.3.3-pve1 |  | {broken}"
            ]
            : [$"pve-manager {installed} 9.0.10", $"ceph {missing}", $"zfsutils-linux {broken} 2.3.3-pve1"]));
        if (!c.Desktop)
        {
            SelectRow(c, "pve-manager");
            c.Shot("package-detail");
            c.Check("휴대폰의 자세한 내용", "실행 중인 버전", string.Join(" ", TextBlocks(c).Select(t => t.Text)),
                HasText(c, "Nh_PackageRunning") && TextBlocks(c).Any(t => t.Text == "9.0.10/a1b2c3d4"));
            AppServices.Dialogs.HandleBack();
            c.Pump(300);
        }

        await BackAsync(c);
    }

    internal static string Notice(CheckContext c) => Visible<NoticeBar>(c).FirstOrDefault()?.Text ?? "";

    internal static List<string> SubTabNames(CheckContext c) => SubTabs(c).Select(LabelOf).ToList();

    private static string OnSubTab(CheckContext c) => LabelOf(SubTabs(c).First(tab => tab.IsSelected));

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
