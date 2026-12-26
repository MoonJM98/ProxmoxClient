using Avalonia.Controls;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Login;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class LookChecks
{
    /// <summary>2단계 인증은 지난번에 쓴 방식으로 열리고, 서버 편집은 고치던 것을 되돌릴 수 있다.</summary>
    private static async Task LoginAsync(CheckContext c)
    {
        var profile = new ConnectionProfile { Name = "tfa", Host = "127.0.0.1", Port = c.Port, UserName = "tfa@pam" };
        await AppServices.Profiles.SaveAsync(profile);
        AppServices.Profiles.RememberSecret(profile, "secret");
        c.Fake("tfa_yubico=1");

        var opened = new List<string>();
        await SignInAsync("Tfa_KindYubico", "ccccccfakeyubikeyotp");
        await SignInAsync("Tfa_KindRecovery", "1234-5678-9abc-def0");
        await SignInAsync(null, "ccccccfakeyubikeyotp");
        c.Check("2단계 인증 방식", "지난번에 쓴 방식으로 열림 — 복구 키는 비상용이라 기억하지 않음", string.Join(" → ", opened),
            opened.SequenceEqual(["Totp", "Yubico", "Yubico"]));

        await LoginChecks.LogoutAsync(c);
        await RevertAsync(c);

        async Task SignInAsync(string? kindKey, string code)
        {
            await LoginChecks.LogoutAsync(c);
            var list = (ProfilesViewModel)c.Nav.CurrentPage!.DataContext!;
            var item = list.Profiles.First(p => p.Profile.Id == profile.Id);
            if (c.Desktop)
            {
                list.SelectedServer = item;
                WaitTrusting(() => list is { Realms.Count: > 0, LoginPassword.Length: > 0 });
                Click(c, "LoginWindow_10");
            }
            else
            {
                ClickAt(c, Visible<Button>(c).First(b => b.CommandParameter == item && b.Classes.Contains("row")));
            }

            WaitTrusting(() => AppServices.Dialogs.Sheet is TfaDialog);
            c.Pump(300);
            opened.Add($"{((TfaDialog)AppServices.Dialogs.Sheet!).Kind}");
            c.Shot("tfa-" + opened.Count);
            if (kindKey is not null) ClickAt(c, Visible<RadioButton>(c).First(b => LabelOf(b) == L.T(kindKey)));
            Type(c, Visible<TextBox>(c).First(), code);
            Click(c, "Common_Ok");
            c.WaitFor(() => c.Nav.CurrentPage?.DataContext is not ProfilesViewModel, 15000);
            c.Pump(500);
        }

        // 처음 보는 인증서를 물으면 믿는다
        void WaitTrusting(Func<bool> ready) => c.WaitFor(() =>
        {
            AppServices.Dialogs.Current?.ConfirmCommand.Execute(null);
            return ready();
        }, 15000);
    }

    private static async Task RevertAsync(CheckContext c)
    {
        if (c.Desktop)
        {
            LoginGlow(c);
            Click(c, "Login_ServerManager");
            c.WaitFor(() => Visible<ListBox>(c).Any(list => list.SelectedItem is not null));
            Click(c, "ServerManagerWindow_03");
        }
        else
        {
            var list = (ProfilesViewModel)c.Nav.CurrentPage!.DataContext!;
            await c.Wait(list.EditCommand.ExecuteAsync(list.Profiles[0]));
        }

        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ProfileEditViewModel);
        c.Pump(800);
        if (!c.Desktop) SwitchInLine(c);
        var before = Values();
        var idle = Revert().IsEffectivelyEnabled;
        Type(c, Visible<TextBox>(c).First(), "고치던 이름");
        Type(c, Visible<TextBox>(c).ElementAt(1), "10.0.0.9");
        if (c.Desktop) Click(c, "ProfileDialog_12"); // 프록시 — 시스템 설정
        var edited = Values();
        var ready = Revert().IsEffectivelyEnabled;
        Revert().BringIntoView();
        c.Pump(300);
        c.Shot("server-edited");
        ClickAt(c, Revert());
        c.WaitFor(() => !Revert().IsEffectivelyEnabled);
        c.Pump(500);
        c.Shot("server-reverted");
        c.Check("서버 편집 — 되돌리기", "고치기 전에는 꺼짐, 누르면 처음 값으로", $"{before} → {edited} → {Values()} · 켜짐 {idle}/{ready}/{Revert().IsEffectivelyEnabled}",
            !idle && ready && edited != before && Values() == before && !Revert().IsEffectivelyEnabled);
        await BackAsync(c);

        Button Revert() => Visible<Button>(c).First(b => LabelOf(b) == L.T("OptionsTab_Revert"));
        string Values() => string.Join("/", Visible<TextBox>(c).Take(3).Select(box => box.Text)) + $"/{((ProfileEditViewModel)c.Nav.CurrentPage!.DataContext!).ProxyMode}";
    }
}
