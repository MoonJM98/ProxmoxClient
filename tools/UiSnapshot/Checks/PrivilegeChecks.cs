using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     데이터센터 — 볼 수만 있는 사용자에게도 바꾸는 단추는 보이고, 모자란 권한과 함께 꺼져 있다.
///     화면마다 관리자에게 보이는 단추와 견준다. <c>ONLY=ha,sdn</c> 처럼 몇 탭만, <c>ONLY=combos</c> 로 권한 조합만 볼 수 있다.
/// </summary>
public static class PrivilegeChecks
{
    private const string Me = "alice@pve";

    private const string Viewer = "Sys.Audit,Mapping.Audit,SDN.Audit,Datastore.Audit,Pool.Audit";

    /// <summary>바꾸지 않는 단추 — 볼 수만 있어도 켜져 있다.</summary>
    private static readonly string[] Reading =
    [
        "MainWindow_03", "Tables_ClearText", "Common_Close", "Common_Copy", "TableTab_Open", "DcHa_ManagerStatus", "Dc2_RuleReasons",
        "DcPools_Members", "DcTab_Permissions", "Tables_CephRaw", "CpuFlag_Show", "Dc2_ShowList", "Dc2_JobDetail", "DcBackup_Simulate",
        "DcSdn_DryRun", "DcSdn_Subnets", "DcFabric_Nodes", "DcSdn_IpamStatus", "GuestTab_Firewall", "SdnRoute_Entries",
        "DcFirewall_Rules", "DcNotify_Test", "DcAcme_DirectoryMeta", "DcUsers_Permissions", "DcTokens_Button",
        "DcTfa_AddTotp", "DcTfa_AddYubico", "DcTfa_AddRecovery" // 내 것
    ];

    /// <summary>카드를 눌러 옮겨 가는 요약과, 작업마다 멈출 수 있는 사람이 다른 작업 기록은 따로 본다.</summary>
    private static readonly string[] Skipped = ["summary", "tasks", "clusterlog"];

    /// <summary>바꾸는 단추 가운데 그 권한으로 켜지는 것 — 하위 탭마다 '/' 로 나눈다. 서버가 받는 일과 같아야 한다(API 명세).</summary>
    /// <param name="IsMine">내 줄을 골랐는지, 아니면 남의 줄.</param>
    private sealed record Combo(string Tab, string Privileges, string Live, string Why = "", bool IsMine = false);

    private static readonly Combo[] Combos =
    [
        // 서버가 root@pam 에게만 받는 일
        new("cluster", "Sys.Audit,Sys.Modify", "", "root@pam"),
        new("acme", "Sys.Audit,Sys.Modify", "/DcAcme_AddPlugin Action_Edit Action_Delete", "root@pam"),
        // 기본 역할 PVEUserAdmin — 영역은 못 고쳐도 동기화하고, 사용자를 만든다
        new("realms", "Sys.Audit,Group.Allocate,Realm.AllocateUser,User.Modify", "DcRealms_Sync/Action_Add Action_Edit DcBackup_RunNow", "Realm.Allocate"),
        new("realms", "Sys.Audit,Realm.Allocate", "Action_Add Action_Edit Action_Delete/", "Realm.AllocateUser, User.Modify"),
        new("realms", "Sys.Audit,Sys.Modify", "/Action_Delete", "Realm.AllocateUser, User.Modify"),
        new("users", "Sys.Audit,Realm.AllocateUser,User.Modify", "Action_Add Action_Edit Action_Delete DcUsers_Password DcUsers_UnlockTfa"),
        new("users", "Sys.Audit,User.Modify", "Action_Edit DcUsers_UnlockTfa", "Realm.AllocateUser"),
        // 내 비밀번호와 2단계 인증은 권한 없이 다룬다
        new("users", "Sys.Audit", "DcUsers_Password", "User.Modify", true),
        new("tfa", "Sys.Audit", "Action_Edit Action_Delete", "", true),
        new("tfa", "Sys.Audit", "", "User.Modify"),
        new("tfa", "Sys.Audit,User.Modify", "Action_Edit Action_Delete"),
        new("options", "Sys.Audit,Sys.Modify", "Action_Edit")
    ];

