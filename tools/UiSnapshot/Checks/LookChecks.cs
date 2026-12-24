using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Login;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     여러 화면에 걸친 모양 — 확인 줄, 본문의 왼쪽 선, 결과 글의 색, 같은 말, 제목, 그림, 옵션과 네트워크 입력 창.
///     환경 변수 ONLY=footers 처럼 쉼표로 일부만 돌릴 수 있다.
/// </summary>
public static partial class LookChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Page?, Task>)[]
                 {
                     ("footers", FootersAsync), ("keys", FooterKeysAsync), ("margins", MarginsAsync), ("near", NearTextAsync), ("results", ResultColorsAsync),
                     ("network", NetworkAsync), ("node", NodeOptionsAsync), ("datacenter", DatacenterOptionsAsync), ("words", WordsAsync),
                     ("titles", TitlesAsync), ("icons", IconsAsync), ("login", (context, _) => LoginAsync(context)) // 로그아웃하므로 마지막에
                 })
            if (only is null || only.Contains(name)) await check(c, home);
    }

    // ---------------------------------------------------------------- 결과 글의 색

    private static async Task ResultColorsAsync(CheckContext c, Page? home)
    {
        // 방화벽 켜고 끄기 — 거절 · 그사이 바뀜 · 됨
        await OpenAsync(c, 101, "firewall");
        c.WaitFor(() => FirewallSwitch(c)?.IsChecked is not null);
        var seen = new List<string>();
        foreach (var flag in new[] { "look_refuse=1", "look_refuse=0&stale=1", "stale=0" })
        {
            c.Fake(flag);
            if (FirewallSwitch(c)!.IsChecked == false) ClickAt(c, FirewallSwitch(c)!); // 거절되면 고른 값이 남아 있다
            ClickAt(c, Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T("FirewallWindow_02")));
            Confirm(c);
            c.WaitFor(() => Results(c).Count > 0);
            seen.Add(string.Join(" ", Results(c)));
            c.Shot("result-firewall-" + seen.Count);
        }

        c.Check("방화벽 켜고 끄기의 결과", "거절은 실패, 그사이 바뀐 것은 주의, 된 것은 잘됨", string.Join(" / ", seen),
            seen.Count == 3 && seen[0].StartsWith("Error:") && seen[0].Contains("403") && seen[1] == $"Warning:{L.T("Digest_Changed")}" &&
            seen[2].StartsWith("Good:"));
        await HomeAsync(c, home);

        // 복제 — 틀린 번호 · 진행 중 · 됨
        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("CloneWindow_01"), new CloneWindow(c.Session.Api, Guest(c, 100))));
        c.Pump(600);
        Type(c, Field(c, "CloneWindow_03"), "7");
        Click(c, "CloneWindow_11");
        var wrong = string.Join(" ", Results(c));
        c.Shot("result-clone-wrong");
        Type(c, Field(c, "CloneWindow_03"), "177");
        Click(c, "CloneWindow_11");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Guest2_CloneRunning", 177));
        var running = LevelOf(c, L.T("Guest2_CloneRunning", 177));
        c.WaitFor(() => HasText(c, "Guest2_Cloned", 177), 15000);
        c.Shot("result-clone-done");
        c.Check("복제의 결과", "틀린 번호는 실패, 하는 중은 흐린 글자, 끝나면 잘됨", $"{wrong} / {running} / {LevelOf(c, L.T("Guest2_Cloned", 177))}",
            wrong.StartsWith("Error:") && running == StatusLevel.Neutral && LevelOf(c, L.T("Guest2_Cloned", 177)) == StatusLevel.Good);
        await HomeAsync(c, home);

        // 백업 — 실패 · 됨
        await OpenAsync(c, 100, "backup");
        c.Fake("guest_task_fail=vzdump");
        Click(c, "BackupList_Now");
        foreach (var (key, args) in new[] { ("Guest2_BackupFailed", new object[] { "ERROR: unexpected status" }), ("Guest2_BackupDone", []) })
        {
            Click(c, "BackupWindow_12");
            Confirm(c);
            c.WaitFor(() => HasText(c, key, args), 15000);
            c.Shot("result-backup-" + (args.Length > 0 ? "failed" : "done"));
            var want = args.Length > 0 ? StatusLevel.Error : StatusLevel.Good;
            c.Check("백업의 결과", want.ToString(), $"{L.T(key, args)} → {LevelOf(c, L.T(key, args))}", LevelOf(c, L.T(key, args)) == want);
            c.Fake("guest_task_fail=none");
        }

        await HomeAsync(c, home);

        // 서버 편집의 인증서 확인 — 휴대폰에서도 결과가 보인다
        var profile = c.Session.Profile.Clone();
        profile.CertificateThumbprint = null;
        foreach (var port in new[] { c.Port + 1, c.Port })
        {
            profile.Port = port;
            var edit = new ProfileEditViewModel(profile);
            await c.Wait(AppServices.Navigator.PushAsync(edit));
            var good = port == c.Port;
            if (good) Confirm(c); // 처음 보는 인증서 — 신뢰
            c.WaitFor(() => !edit.IsVerifying && !edit.IsFetchingRealms);
            c.Pump(300);
            ClickAt(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("ProfileDialog_08")));
            c.WaitFor(() => !edit.IsVerifying && edit.Status.Length > 0);
            TextBlocks(c).FirstOrDefault(t => t.Text == edit.Status)?.BringIntoView();
            c.Pump(200);
            c.Shot(good ? "result-certificate" : "result-certificate-dead");
            c.Check("인증서 확인의 결과", good ? "확인했다고 화면에 보임" : "연결하지 못한 까닭이 화면에 보임", $"{edit.Status} → {LevelOf(c, edit.Status)}",
                LevelOf(c, edit.Status) == (good ? StatusLevel.Good : StatusLevel.Error));
            await HomeAsync(c, home);
        }

        // 설정 — 틀린 값
        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("AppSettingsWindow_01"), new AppSettingsPage(new AppSettings())));
        c.Pump(300);
        Type(c, Visible<TextBox>(c).First(), "0");
        Click(c, "AppSettingsWindow_12");
        c.Shot("result-settings");
        c.Check("설정의 틀린 값", "실패로 알림", string.Join(" ", Results(c)), Results(c) is [var error] && error == $"Error:{L.T("AppSettingsWindow_M02", AppSettings.MinRefreshIntervalSeconds, AppSettings.MaxRefreshIntervalSeconds)}");
        await HomeAsync(c, home);
    }

    private static CheckBox? FirewallSwitch(CheckContext c) =>
        Visible<CheckBox>(c).FirstOrDefault(b => (b.Content as string)?.StartsWith(L.T("FirewallWindow_03")) == true);

    /// <summary>그 글의 색이 뜻하는 것 — 화면에 없으면 null.</summary>
    private static StatusLevel? LevelOf(CheckContext c, string text)
    {
        return TextBlocks(c).FirstOrDefault(t => t.Text == text) is { } line ? LevelOf(line.Foreground) : null;
    }

    private static StatusLevel LevelOf(IBrush? brush)
    {
        return new[] { StatusLevel.Good, StatusLevel.Warning, StatusLevel.Error }.FirstOrDefault(level => ReferenceEquals(StatusChip.BrushOf(level), brush));
    }

    /// <summary>색이 있는 결과 글(뜻:글) — 표의 칩과 단추 글자는 빼고.</summary>
    internal static List<string> Results(CheckContext c)
    {
        return
        [
            .. TextBlocks(c).Where(t => !string.IsNullOrEmpty(t.Text) && LevelOf(t.Foreground) != StatusLevel.Neutral &&
                                        t.FindAncestorOfType<Button>() is null && t.FindAncestorOfType<ListBoxItem>() is null &&
                                        t.FindAncestorOfType<DataGridRow>() is null && t.FindAncestorOfType<GuestHeader>() is null)
                .Select(t => $"{LevelOf(t.Foreground)}:{t.Text}")
        ];
    }
}
