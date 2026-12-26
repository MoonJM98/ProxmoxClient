using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Files;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Settings;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>SFTP 연결·SSH 키 화면 — 저장한 것이 없을 때의 안내, 스크롤 밖에 늘 보이는 단추, Enter.</summary>
public static class SftpChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await FirstConnectionAsync(c);
        await SettingsAsync(c);
        await KeyPageAsync(c);
        await HomeAsync(c, home);
    }

    /// <summary>저장한 것이 하나도 없는 채 연 화면에서 계정과 접속을 만들어 연결을 고르기까지.</summary>
    private static async Task FirstConnectionAsync(CheckContext c)
    {
        var before = c.Nav.CurrentPage;
        var chosen = Open(c, "SftpProfilesWindow", null, AppServices.Navigator);
        c.Shot("sftp-empty");
        c.Check("저장한 접속이 없음", "빈 칸 대신 안내와 [추가], 저장할 것이 없어 [저장]은 꺼짐", $"입력 칸 {Visible<TextBox>(c).Count()}개 · 저장 {Named(c, "Sftp_SaveProfile").IsEnabled}",
            HasText(c, "Files_NoSftpConnections") && !Visible<TextBox>(c).Any() && !Named(c, "Sftp_SaveProfile").IsEnabled && !Named(c, "Sftp_UseForGuest").IsEnabled);

        Click(c, "Sftp_Add");
        c.Shot("sftp-new");
        if (!PlatformInfo.IsTouch) c.Window.KeyTextInput("web-01"); // [추가]를 누르고 바로 친다
        else Type(c, Box(c, "Sftp_ProfileName"), "web-01");
        c.Pump(100);
        c.Check("[추가]", PlatformInfo.IsTouch ? "빈 입력 칸이 나옴" : "빈 입력 칸이 나오고 이름부터 칠 수 있음", $"{Box(c, "Sftp_ProfileName").Text}", Box(c, "Sftp_ProfileName").Text == "web-01");
        Footer(c, "SFTP 연결", "Sftp_Close", "Sftp_SaveProfile", "Sftp_UseForGuest");
        Type(c, Box(c, "Sftp_Host"), "192.168.10.21");

        Click(c, "Sftp_ManageAccounts");
        c.Shot("sftp-new-account");
        c.Check("계정이 없을 때 [계정 관리…]", "바로 새 계정을 적는다", $"{SubTabs(c).Single(tab => tab.IsSelected).Content} · 저장 {Named(c, "Sftp_SaveProfile").IsEnabled}",
            SubTab(c, "Sftp_Accounts").IsSelected && Box(c, "Sftp_User").Text is null or "" && Named(c, "Sftp_SaveProfile").IsEnabled && !Visible<Button>(c).Any(b => LabelOf(b) == L.T("Sftp_UseForGuest")));
        Type(c, Box(c, "Sftp_ProfileName"), "배포 계정");
        Type(c, Box(c, "Sftp_User"), "deploy");
        ClickAt(c, SubTab(c, "Sftp_Connections"));
        Click(c, "Sftp_ManageAccounts");
        c.Check("적던 계정을 두고 접속에 다녀옴", "[계정 관리…]로 돌아와도 적던 것이 남음", $"{Box(c, "Sftp_ProfileName").Text} · {Box(c, "Sftp_User").Text}",
            Box(c, "Sftp_ProfileName").Text == "배포 계정" && Box(c, "Sftp_User").Text == "deploy");
        Box(c, "Sftp_User").Focus();
        Enter(c);
        c.WaitFor(() => HasText(c, "Sftp_Saved"));
        c.Shot("sftp-account-saved");
        c.Check("계정을 적고 Enter", "저장됐다고 알림", string.Join(", ", Settings().SftpAccounts.Values.Select(a => $"{a.Name} {a.UserName}")),
            HasText(c, "Sftp_Saved") && Settings().SftpAccounts.Values.Single() is { Name: "배포 계정", UserName: "deploy" });

        ClickAt(c, SubTab(c, "Sftp_Connections"));
        c.Shot("sftp-ready");
        c.Check("접속 프로필로 돌아옴", "적던 것이 남고 방금 만든 계정이 골라져 있음", $"{Box(c, "Sftp_ProfileName").Text} · {Box(c, "Sftp_Host").Text} · {Visible<ComboBox>(c).Single().SelectedItem} · 결과 글 {HasText(c, "Sftp_Saved")}",
            Box(c, "Sftp_ProfileName").Text == "web-01" && Box(c, "Sftp_Host").Text == "192.168.10.21" && $"{Visible<ComboBox>(c).Single().SelectedItem}" == "배포 계정" && !HasText(c, "Sftp_Saved"));
        Click(c, "Sftp_UseForGuest");
        c.WaitFor(() => c.Nav.CurrentPage == before);
        var result = $"{chosen.GetType().GetProperty("Result")!.GetValue(chosen)}";
        c.Check("[이 게스트에 연결]", "접속을 저장하고 돌려주며 닫힘", result, result.Contains("배포 계정") && Settings().SftpConnections.Values.Single() is { Name: "web-01", Host: "192.168.10.21", Port: 22 });
    }

    /// <summary>앱 설정의 SFTP 탭 — 그 화면의 스크롤 안에 있어도 아래 단추가 붙박여 있고, Enter 는 설정이 아니라 접속을 저장한다.</summary>
    private static async Task SettingsAsync(CheckContext c)
    {
        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), new AppSettingsPage(c.Session.Settings)));
        c.Pump(500);
        var page = c.Nav.CurrentPage;
        ClickAt(c, Visible<ListBoxItem>(c).First(tab => LabelOf(tab) == L.T("Settings_Sftp")));
        c.Pump(500);
        ClickAt(c, SubTab(c, "Sftp_Accounts"));
        c.Check("저장한 계정이 있을 때", "맨 위 것이 목록에도 골라져 있음", string.Join(", ", Visible<ListBoxItem>(c).Where(i => i is { IsSelected: true, Content: SftpAccountProfile }).Select(LabelOf)),
            Visible<ListBoxItem>(c).Any(i => i is { IsSelected: true, Content: SftpAccountProfile { Name: "배포 계정" } }) && Box(c, "Sftp_ProfileName").Text == "배포 계정");
        Visible<ComboBox>(c).Single().SelectedIndex = 3; // 인증서 — 칸이 가장 많다
        var height = c.Window.Height;
        if (c.Desktop) c.Window.Height = 480;
        c.Pump(300);
        c.Shot("sftp-settings-account");
        Footer(c, "설정의 SFTP", "Sftp_Close", "Sftp_SaveProfile");
        var save = Named(c, "Sftp_SaveProfile");
        var top = CenterOf(c, save);
        var form = Visible<ScrollViewer>(c).Where(s => s.FindAncestorOfType<ComboBox>() is null).MaxBy(s => s.Extent.Height - s.Viewport.Height)!;
        form.ScrollToEnd();
        c.Pump(300);
        c.Shot("sftp-settings-scrolled");
        c.Check("칸이 많아 넘칠 때", "칸만 밀리고 [저장]은 그 자리", $"넘침 {form.Extent.Height - form.Viewport.Height:0} · {top} → {CenterOf(c, save)}", form.Extent.Height > form.Viewport.Height && CenterOf(c, save) == top);
        c.Window.Height = height;
        c.Pump(300);
        if (PlatformInfo.IsTouch) Keyboard(c, save);

        ClickAt(c, SubTab(c, "Sftp_Connections"));
        Type(c, Box(c, "Sftp_Host"), "192.168.10.99");
        Enter(c);
        c.WaitFor(() => HasText(c, "Sftp_Saved"));
        c.Shot("sftp-settings-enter");
        c.Check("설정에서 주소를 적고 Enter", "접속이 저장됐다고 알리고 설정 화면은 그대로", $"{Settings().SftpConnections.Values.Single().Host} · 저장했습니다 {HasText(c, "Sftp_Saved")} · 화면 {c.Nav.CurrentPage == page}",
            Settings().SftpConnections.Values.Single().Host == "192.168.10.99" && HasText(c, "Sftp_Saved") && c.Nav.CurrentPage == page);
        await BackAsync(c);
    }

    /// <summary>화면 키보드가 올라와도 적는 칸과 [저장]이 그 위에 있다.</summary>
    private static void Keyboard(CheckContext c, Button save)
    {
        const double keyboard = 300;
        var shell = c.Window.GetVisualDescendants().OfType<AppShell>().First();
        var box = Visible<TextBox>(c).Last();
        box.Focus();
        shell.ApplyKeyboardInset(keyboard);
        c.Pump(600);
        c.Shot("sftp-settings-keyboard");
        var limit = c.Window.ClientSize.Height - keyboard;
        c.Check("설정의 SFTP 에서 화면 키보드가 올라옴", "맨 아래 칸도, [저장]도 키보드 위에 보임", $"칸 {CenterOf(c, box).Y:0} · 저장 {CenterOf(c, save).Y:0} · 키보드 {limit:0}",
            CenterOf(c, box).Y < CenterOf(c, save).Y - save.Bounds.Height && CenterOf(c, save).Y + save.Bounds.Height / 2 <= limit);
        shell.ApplyKeyboardInset(0);
        c.Pump(300);
    }

    private static async Task KeyPageAsync(CheckContext c)
    {
        var result = Open(c, "SshKeySetupWindow", "", null, "root", false, false, AppServices.Navigator);
        ClickAt(c, SubTab(c, "SshSetup_GenerationTab"));
        c.Shot("ssh-generate");
        Footer(c, "SSH 새 키", "Sftp_Close", "SshSetup_Generate");
        ClickAt(c, SubTab(c, "SshSetup_RegistrationTab"));
        c.Shot("ssh-register");
        c.Check("SSH 등록 탭", "[생성]은 새 키 탭에만", string.Join(" · ", SubTabs(c).Select(LabelOf)), !Visible<Button>(c).Any(b => LabelOf(b) == L.T("SshSetup_Generate")));

        var key = Path.Combine(AppServices.ProfilesDirectory!, "id_u2"); // 검사가 끝나면 함께 지우는 폴더
        ClickAt(c, SubTab(c, "SshSetup_GenerationTab"));
        Type(c, Visible<TextBox>(c).First(box => box.Text?.Contains("id_") == true), key);
        Type(c, Box(c, "SshSetup_NewPassphrase"), "한글 암호");
        Type(c, Box(c, "SshSetup_ConfirmPassphrase"), "한글 암호");
        Enter(c);
        c.WaitFor(() => HasText(c, "SshSetup_Generated", key), 30000);
        c.Shot("ssh-made");
        c.Check("경로를 적고 Enter", "키를 만들고 등록 탭으로", $"{File.Exists(key)} · {SubTabs(c).Single(tab => tab.IsSelected).Content}", File.Exists(key) && SubTab(c, "SshSetup_RegistrationTab").IsSelected);

        ClickAt(c, Named(c, "SshSetup_ReadPublicKey"));
        c.WaitFor(() => HasText(c, "SshSetup_PublicKeyReady"), 30000);
        c.Shot("ssh-read-again");
        c.Check("한글 암호로 만든 RSA 키", "같은 암호로 다시 읽음", $"공개키를 읽었습니다 {HasText(c, "SshSetup_PublicKeyReady")}", HasText(c, "SshSetup_PublicKeyReady"));
        await BackAsync(c);
        c.WaitFor(() => result.IsCompleted);
    }

    // ------------------------------------------------------------ 도우미

    /// <summary>아래 단추 줄 — 화면 안에 있고 [닫기]부터 주 단추까지 순서대로. 휴대폰은 [닫기] 없이 폭 가득.</summary>
    private static void Footer(CheckContext c, string screen, params string[] keys)
    {
        var buttons = (c.Desktop ? keys : keys[1..]).Select(key => Named(c, key)).ToList();
        var places = buttons.Select(b => new Rect(b.TranslatePoint(default, c.Window)!.Value, b.Bounds.Size)).ToList();
        var width = places[^1].Right - places[0].X;
        var inOrder = places.Zip(places.Skip(1)).All(pair => pair.First.Right < pair.Second.X && pair.First.Y == pair.Second.Y);
        var inside = places[^1].Bottom <= c.Window.ClientSize.Height && places[^1].Right <= c.Window.ClientSize.Width;
        c.Check($"{screen}의 아래 단추", c.Desktop ? "[닫기]가 왼쪽, 주 단추가 맨 오른쪽" : "주 단추가 맨 오른쪽, [닫기] 없이 폭 가득·48 이상",
            $"{string.Join(" · ", buttons.Select(LabelOf))} · {places[^1]}",
            inOrder && inside && buttons[^1].Classes.Contains("accent") && buttons.Count(b => b.Classes.Contains("accent")) == 1
            && (c.Desktop || width >= c.Window.ClientSize.Width - 24 && places.All(p => p.Height >= 48) && !Visible<Button>(c).Any(b => LabelOf(b) == L.T(keys[0]))));
    }

    private static Button Named(CheckContext c, string key) => Visible<Button>(c).First(b => b.FindAncestorOfType<EmptyNote>() is null && LabelOf(b) == L.T(key));

    /// <summary>이름표 바로 다음의 입력 칸.</summary>
    private static TextBox Box(CheckContext c, string label)
    {
        var name = TextBlocks(c).First(t => t.Text == L.T(label));
        var parts = ((Panel)name.Parent!).Children;
        return (TextBox)parts[parts.IndexOf(name) + 1];
    }

    private static void Enter(CheckContext c)
    {
        c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Pump(300);
    }

    private static ConsoleSettings Settings() => new ConsoleSettingsStore().LoadAsync().GetAwaiter().GetResult();

    /// <summary>앱 안에서만 여는(internal) 화면이라 이름으로 찾아 연다.</summary>
    private static Task Open(CheckContext c, string window, params object?[] arguments)
    {
        var shown = (Task)typeof(AppServices).Assembly.GetType("ProxmoxClient.UI.Views.Files." + window)!.GetMethod("ShowAsync")!.Invoke(null, arguments)!;
        c.Pump(800);
        return shown;
    }
}