    /// <param name="IsIcon">이름 없이 그림만 있는 단추 — 꺼지면 툴팁이 이름에서 까닭으로 바뀐다.</param>
    private sealed record Found(string Label, bool IsLive, string Why, bool IsIcon = false);

    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        c.Fake("standalone=1"); // 클러스터 만들기·가입은 혼자인 서버에서만 나온다
        c.Fake("version=9.2.31");
        await c.Wait(c.Session.Api.GetVersionAsync());
        if (only is not ["combos"]) await ViewerAsync(c, home, only);
        if (only is null || only.Contains("combos")) await CombosAsync(c, home);
        if (c.Desktop && (only is null || only.Contains("options"))) await UnpickedAsync(c, home);
        await SignInAsync(c, "root@pam", "0");
        c.Fake("standalone=0");
        c.Fake("version=0");
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    /// <summary>옵션마다 권한이 다를 수 있지만, 모두 같으면 줄을 고르기 전에도 알린다. 휴대폰은 줄을 눌러야 단추가 나온다.</summary>
    private static async Task UnpickedAsync(CheckContext c, Page? home)
    {
        await SignInAsync(c, Me, "Sys.Audit");
        await OpenDatacenterAsync(c, "GuestTab_Options");
        c.WaitFor(() => HasText(c, "DcOptions_Keyboard"));
        var why = SecurityChecks.WhyNot(c, "Action_Edit");
        c.Check("옵션을 고르기 전", "모자란 권한을 이미 알림", $"'{why}'", why == L.T("Rs_NeedsPrivilege", "Sys.Modify"));
        await HomeAsync(c, home);
    }

    private static async Task CombosAsync(CheckContext c, Page? home)
    {
        var reading = Reading.Select(key => L.T(key)).ToHashSet();
        foreach (var combo in Combos)
        {
            await SignInAsync(c, Me, combo.Privileges);
            var seen = await ReadAsync(c, home, null, [combo.Tab], combo.IsMine);
            var live = string.Join("/", seen.Values.Select(buttons =>
                string.Join(" ", buttons.Where(b => b.IsLive && !b.IsIcon && !reading.Contains(b.Label)).Select(b => b.Label).Distinct().Order(StringComparer.Ordinal))));
            var wanted = string.Join("/", combo.Live.Split('/').Select(part =>
                string.Join(" ", part.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(key => L.T(key)).Order(StringComparer.Ordinal))));
            var why = string.Join(" | ", seen.Values.SelectMany(buttons => buttons).Select(b => b.Why).Where(w => w.Length > 0).Distinct());
            c.Check($"{combo.Tab} — {combo.Privileges}{(combo.IsMine ? " (내 줄)" : "")}", $"켜짐 [{wanted}] 까닭 {combo.Why}", $"켜짐 [{live}] / 까닭 [{why}]",
                live == wanted && why.Contains(combo.Why));
        }
    }

    private static async Task ViewerAsync(CheckContext c, Page? home, string[]? only)
    {
        await SignInAsync(c, "root@pam", "0");
        var all = await ReadAsync(c, home, null, only);
        await SignInAsync(c, Me, Viewer);
        var seen = await ReadAsync(c, home, "viewer", only);

        var reading = Reading.Select(key => L.T(key)).ToHashSet();
        foreach (var (view, buttons) in all)
        {
            var mine = seen.GetValueOrDefault(view) ?? [];
            var gone = Named(buttons).Except(Named(mine)).ToList();
            if (buttons.Count(b => b.IsIcon) > mine.Count(b => b.IsIcon)) gone.Add("그림 단추");
            // 토큰은 내 것뿐이다 — 남의 것은 check:restore2 가 본다
            var changing = view == L.T("DcTokens_Button") ? [] : mine.Where(b => !reading.Contains(b.Label)).ToList();
            var live = Named(changing.Where(b => b.IsLive));
            var mute = Named(changing.Where(b => !b.IsLive && b.Why.Length == 0));
            var why = mine.Select(b => b.Why).Where(w => w.Length > 0).Distinct();
            c.Check(view, "사라진 것도, 켜진 것도, 까닭 없이 꺼진 것도 없음",
                $"사라짐 [{string.Join(", ", gone)}] 켜짐 [{string.Join(", ", live)}] 까닭 없음 [{string.Join(", ", mute)}] / 까닭 [{string.Join(" | ", why)}]",
                gone.Count + live.Count + mute.Count == 0);
        }

        static List<string> Named(IEnumerable<Found> buttons) => [.. buttons.Where(b => !b.IsIcon).Select(b => b.Label).Distinct()];
    }

    internal static async Task SignInAsync(CheckContext c, string user, string privileges)
    {
        c.Fake("privs=" + privileges);
        typeof(ProxmoxApiClient).GetProperty(nameof(ProxmoxApiClient.AuthenticatedUser))!.SetValue(c.Session.Api, user);
        await SecurityChecks.UsePermissionsAsync(c);
    }

