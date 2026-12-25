using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     사용자·권한·인증 — 서버 기본값대로 보이는지, 고친 것만 보내는지 요청 내용까지 본다. 방화벽·SDN 은 따로(FirewallChecks·SdnChecks).
///     <c>ONLY=realm,acme</c> 처럼 몇 묶음만 볼 수 있다.
/// </summary>
public static class SecurityChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        (string Name, Func<Task> Run)[] groups =
        [
            ("realm", () => RealmEditAsync(c)), ("openid", () => RealmAddAsync(c)), ("sync", () => RealmSyncAsync(c)), ("syncjob", () => SyncJobAsync(c)),
            ("user", () => AddUserAsync(c)), ("expiry", () => ExpiryAsync(c)), ("token", () => TokenAsync(c)),
            ("permissions", () => PermissionsAsync(c, home)), ("blocked", () => BlockedAsync(c, home)), ("who", () => WhoAsync(c)),
            ("lock", () => MyLockAsync(c, home)), ("tfa", () => TfaPasswordAsync(c, home)), ("acme", () => AcmePluginsAsync(c)),
            ("contact", () => AcmeContactAsync(c)), ("mapping", () => MappingAccessAsync(c, home))
        ];
        foreach (var (name, run) in groups)
        {
            if (only?.Contains(name) == false) continue;
            await run();
            await HomeAsync(c, home);
        }
    }

    internal static DialogService Dialogs => AppServices.Dialogs;

    /// <summary>표의 작업 — PC 는 [더 보기] 안에 있을 수 있다.</summary>
    internal static void Act(CheckContext c, string key)
    {
        // 왼쪽 탭 목록에도 같은 이름이 있을 수 있다
        var shown = Visible<Button>(c).FirstOrDefault(b => (LabelOf(b) == L.T(key) || ToolTip.GetTip(b) as string == L.T(key)) &&
            (Dialogs.Sheet is not null || b.FindAncestorOfType<TableTab>() is not null));
        if (shown is not null) ClickAt(c, shown);
        else ClickMenu(c, "Common_More", key);
    }

    /// <summary>작업을 눌러 묻는 글을 확인하고 보낸 요청까지 — "묻는 글 / 요청".</summary>
    internal static string Ask(CheckContext c, Action act)
    {
        ClearRequests(c);
        act();
        c.WaitFor(() => Dialogs.Current is not null);
        var question = Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => Dialogs.Current is null && Requests(c).Count > 0);
        c.Pump(700);
        return $"{question} / {string.Join(" / ", Requests(c, clear: true).Select(Text))}";
    }

    internal static bool HasRow(CheckContext c, string text) => TextBlocks(c).Any(t => t.Text?.Contains(text) == true);

    /// <summary>그 줄을 골라 칸 하나를 고치고 보낸 요청.</summary>
    internal static IReadOnlyDictionary<string, string> Edit(CheckContext c, string row, (string LabelKey, string Text) field, string? shot = null)
    {
        SelectRow(c, row);
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is not null && FieldOrNull(c, field.LabelKey) is not null);
        c.Pump(200);
        var box = Field(c, field.LabelKey);
        if (field.Text.Length > 0) Type(c, box, field.Text);
        else box.Clear();
        if (shot is not null) c.Shot(shot);
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Pump(500);
        return Requests(c, clear: true).Single();
    }

    // ---------------------------------------------------------------- 할 수 없는 줄

    /// <summary>기본 역할·내장 영역·root 처럼 할 수 없는 줄 — PC 는 단추를 끄고 까닭을, 휴대폰은 단추를 빼고 보인다.</summary>
    private static async Task BlockedAsync(CheckContext c, Page? home)
    {
        async Task Rows(string tab, Func<Task> open, params (string Row, string Action, string? Why)[] cases)
        {
            await open();
            c.WaitFor(() => HasRow(c, cases[0].Row));
            c.Pump(300);
            var seen = cases.Select(x =>
            {
                SelectRow(c, x.Row);
                var why = WhyNot(c, x.Action);
                if (x == cases[0]) c.Shot($"blocked-{tab}");
                if (!c.Desktop) Dialogs.HandleBack();
                c.Pump(300);
                return (x.Row, x.Action, Why: why);
            }).ToList();
            var want = cases.Select(x => (x.Row, x.Action, Why: x.Why is null ? null : c.Desktop ? L.T(x.Why) : ""));
            c.Check($"할 수 없는 줄 — {tab}", string.Join(" · ", want.Select(x => $"{x.Row} {L.T(x.Action)}: {x.Why ?? "됨"}")),
                string.Join(" · ", seen.Select(x => $"{x.Row} {L.T(x.Action)}: {x.Why ?? "됨"}")), seen.SequenceEqual(want));
            await HomeAsync(c, home);
        }

        await Rows("roles", () => OpenDatacenterAsync(c, "DcTab_Roles"),
            ("Administrator", "Action_Edit", "DcRoles_BuiltInReadOnly"), ("Administrator", "Action_Delete", "DcRoles_BuiltInReadOnly"),
            ("Operator", "Action_Edit", null), ("Operator", "Action_Delete", null));
        await Rows("realms", () => OpenDatacenterAsync(c, "DcTab_Realms"),
            ("Linux PAM", "Action_Delete", "DcRealms_BuiltInReadOnly"), ("Linux PAM", "DcRealms_Sync", "DcRealms_SyncUnsupported"),
            ("corp-ldap", "Action_Delete", null), ("sso", "Action_Delete", null));
        await Rows("users", () => OpenDatacenterAsync(c, "DcTab_Users"),
            ("root@pam", "Action_Delete", "DcUsers_RootProtected"), ("root@pam", "DcUsers_Password", null),
            ("carol@corp-ldap", "DcUsers_Password", "DcUsers_PasswordRealmOnly"), ("carol@corp-ldap", "DcUsers_UnlockTfa", null),
            ("alice@pve", "DcUsers_UnlockTfa", "Sec_TfaNotLocked"), ("bob@pve", "DcUsers_UnlockTfa", null), ("bob@pve", "Action_Delete", null));
        await Rows("tfa", () => OpenDatacenterAsync(c, "DcTab_Tfa"),
            (L.T("DcTfa_RecoveryTitle"), "Action_Edit", "Sec_RecoveryReadOnly"), (L.T("DcTfa_RecoveryTitle"), "Action_Delete", null),
            ("휴대폰 인증 앱", "Action_Edit", null));
        await Rows("ipams", async () =>
            {
                await OpenDatacenterAsync(c, "DcTab_Sdn");
                Click(c, "DcSdn_Ipam");
            },
            ("netbox", "Action_Edit", null), ("pve", "Action_Edit", "Sec_IpamBuiltIn"));
        await Rows("disks", () => OpenNodeAsync(c, "pve1", "NodeTab_Disks"),
            ("/dev/sda", "NodeDisks_InitGpt", "Nh_DiskInUse"), ("/dev/sdb", "NodeDisks_InitGpt", null));
    }

    /// <summary>고른 줄에 그 작업을 할 수 없는 까닭(할 수 있으면 null, 단추가 없으면 빈 글).</summary>
    internal static string? WhyNot(CheckContext c, string key)
    {
        if (Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T(key)) is { } button)
        {
            var why = ToolTip.GetTip(button) as string;
            if (button.IsEffectivelyEnabled) return null;
            // 태블릿에서는 툴팁을 볼 수 없다
            return !c.Desktop || !PlatformInfo.IsTouch || Shows(c, why ?? "") ? why : $"(글로는 안 보임) {why}";
        }
        if (Visible<Button>(c).LastOrDefault(b => b.Flyout is MenuFlyout && LabelOf(b) == L.T("Common_More")) is not { } more) return "";

        ClickAt(c, more);
        var menu = (MenuFlyout)more.Flyout!;
        var item = menu.Items.OfType<MenuItem>().FirstOrDefault(i => (i.Header as string)?.Split('\n')[0] == L.T(key)); // 태블릿은 까닭이 이어진다
        menu.Hide();
        c.Pump(200);
        return item is null ? "" : item.IsEnabled ? null : ToolTip.GetTip(item) as string;
    }

    // ---------------------------------------------------------------- 사용자와 토큰

    /// <summary>이메일 아이디 — 이름에 @ 가 들어도 추가되고, 만들어질 아이디를 미리 보인다.</summary>
    private static async Task AddUserAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => HasRow(c, "alice@pve"));
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        Type(c, Field(c, "DcUsers_UserName"), "kim@example.com");
        Combo(c, "Realm_Label").SelectedItem = "corp-ad";
        c.Pump(200);
        c.Shot("user-add-email");
        var shown = HasRow(c, "kim@example.com@corp-ad");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(300);
        var refused = SheetError(c);
        if (refused.Length == 0) Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null || refused.Length > 0);
        var sent = string.Join(" / ", Requests(c, clear: true).Select(Text));
        Dialogs.CloseSheet();
        c.Check("이메일 아이디인 사용자 추가", "만들어질 아이디를 보이고 그대로 보냄", $"{shown} · {refused} · {sent}",
            shown && sent == "POST /access/users userid=kim@example.com@corp-ad enable=1");
    }

    /// <summary>만료 — 날짜를 고치지 않으면 보내지 않는다(원래 시각이 그날 0시로 당겨지지 않게).</summary>
    private static async Task ExpiryAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "bob@pve"));
        var user = Edit(c, "bob@pve", ("Table_Comment", "휴직"));
        c.Check("사용자 설명만 고치기", "만료·그룹·키 ID 는 보내지 않음", Text(user), Text(user) == "PUT /access/users/bob@pve comment=휴직");
        TwoFactorState(c);

        SelectRow(c, "alice@pve");
        Act(c, "DcTokens_Button");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "monitor"));
        c.Pump(300);
        SelectRow(c, "monitor");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(200);
        c.Shot("token-edit");
        Dialogs.HandleBack();
        c.Pump(300);
        var comment = Edit(c, "monitor", ("Table_Comment", "감시"));
        var moved = Edit(c, "monitor", ("Table_Expires", "2031-01-31"));
        var cleared = Edit(c, "monitor", ("Table_Expires", ""));
        var midnight = new DateTimeOffset(new DateTime(2031, 1, 31)).ToUnixTimeSeconds().ToString();
        c.Check("토큰 만료", "그대로면 보내지 않고, 날짜를 바꾸면 그날 0시, 비우면 0", $"{Text(comment)} | {Text(moved)} | {Text(cleared)}",
            comment["comment"] == "감시" && !comment.ContainsKey("expire") && comment.GetValueOrDefault("delete") is null &&
            moved["expire"] == midnight && cleared["expire"] == "0");
    }

    /// <summary>실제 권한 — 경로를 골라 보고, 권한 이름으로 찾으면 그것만 남는다. 볼 수 없으면 서버가 말한 까닭을 보인다.</summary>
    private static async Task PermissionsAsync(CheckContext c, Page? home)
    {
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => HasRow(c, "alice@pve"));
        SelectRow(c, "alice@pve");
        Act(c, "DcUsers_Permissions");
        c.WaitFor(() => HasRow(c, "/vms/100"));
        c.Pump(300);
        c.Shot("permissions");

        SelectRow(c, "/vms/100");
        c.Pump(300);
        c.Shot("permissions-path");
        var onPath = Shown();
        if (!c.Desktop) Dialogs.HandleBack();
        else SelectRow(c, L.T("Sec_AllPaths"));
        c.Pump(300);

        Type(c, Visible<TextBox>(c).Single(), "VM.Console");
        c.Pump(300);
        c.Shot("permissions-find");
        var found = Shown();
        c.Check("실제 권한", "/vms/100 의 VM.Console 은 이 경로만, VM.Audit 은 아래까지 · 찾으면 그 줄만", $"{onPath} || {found}", c.Desktop
            ? onPath.Contains("/vms/100 VM.Console 이 경로만") && onPath.Contains("/vms/100 VM.Audit 아래 경로까지") && !onPath.Contains("/nodes") &&
              found == "/vms/100 VM.Console 이 경로만"
            : onPath.Contains("이 경로만 VM.Console") && onPath.Contains("아래 경로까지 Datastore.AllocateTemplate") && found.StartsWith("/vms/100 권한 ") && !found.Contains(" / "));

        await HomeAsync(c, home);
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => HasRow(c, "carol@corp-ldap"));
        SelectRow(c, "carol@corp-ldap");
        Act(c, "DcUsers_Permissions");
        c.WaitFor(() => HasRow(c, "Sys.Audit"));
        c.Shot("permissions-denied");
        c.Check("실제 권한을 볼 수 없을 때", "필요한 권한을 보임", $"{HasRow(c, "/access, Sys.Audit")}", HasRow(c, "/access, Sys.Audit"));
        await HomeAsync(c, home);

        // 표의 줄이나 카드(시트가 떠 있으면 그 항목)를 한 줄씩
        string Shown() => string.Join(" / ", (Dialogs.Sheet is not null
            ? Visible<Border>(c).Where(b => b.Child is Grid { ColumnDefinitions.Count: 2 }).Cast<Control>()
            : c.Desktop ? Visible<DataGridRow>(c) : Visible<ListBoxItem>(c)).Select(row =>
                string.Join(" ", row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text?.Replace('\n', ' ')))));
    }

    /// <summary>토큰 — 지금만 보이는 비밀 값을 복사하지 않고 닫으면 묻고, 서버 정책은 정하기 전에 알린다.</summary>
    private static async Task TokenAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "alice@pve"));
        SelectRow(c, "alice@pve");
        Act(c, "DcTokens_Button");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "monitor"));

        var plain = AddToken(c, "deploy", null);
        c.WaitFor(() => HasText(c, "Sec_SecretOnce"));
        c.Shot("token-secret");
        Click(c, "Common_Close");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("token-secret-close");
        var asked = Dialogs.Current?.Message == L.T("Sec_SecretNotCopied");
        Dialogs.HandleBack();
        c.Pump(300);
        var stayed = HasText(c, "Sec_SecretOnce");
        var copies = Visible<Button>(c).Where(b => LabelOf(b) == L.T("Common_Copy")).ToList();
        ClickAt(c, copies[2]);
        var header = await c.Window.Clipboard!.TryGetTextAsync();
        ClickAt(c, copies[1]);
        var secret = await c.Window.Clipboard!.TryGetTextAsync();
        c.Shot("token-secret-copied");
        Click(c, "Common_Close");
        c.WaitFor(() => Dialogs.Sheet is null && Dialogs.Current is null);
        c.Check("새 토큰의 비밀 값", "복사하지 않고 닫으면 묻고, 복사한 뒤에는 그대로 닫힘",
            $"{plain} | 물음 {asked} · 남음 {stayed} | {header} | {secret} | 닫힘 {Dialogs.Sheet is null}",
            plain == "POST /access/users/alice@pve/token/deploy privsep=1" && asked && stayed && Dialogs.Sheet is null &&
            secret == "3f2a9c1e-8b7d-4e5f-9a01-c2d3e4f5a6b7" && header == $"PVEAPIToken=alice@pve!deploy={secret}");

        c.Fake("token_policy=1");
        var latest = DateTime.Now.AddDays(90).Date;
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(200);
        c.Shot("token-policy");
        var suggested = Field(c, "Table_Expires").Text;
        Dialogs.HandleBack();
        c.Pump(300);
        var late = AddToken(c, "late", $"{latest.AddDays(1):yyyy-MM-dd}");
        Dialogs.HandleBack();
        c.Pump(300);
        var bounded = AddToken(c, "bounded", null);
        CloseSecret(c);
        c.Check("토큰 정책 — 만들기", "가장 늦은 날짜로 시작하고, 넘기면 보내지 않음", $"{suggested} | {late} | {bounded}",
            suggested == $"{latest:yyyy-MM-dd}" && late.StartsWith(L.T("Sec_TokenMax", $"{latest:yyyy-MM-dd} ").Split($"{latest:dd} ")[0]) &&
            bounded == $"POST /access/users/alice@pve/token/bounded privsep=1 expire={new DateTimeOffset(latest).ToUnixTimeSeconds()}");

        // 만료를 늦출 수 없는 정책 — 다른 칸은 고칠 수 있고, 비밀 값을 함께 새로 받을 때만 늦춘다
        c.Fake("version=9.2.31");
        await c.Wait(c.Session.Api.GetVersionAsync());
        var comment = Edit(c, "monitor", ("Table_Comment", "감시"));
        SelectRow(c, "monitor");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(200);
        Type(c, Field(c, "Table_Expires"), $"{latest.AddDays(-30):yyyy-MM-dd}");
        Click(c, "Common_Ok");
        c.Pump(300);
        var refused = SheetError(c);
        c.Shot("token-policy-edit");
        ClickAt(c, CheckBoxOf(c, "Sec_TokenRegenerate"));
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Sec_SecretOnce"));
        c.Pump(300);
        var extended = Requests(c, clear: true).Select(Text).Single();
        CloseSecret(c);
        c.Check("토큰 정책 — 고치기", "설명만 고치면 그것만, 늦추기는 비밀 값을 새로 받을 때만", $"{Text(comment)} | {refused} | {extended}",
            Text(comment) == "PUT /access/users/alice@pve/token/monitor comment=감시" && refused == L.T("Sec_TokenNoExtension") &&
            extended == $"PUT /access/users/alice@pve/token/monitor expire={new DateTimeOffset(latest.AddDays(-30)).ToUnixTimeSeconds()} regenerate=1");
        c.Fake("version=0");
        await c.Wait(c.Session.Api.GetVersionAsync());

        // 자정 앞 한 시간은 내일 0시가 정책 안이라 날짜로 정하는 것이 맞다
        if (DateTime.Now.Hour == 23)
        {
            c.Fake("token_policy=0");
            return;
        }

        c.Fake("token_policy=short");
        var brief = AddToken(c, "brief", null);
        CloseSecret(c);
        var seconds = long.Parse(brief.Split("expire=")[^1]) - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        c.Check("하루가 안 되는 정책", "날짜 대신 초로 정하고, 이 기기의 시계가 빨라도 받아들여지게 1분을 남김", $"{brief} (지금부터 {seconds}초)", seconds is > 3440 and <= 3540);

        SelectRow(c, "monitor");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(200);
        c.Shot("token-policy-short");
        var (noDate, first) = (FieldOrNull(c, "Table_Expires") is null, Field(c, "Sec_TokenSeconds").Text);
        Dialogs.HandleBack();
        c.Pump(300);
        var kept = Edit(c, "monitor", ("Table_Comment", "점검"));
        var soon = Edit(c, "monitor", ("Sec_TokenSeconds", "600"));
        var left = long.Parse(soon["expire"]) - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        c.Check("하루가 안 되는 정책 — 고치기", "초로 정하고, 비워 두면 만료는 보내지 않음", $"날짜 없음 {noDate} · 처음 '{first}' · {Text(kept)} | {Text(soon)} (지금부터 {left}초)",
            noDate && string.IsNullOrEmpty(first) && Text(kept) == "PUT /access/users/alice@pve/token/monitor comment=점검" && left is > 500 and <= 600);
        c.Fake("token_policy=0");
    }

    /// <summary>토큰을 만든다 — 보낸 요청, 보내지 않았으면 입력 창의 붉은 글.</summary>
    private static string AddToken(CheckContext c, string name, string? expire)
    {
        ClearRequests(c);
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(200);
        Type(c, Field(c, "Table_Name"), name);
        if (expire is not null) Type(c, Field(c, "Table_Expires"), expire);
        Click(c, "Common_Ok");
        c.Pump(300);
        if (Dialogs.Current is null) return SheetError(c);

        Confirm(c);
        c.WaitFor(() => HasText(c, "Sec_SecretOnce"));
        c.Pump(300);
        return string.Join(" / ", Requests(c, clear: true).Select(Text));
    }

    /// <summary>비밀 값을 복사하고 창을 닫는다.</summary>
    private static void CloseSecret(CheckContext c)
    {
        ClickAt(c, Visible<Button>(c).Where(b => LabelOf(b) == L.T("Common_Copy")).ElementAt(1));
        Click(c, "Common_Close");
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Pump(500);
    }

    /// <summary>2단계 인증을 쓰는지·잠겼는지 — 잠긴 사용자만 풀 수 있고, 키 ID 는 보기만 한다.</summary>
    private static void TwoFactorState(CheckContext c)
    {
        c.Shot("users");
        var rows = Visible<TableTab>(c).First().GetVisualDescendants().OfType<Control>()
            .Where(x => x is DataGridRow or ListBoxItem && x.IsEffectivelyVisible && x.DataContext is TableRow)
            .ToDictionary(x => ((TableRow)x.DataContext!)["userid"], x => x.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList());
        var until = L.T("Sec_LockedUntil", "").Trim();
        var shown = c.Desktop
            ? rows["backup@pve"].Contains(L.T("Sec_NotUsed")) && rows["alice@pve"].Contains(L.T("Common_Enabled")) && rows["carol@corp-ldap"].Contains("TOTP") &&
              rows["carol@corp-ldap"].Any(t => t.EndsWith(until)) && rows["bob@pve"].Contains(L.T("Sec_LockedTotp"))
            : rows["bob@pve"].Contains(L.T("Sec_Locked")) && !rows["alice@pve"].Contains(L.T("Sec_Locked"));

        SelectRow(c, "root@pam");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(300);
        c.Shot("user-key-ids");
        var keys = HasRow(c, "ccccccbcgujh") && FieldOrNull(c, "DcUsers_KeyIds") is null;
        Dialogs.HandleBack();
        c.Pump(300);

        SelectRow(c, "bob@pve");
        var unlocked = Ask(c, () => Act(c, "DcUsers_UnlockTfa"));
        c.Check("2단계 인증 상태", "쓰는지·잠겼는지 보이고, 키 ID 는 보기만, 잠긴 사용자는 푼다", $"{string.Join(" | ", rows.Values.Select(r => string.Join(",", r.Where(t => t.Length > 0))))} · 키 {keys} · {unlocked}",
            shown && keys && unlocked.EndsWith("PUT /access/users/bob@pve/unlock-tfa"));
    }

    /// <summary>누구에게 — 권한 추가는 고르기 전에 보내지 않고, 2단계 인증 등록은 로그인한 나로 시작한다.</summary>
    private static async Task WhoAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenDatacenterAsync(c, "DcTab_Permissions");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "Administrator"));
        ClearRequests(c);
        c.Fake("tokens_denied=1"); // 사용자마다 토큰을 묻는다면 토큰이 목록에서 빠진다
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Click(c, "Common_Ok");
        c.Pump(200);
        c.Shot("acl-pick");
        var empty = SheetErrors(c).Count;
        Type(c, Field(c, "Table_Path"), "vms/100");
        Click(c, "Common_Ok");
        c.Pump(200);
        var slash = SheetErrors(c).Contains(L.T("Sec_AclPathSlash"));
        var kept = Dialogs.Sheet is not null && Dialogs.Current is null && Requests(c).Count == 0;
        Field(c, "Table_Path").Clear();
        ClickAt(c, Field(c, "Table_Path").FindAncestorOfType<DockPanel>()!.Children.OfType<Button>().Single());
        c.WaitFor(() => Offered(c).Count > 0);
        c.Shot("acl-paths");
        var paths = AllOf(c, "Table_Path");
        PickFrom(c, "Table_Path", "/vms/100", "acl-path-typed", "web");
        var who = AllOf(c, "Table_UserOrGroup");
        PickFrom(c, "Table_UserOrGroup", "alice@pve", "acl-who");
        c.Fake("tokens_denied=0");
        var role = Combo(c, "Table_Role");
        role.SelectedIndex = role.Items.OfType<string>().ToList().IndexOf("Administrator");
        c.Pump(200);
        c.Shot("acl-role");
        if (!c.Desktop)
        {
            var all = TextBlocks(c).First(t => t.Text?.Contains("VM.Snapshot.Rollback") == true);
            var folded = all.Bounds.Height;
            ClickAt(c, all);
            c.Pump(200);
            c.Check("긴 안내(휴대폰)", "접혀 있다가 누르면 모두 보임", $"{folded} → {all.Bounds.Height}", all.Bounds.Height > folded * 3);
        }

        role.SelectedIndex = role.Items.OfType<string>().ToList().IndexOf("Operator");
        c.Pump(200);
        var allows = HasText(c, "Sec_RolePrivileges", 3, "VM.Audit, VM.Console, VM.PowerMgmt");
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("acl-confirm");
        var question = Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        var sent = Requests(c, clear: true).Select(Text).ToList();
        c.Check("권한 추가 대상", "정하기 전에는 보내지 않고, 누구에게 무엇을 주는지 묻는다", $"빈칸 {empty} · / {slash} · {kept} · '{question}' · {string.Join(" / ", sent)}",
            empty == 2 && slash && kept && question.Contains("alice@pve") && question.Contains("Operator") && question.Contains("/vms/100") &&
            sent is ["PUT /vms/100 roles=Operator users=alice@pve propagate=1"]); // 보낸 칸도 path 라 요청 경로 대신 그 값이 남는다
        c.Check("권한을 줄 곳과 사람", "SDN·인증서 경로와 토큰도 목록에 있고, 역할의 권한이 보임", $"{string.Join(" ", paths)} | {string.Join(" ", who)} | {allows}",
            new[] { "/sdn/zones/prod", "/sdn/zones/prod/vnet100", "/sdn/fabrics", "/nodes/pve1/certificates", "/mapping/cpu" }.All(paths.Contains) &&
            who.Contains("alice@pve!ci") && who.Contains("devs") && allows);

        c.Pump(500);
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Type(c, Field(c, "Table_Path"), "/access/groups/devs");
        Type(c, Field(c, "Table_UserOrGroup"), "devs");
        var typed = Ask(c, () => Click(c, "Common_Ok"));
        c.Check("적은 경로", "목록에 없어도 그대로 보냄", typed,
            typed.Contains(L.T("DcAcl_WhoGroup", "devs")) && typed.EndsWith("PUT /access/groups/devs roles=NoAccess groups=devs propagate=1"));
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Tfa");
        c.Pump(500);
        Act(c, "DcTfa_AddTotp");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(200);
        c.Shot("tfa-me");
        var me = Combo(c, "Table_UserId").SelectedItem as string;
        c.Check("2단계 인증을 등록할 사용자", "처음은 로그인한 나", $"{me} · 로그인 {c.Session.Api.AuthenticatedUser}", me == c.Session.Api.AuthenticatedUser);

        Click(c, "Common_Copy");
        c.Pump(200);
        var secret = await c.Window.Clipboard!.TryGetTextAsync() ?? "";
        c.Check("인증 앱 비밀 값", "눌러서 복사", $"{secret.Length}자", secret.Length == 32 && secret.All(char.IsAsciiLetterOrDigit));
        Dialogs.HandleBack();
        c.Pump(300);
    }

    /// <summary>내 계정의 2단계 인증 — 잠겼으면 사용자 목록에서처럼 그렇다고 보인다.</summary>
    private static async Task MyLockAsync(CheckContext c, Page? home)
    {
        c.Fake("tfa_locked=" + c.Session.Api.AuthenticatedUser);
        var section = c.Cluster.SectionIndex;
        if (c.Desktop)
        {
            ClickMenuItem(c, Visible<AccountButton>(c).Single(), L.T("DcTab_Tfa"));
        }
        else
        {
            c.Cluster.SectionIndex = 4;
            c.Pump(400);
            ClickAt(c, TextBlocks(c).First(t => t.Text == c.Session.UserDisplay));
            c.Pump(300);
            Click(c, "DcTab_Tfa");
        }

        c.WaitFor(() => HasRow(c, "YubiKey"));
        c.Pump(300);
        c.Shot("my-tfa-locked");
        var (locked, what) = (HasText(c, "Sec_Locked"), HasText(c, "Sec_LockedTotp"));
        c.Fake("tfa_locked=0");
        await HomeAsync(c, home);
        c.Cluster.SectionIndex = section;
        c.Check("내 2단계 인증이 잠겼을 때", "잠겼다고 보임", $"잠김 {locked} · TOTP {what}", locked && (what || !c.Desktop));
    }

    /// <summary>2단계 인증을 바꾸는 창 — 서버는 root@pam 에게는 비밀번호를 묻지 않고, 다른 사용자에게는 꼭 받는다.</summary>
    private static async Task TfaPasswordAsync(CheckContext c, Page? home)
    {
        const string app = "휴대폰 인증 앱"; // alice@pve 의 것
        (string? Row, string Action)[] windows =
            [(null, "DcTfa_AddTotp"), (null, "DcTfa_AddYubico"), (null, "DcTfa_AddRecovery"), (app, "Action_Edit"), (app, "Action_Delete")];
        foreach (var (user, wanted) in new[] { ("root@pam", "묻지 않음"), ("alice@pve", "필수") })
        {
            await PrivilegeChecks.SignInAsync(c, user, "0");
            await OpenDatacenterAsync(c, "DcTab_Tfa");
            c.WaitFor(() => HasRow(c, app));
            var seen = new List<string>();
            foreach (var (row, action) in windows)
            {
                if (row is not null) SelectRow(c, row);
                Act(c, action);
                c.WaitFor(() => Dialogs.Sheet is FormSheet || Dialogs.Current is not null);
                c.Pump(300);
                if (Dialogs.Current is { } question) // 적을 것이 없어 묻기만 한다
                {
                    seen.Add("묻지 않음");
                    question.CancelCommand.Execute(null);
                    c.Pump(300);
                    if (Dialogs.Sheet is not null) Dialogs.HandleBack();
                    continue;
                }

                seen.Add(Fields().Find(field => field.Key == "password") is { } password ? password.Required ? "필수" : "비워도 됨" : "묻지 않음");
                if (action == "DcTfa_AddRecovery") c.Shot($"tfa-password-{user[..user.IndexOf('@')]}");
                Dialogs.HandleBack();
                c.Pump(300);
            }

            c.Check($"2단계 인증 창의 비밀번호 — {user}", $"다섯 창 모두 {wanted}", string.Join(" · ", seen), seen.Count == 5 && seen.All(s => s == wanted));
            await HomeAsync(c, home);
        }

        await PrivilegeChecks.SignInAsync(c, "root@pam", "0");
    }

    /// <summary>인증서 계정의 연락처 — 지금 것을 보이고 거기서 고친다.</summary>
    private static async Task AcmeContactAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Acme");
        c.WaitFor(() => HasRow(c, "default"));
        SelectRow(c, "default");
        Act(c, "DcAcme_EditContact");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(200);
        c.Shot("acme-contact");
        var now = Field(c, "Table_Email").Text;
        Dialogs.HandleBack();
        c.Pump(300);
        c.Check("ACME 연락처", "지금 연락처가 들어 있음", $"'{now}'", now == "admin@example.com, ops@example.com");
    }

    /// <summary>인증서 DNS 플러그인 — 자동으로 만들어진 standalone 은 고칠 것이 없어 빼고, 대기 시간이 기본값이어도 고칠 수 있다.</summary>
    private static async Task AcmePluginsAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Acme");
        Click(c, "DcAcme_Plugins");
        c.WaitFor(() => HasRow(c, "cf-dns"));
        c.Pump(300);
        c.Shot("acme-plugins");
        var standalone = HasRow(c, "standalone");
        SelectRow(c, "cf-dns");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(200);
        var (delay, hint) = (Field(c, "DcAcme_Delay").Text, HasText(c, "Sec_AcmeDelayHint"));
        c.Shot("acme-plugin-edit");
        Dialogs.HandleBack();
        c.Pump(300);
        var sent = Text(Edit(c, "cf-dns", ("DcStorage_Nodes", "pve1,pve2")));
        c.Check("ACME 플러그인", "standalone 은 없고, 빈 대기 시간은 기본값이라 알리며 다른 칸만 고칠 수 있음", $"standalone {standalone} · 대기 시간 '{delay}' {hint} · {sent}",
            !standalone && string.IsNullOrEmpty(delay) && hint && sent.StartsWith("PUT /cluster/acme/plugins/cf-dns ") && sent.Contains("nodes=pve1,pve2") &&
            !sent.Contains("validation-delay="));
    }

    /// <summary>매핑·CPU 모델·알림 — 시스템 권한이 아니라 매핑 권한으로 보이고, 고칠 권한이 있어야 단추가 켜진다.</summary>
    private static async Task MappingAccessAsync(CheckContext c, Page? home)
    {
        c.Fake("version=9.2.31");
        await c.Wait(c.Session.Api.GetVersionAsync());
        var viewer = await MappingTabsAsync(c, home, "Mapping.Use", "mapping-viewer");
        var editor = await MappingTabsAsync(c, home, "Mapping.Modify", null);
        var system = await MappingTabsAsync(c, home, "Sys.Audit,Sys.Modify", null);
        var both = await MappingTabsAsync(c, home, "Mapping.Modify,Sys.AccessNetwork", null);
        c.Check("매핑 권한으로 보이는 메뉴", "보기만 · 알림 대상은 빼고 고침 · 없음 · 모두 고침", $"{viewer} | {editor} | {system} | {both}",
            viewer == "DcTab_Mappings:꺼짐 CpuModel_Tab:꺼짐 DcTab_Notifications:꺼짐/꺼짐" && editor == "DcTab_Mappings:추가 CpuModel_Tab:추가 DcTab_Notifications:꺼짐/추가" &&
            system == "" && both == "DcTab_Mappings:추가 CpuModel_Tab:추가 DcTab_Notifications:추가/추가");
        c.Fake("privs=0");
        c.Fake("version=0");
        await c.Wait(c.Session.Api.GetVersionAsync());
        await UsePermissionsAsync(c);
    }

    /// <summary>그 권한으로 연 데이터센터 — 매핑 권한으로 보는 메뉴마다 [추가]를 누를 수 있는지(알림은 대상/규칙).</summary>
    private static async Task<string> MappingTabsAsync(CheckContext c, Page? home, string privileges, string? shot)
    {
        c.Fake("privs=" + privileges);
        await UsePermissionsAsync(c);
        await c.Wait(AppServices.Navigator.PushViewAsync("창", DatacenterNavigator.Create(c.Session)));
        c.Pump(500);
        var window = c.Nav.CurrentPage;
        var found = new List<string>();
        foreach (var key in new[] { "DcTab_Mappings", "CpuModel_Tab", "DcTab_Notifications" })
        {
            await HomeAsync(c, window);
            var menu = Visible<ListBox>(c).First(list => list.Classes.Contains("nav"));
            if (!menu.Items.OfType<ListBoxItem>().Any(i => i.Tag is NavTab tab && tab.LabelKey == key)) continue;

            OpenTab(c, key);
            var add = Adds();
            if (key == "DcTab_Notifications")
            {
                if (shot is not null) c.Shot(shot);
                Click(c, "DcNotify_MatchersTab");
                c.Pump(500);
                add += "/" + Adds();
            }

            found.Add($"{key}:{add}");
        }

        await HomeAsync(c, home);
        return string.Join(" ", found);

        string Adds() => Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T("Action_Add")) is { } add ? add.IsEffectivelyEnabled ? "추가" : "꺼짐" : "-";
    }

    /// <summary>로그인할 때처럼 권한을 다시 읽는다.</summary>
    internal static async Task UsePermissionsAsync(CheckContext c)
    {
        var read = c.Session.Api.GetPermissionsSummaryAsync();
        await c.Wait(read);
        typeof(ServerSession).GetProperty(nameof(ServerSession.Permissions))!.SetValue(c.Session, read.Result);
    }

    // ---------------------------------------------------------------- 인증 영역

    /// <summary>수정 — 옛 방식·서버 기본값을 그대로 보이고, 고친 것만 보낸다.</summary>
    private static async Task RealmEditAsync(CheckContext c)
    {
        c.Fake("old_realm=1");
        await OpenDatacenterAsync(c, "DcTab_Realms");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "old-ldap"));
        SelectRow(c, "old-ldap");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        c.Shot("realm-old-ldap");
        var mode = Combo(c, "DcRealms_Mode").SelectedItem as string;
        Dialogs.HandleBack();
        c.Pump(300);
        var ldap = Edit(c, "old-ldap", ("Table_Comment", "본사"));
        var ad = Edit(c, "corp-ad", ("Table_Comment", "본사 AD"));
        c.Check("영역 설명만 고치기", "암호화(LDAPS)로 보이고 설명만 보냄 — 방식·대소문자 구분·동기화 기본값은 그대로", $"{mode} · {Text(ldap)} | {Text(ad)}",
            mode == "LDAPS" && Text(ldap) == "PUT /access/domains/old-ldap comment=본사 digest=realm1" && Text(ad) == "PUT /access/domains/corp-ad comment=본사 AD digest=realm1");

        SelectRow(c, "old-ldap");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        ClickAt(c, CheckBoxOf(c, "DcRealms_CheckConnection"));
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null || SheetError(c).Length > 0);
        c.Shot("realm-check-only");
        var tried = Text(Requests(c, clear: true).Single());
        c.Check("영역 연결 확인만", "바꿀 것이 없다고 거절되지 않게 지금 서버 주소를 함께 보냄", $"{tried} · 창 닫힘 {Dialogs.Sheet is null}",
            tried == "PUT /access/domains/old-ldap check-connection=1 server1=ldap.example.com digest=realm1" && Dialogs.Sheet is null);
        c.Fake("old_realm=0");
    }

    /// <summary>추가 — 고른 유형에 맞는 칸만 있다.</summary>
    private static async Task RealmAddAsync(CheckContext c)
    {
        c.Fake("version=9.2.31"); // audiences 는 9.2 부터
        await c.Wait(c.Session.Api.GetVersionAsync());
        await OpenDatacenterAsync(c, "DcTab_Realms");
        c.WaitFor(() => HasRow(c, "sso"));
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(300);
        PickItem(c, "Table_Type", "OpenID");
        Click(c, "Common_Ok");
        c.WaitFor(() => HasText(c, "DcRealms_IssuerUrl"));
        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(300);
        var labels = Fields().Select(field => field.LabelKey).ToList();
        if (labels.Contains("Sec_Audiences")) Field(c, "Sec_Audiences").BringIntoView();
        c.Pump(300);
        c.Shot("realm-add-openid");
        c.Check("OpenID 영역 추가", "제목이 유형의 이름이고, 2단계 인증 칸은 없고 audiences·userinfo 칸이 있음", string.Join(", ", labels),
            HasText(c, "DcRealms_AddTypeTitle", "OpenID Connect") && !labels.Contains("DcRealms_TfaType") && labels.Contains("Sec_Audiences") && labels.Contains("Sec_QueryUserInfo"));
        Dialogs.HandleBack();
        c.Fake("version=0");
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    /// <summary>동기화 — 지울 것을 끄면 none 을 보내고, 미리 보기는 로그를 보인 뒤 넣은 값 그대로 돌아온다.</summary>
    private static async Task RealmSyncAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Realms");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "corp-ldap"));
        SelectRow(c, "corp-ldap");
        Click(c, "DcRealms_Sync");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        c.Shot("realm-sync");
        var defaults = $"{CheckBoxOf(c, "DcRealms_VanishedAcl").IsChecked}/{CheckBoxOf(c, "DcRealms_VanishedEntry").IsChecked}";
        ClickAt(c, CheckBoxOf(c, "DcRealms_VanishedAcl"));
        ClickAt(c, CheckBoxOf(c, "DcRealms_VanishedEntry"));
        ClearRequests(c);
        Click(c, "Sec_Preview");
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel { TaskItem.IsRunning: false });
        c.Pump(300);
        c.Shot("realm-sync-preview");
        var preview = Requests(c, clear: true).Single();
        var log = (TaskLogViewModel)c.Nav.CurrentPage!.DataContext!;
        c.Check("동기화 미리 보기", "묻지 않고 dry-run=1, 끈 것은 none 으로 보내고 로그를 보임",
            $"처음 {defaults} · {Text(preview)} · '{log.Lines[0]}'",
            defaults == "True/True" && preview["dry-run"] == "1" && preview["remove-vanished"] == "none" && log.Lines[0].Contains("dry test run") &&
            !log.Lines.Any(l => l.Contains("deleting")));

        await BackAsync(c);
        c.WaitFor(() => Dialogs.Sheet is not null);
        var kept = $"{CheckBoxOf(c, "DcRealms_VanishedAcl").IsChecked}/{CheckBoxOf(c, "DcRealms_VanishedEntry").IsChecked}";
        ClickAt(c, CheckBoxOf(c, "DcRealms_VanishedEntry"));
        Click(c, "DcRealms_Sync");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("realm-sync-confirm");
        var question = Dialogs.Current!;
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel { TaskItem.IsRunning: false });
        c.Pump(300);
        var sent = Requests(c, clear: true).Single();
        c.Check("동기화", "미리 보기에서 넣은 값이 남고, 지울 것을 적어 붉은 단추로 한 번 묻고, 끝나면 로그", $"남은 값 {kept} · '{question.Message.Replace("\n", " / ")}' · {Text(sent)}",
            kept == "False/False" && question.IsDestructive && question.Message.Contains(L.T("DcRealms_VanishedEntry")) &&
            question.Message.Contains("corp-ldap") && sent["dry-run"] == "0" && sent["remove-vanished"] == "entry");
        await BackAsync(c);
        c.WaitFor(() => HasText(c, "DcRealms_Synced"));
        c.Shot("realm-synced");
        c.Check("로그를 닫으면", "영역 목록과 결과 글", L.T("DcRealms_Synced"), HasText(c, "DcRealms_Synced") && Dialogs.Sheet is null);
    }

    /// <summary>동기화 작업을 지금 — 작업에 정한 값으로, 정하지 않은 것은 영역의 기본값으로 시작한다.</summary>
    private static async Task SyncJobAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Realms");
        Click(c, "DcRealmJob_Tab");
        c.WaitFor(() => HasRow(c, "corp-ldap"));
        SelectRow(c, "corp-ldap");
        c.Check("동기화 작업의 대상", "서버의 값(both)이 아니라 뜻으로 보임", "", HasText(c, "DcRealms_SyncBoth"));
        if (WhyNot(c, "DcBackup_RunNow") is { } missing)
        {
            c.Check("동기화 작업 지금 실행", "단추가 있음", $"'{missing}'", false);
            if (!c.Desktop) Dialogs.HandleBack();
            return;
        }

        Act(c, "DcBackup_RunNow");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        c.Pump(300);
        c.Shot("realm-job-now");
        ClearRequests(c);
        Click(c, "DcRealms_Sync");
        c.WaitFor(() => Dialogs.Current is not null);
        var question = Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TaskLogViewModel { TaskItem.IsRunning: false });
        var sent = Text(Requests(c, clear: true).Single());
        await BackAsync(c);
        c.Check("동기화 작업 지금 실행", "작업의 범위(사용자)와 영역의 기본값(새 사용자 켜기·지울 것)으로 시작해, 묻고 돌린다", $"'{question.ReplaceLineEndings(" / ")}' · {sent}",
            question.Contains("corp-ldap") && sent == "POST /access/domains/corp-ldap/sync scope=users enable-new=1 remove-vanished=acl;entry dry-run=0");
    }
}