    /// <summary>데이터센터의 모든 화면(하위 탭까지)과 거기 보이는 단추.</summary>
    /// <param name="isMine">고를 줄 — 내 것인지, 아니면 남의 것.</param>
    private static async Task<Dictionary<string, List<Found>>> ReadAsync(CheckContext c, Page? home, string? shot, string[]? only, bool isMine = false)
    {
        var found = new Dictionary<string, List<Found>>();
        await c.Wait(AppServices.Navigator.PushViewAsync("창", DatacenterNavigator.Create(c.Session)));
        c.Pump(500);
        var window = c.Nav.CurrentPage;
        var menu = Visible<ListBox>(c).First(list => list.Classes.Contains("nav"));
        foreach (var tab in menu.Items.OfType<ListBoxItem>().Select(item => item.Tag).OfType<NavTab>().Where(tab => only?.Contains(tab.Id) ?? !Skipped.Contains(tab.Id)).ToList())
        {
            await HomeAsync(c, window);
            OpenTab(c, tab.LabelKey);
            c.Pump(400);
            var page = c.Nav.CurrentPage;
            var parts = SubTabs(c).Select(LabelOf).ToList();
            foreach (var part in parts.DefaultIfEmpty(""))
            {
                if (part.Length > 0) ClickAt(c, SubTabs(c).First(tab => LabelOf(tab) == part));
                c.Pump(500);
                var name = $"{L.T(tab.LabelKey)} {part}".TrimEnd();
                found[name] = Buttons(c);
                if (shot is not null) c.Shot($"{shot}-{tab.Id}{(parts.Count > 1 ? parts.IndexOf(part) : "")}");
                if (RowOf(c, isMine) is not { } row) continue;

                ClickAt(c, row);
                c.Pump(300);
                if (c.Nav.CurrentPage != page) // 누르면 바로 열리는 목록
                {
                    await BackAsync(c);
                    continue;
                }

                if (shot is not null && !c.Desktop) c.Shot($"{shot}-{tab.Id}{(parts.Count > 1 ? parts.IndexOf(part) : "")}-row");
                found[name] = c.Desktop ? Buttons(c) : [.. found[name], .. Buttons(c)]; // PC 는 고른 줄이 있어야 켜질지 정해진다
                if (AppServices.Dialogs.Sheet is not null) AppServices.Dialogs.HandleBack();
                c.Pump(300);
            }
        }

        await HomeAsync(c, home);
        return found;
    }

    /// <summary>첫 줄 — 사용자의 것이면 내 것이나 남의 것(지울 수 있는), 영역이면 고치고 동기화할 수 있는 것(LDAP).</summary>
    private static Control? RowOf(CheckContext c, bool isMine)
    {
        IEnumerable<Control> rows = c.Desktop
            ? Visible<DataGridRow>(c).OrderBy(row => row.Bounds.Y)
            : Visible<ListBox>(c).FirstOrDefault(list => list.Classes.Contains("cards"))?.GetRealizedContainers() ?? [];
        return rows.OrderByDescending(row => row.DataContext is TableRow { Source: var source } &&
            (source.GetValueOrDefault("type") == "ldap" || source.GetValueOrDefault("userid") == (isMine ? Me : "bob@pve"))).FirstOrDefault();
    }

    /// <summary>창의 왼쪽 메뉴를 뺀 단추와 펼침 메뉴의 항목 — 손가락으로 쓰는 기기에서는 화면의 글이 까닭이다.</summary>
    private static List<Found> Buttons(CheckContext c)
    {
        if (AppServices.Dialogs.Sheet is FormSheet) return [new Found(L.T("Action_Edit"), true, "")]; // 누르면 바로 고치는 목록
        var prefix = L.T("Rs_NeedsPrivilege", "").Trim();
        string Reason(string? tip) => tip?.Contains(prefix) == true ? tip : "";
        var written = PlatformInfo.IsTouch ? TextBlocks(c).Select(t => Reason(t.Text)).FirstOrDefault(why => why.Length > 0) ?? "" : null;
        var found = new List<Found>();
        // 펼쳐 보는 줄(row)과, 메뉴에도 있는 표 안의 단추는 뺀다
        foreach (var button in Visible<Button>(c).Where(b => b is not RadioButton && b.TemplatedParent is null && !b.Classes.Contains("row") &&
                                                             b.FindAncestorOfType<TextBox>() is null && b.FindAncestorOfType<DataGridCell>() is null).ToList())
        {
            if (AppServices.Dialogs.Sheet is null && c.Desktop && button.TranslatePoint(default, c.Window)!.Value.X < 230) continue;

            var tip = ToolTip.GetTip(button) as string;
            if (button.Flyout is not MenuFlyout menu)
            {
                var label = LabelOf(button);
                if (label.Length == 0 && tip == L.T("MainWindow_03")) continue; // 새로 고침
                found.Add(new Found(label.Length > 0 ? label.Split('\n')[0] : tip ?? "?", button.IsEffectivelyEnabled, written ?? Reason(tip), label.Length == 0));
                continue;
            }

            if (button.IsEffectivelyEnabled) ClickAt(c, button); // 펼칠 때 항목의 상태를 고친다
            foreach (var item in menu.Items.OfType<MenuItem>())
                found.Add(new Found($"{item.Header}".Split('\n')[0], button.IsEffectivelyEnabled && item.IsEnabled,
                    !button.IsEffectivelyEnabled ? written ?? Reason(tip) : Reason(PlatformInfo.IsTouch ? $"{item.Header}" : ToolTip.GetTip(item) as string)));
            menu.Hide();
            c.Pump(100);
        }

        return found;
    }
}
