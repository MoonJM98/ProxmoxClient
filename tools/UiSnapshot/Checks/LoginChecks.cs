using System.Web;
using Avalonia.Controls;
using Avalonia.Headless;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Main;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     OpenID 로그인 — 브라우저 대신 인증 기관의 답을 흉내 내, 비밀번호를 묻지 않고 그 계정으로 들어가는지 본다.
///     이름에 @ 가 든 계정(이메일 아이디)도 본다.
/// </summary>
public static class LoginChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        // 답을 받는 포트가 하나뿐이다 — 같은 컴퓨터에서 도는 다른 기기 배치의 검사와 번갈아 쓴다
        using var turn = new Mutex(false, "ProxmoxClient.LoginChecks");
        turn.WaitOne(TimeSpan.FromMinutes(3));
        var original = BrowserSignIn.Open;
        try
        {
            await LogoutAsync(c);
            if (c.Desktop) await DesktopAsync(c);
            else await PhoneAsync(c);
            c.Fake("login_as=sent");
            if (c.Desktop) await EmailAsync(c);
            else await EmailOnPhoneAsync(c);
        }
        finally
        {
            BrowserSignIn.Open = original;
            turn.ReleaseMutex();
        }
    }

    private static async Task PhoneAsync(CheckContext c)
    {
        var list = Profiles(c);
        await c.Wait(list.EditCommand.ExecuteAsync(list.Profiles[0]));
        var edit = (ProfileEditViewModel)c.Nav.CurrentPage!.DataContext!;
        c.WaitFor(() => edit.Realms.Any(r => r.Realm == "sso"));
        edit.SelectedRealm = edit.Realms.First(r => r.Realm == "sso");
        c.Pump(300);
        c.Shot("login-openid-edit");
        var fields = Visible<TextBox>(c).Count(); // 이름 · 주소 · 포트
        c.Check("OpenID 영역의 서버 편집", "아이디·비밀번호 칸 대신 안내", $"입력 칸 {fields}개", fields == 3 && Shows(c, "http://localhost:8766/"));
        Click(c, "Common_Save");
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext == list && list.Profiles.Count > 0 && Shows(c, L.T("OpenId_Account", "sso")));
        c.Check("아직 로그인하지 않은 서버", "브라우저로 로그인한다고 보임", list.Profiles[0].Account, Shows(c, L.T("OpenId_Account", "sso")));

        BrowserSignIn.Open = _ => Task.CompletedTask; // 브라우저를 그냥 닫음 — 답이 오지 않는다
        Connect(c);
        c.WaitFor(() => AppServices.Dialogs.BusyText == L.T("OpenId_Waiting"));
        c.Pump(300);
        c.Shot("login-openid-waiting");
        var waiting = AppServices.Dialogs.BusyText;
        AppServices.Dialogs.TryCancelBusy();
        c.WaitFor(() => !AppServices.Dialogs.IsBusyVisible);
        c.Check("브라우저 로그인 취소", "비밀번호를 묻지 않고 기다리다, 취소하면 목록으로", $"{waiting} → 창 '{AppServices.Dialogs.Current?.Message}'",
            waiting == L.T("OpenId_Waiting") && AppServices.Dialogs.Current is null && c.Nav.CurrentPage?.DataContext == list);

        Answer("error=access_denied&error_description=blocked");
        Connect(c);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        var refused = AppServices.Dialogs.Current?.Message;
        AppServices.Dialogs.TryCancelCurrent();
        c.Pump(200);
        c.Check("인증 기관이 거절", "까닭을 알림", refused ?? "없음", refused == L.T("OpenId_IdpError", "access_denied", "blocked"));

        Answer("code=good");
        Connect(c);
        CheckEntered(c);
        await LogoutAsync(c);
        c.WaitFor(() => Shows(c, "kim@sso"));
        c.Check("다녀온 뒤의 목록", "서버가 정한 아이디", list.Profiles[0].Account, list.Profiles[0].Account == "kim@sso");
    }

    private static async Task DesktopAsync(CheckContext c)
    {
        var login = Profiles(c);
        c.WaitFor(() => login.Realms.Any(r => r.Realm == "sso"));
        login.SelectedRealm = login.Realms.First(r => r.Realm == "sso");
        c.Pump(300);
        c.Shot("login-openid");
        var fields = Visible<TextBox>(c).Count();
        c.Check("OpenID 영역", "아이디·비밀번호 칸 대신 안내", $"입력 칸 {fields}개", fields == 0 && Shows(c, login.OpenIdHint));

        Answer("code=good");
        await c.Wait(login.SignInCommand.ExecuteAsync(null));
        CheckEntered(c);
        await LogoutAsync(c);
        c.WaitFor(() => login.IsOpenIdRealm);
        c.Check("다시 로그인할 때", "마지막에 쓴 영역이 골라져 있음", login.SelectedRealm?.Realm ?? "없음", login.IsOpenIdRealm);
    }

    private const string Email = "kim@example.com";

    /// <summary>이메일 아이디 — 고른 영역을 붙여 보내고, 다시 열어도 그대로 나뉜다. 영역까지 적으면 그것이 앞선다.</summary>
    private static async Task EmailAsync(CheckContext c)
    {
        var login = Profiles(c);
        login.SelectedRealm = login.Realms.First(r => r.Realm == "corp-ad");
        login.UserText = Email;
        var first = await SignInAsync();
        var (name, realm) = (login.UserText, login.SelectedRealm?.Realm);
        c.Shot("login-email");
        var again = await SignInAsync();
        login.UserText = "alice@pve";
        var typed = await SignInAsync();
        c.Check("이메일 아이디로 로그인", "고른 영역을 붙이고, 다시 열어도 같음 · 영역까지 적으면 그대로", $"{first} → '{name}' + {realm} → {again} · {typed}",
            first == Email + "@corp-ad" && name == Email && realm == "corp-ad" && again == first && typed == "alice@pve");

        // 들어간 계정(못 들어갔으면 까닭)
        async Task<string> SignInAsync()
        {
            login.LoginPassword = "secret";
            await c.Wait(login.SignInCommand.ExecuteAsync(null));
            if (c.Nav.CurrentPage?.DataContext is not MainViewModel main) return login.Status;

            var user = main.Session.UserDisplay;
            await LogoutAsync(c);
            c.WaitFor(() => login.Realms.Count > 2);
            return user;
        }
    }

    private static async Task EmailOnPhoneAsync(CheckContext c)
    {
        var list = Profiles(c);
        var edit = await OpenEditAsync();
        edit.SelectedRealm = edit.Realms.First(r => r.Realm == "corp-ad");
        edit.UserOnly = Email;
        c.Pump(300); // 아이디·비밀번호 칸이 나와 [저장]이 밀려난다
        Click(c, "Common_Save");
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext == list && list.Profiles.Count > 0 && list.Profiles[0].Account != "kim@sso");
        var saved = list.Profiles[0].Account;

        edit = await OpenEditAsync();
        var (name, realm) = (edit.UserOnly, edit.SelectedRealm?.Realm);
        c.Shot("login-email-edit");
        await BackAsync(c);
        c.WaitFor(() => list.IsLoaded);

        Connect(c);
        c.WaitFor(() => AppServices.Dialogs.Current is { HasInput: true });
        c.Window.KeyTextInput("secret");
        Confirm(c);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ClusterViewModel || AppServices.Dialogs.Current is not null);
        var user = (c.Nav.CurrentPage?.DataContext as ClusterViewModel)?.Session.UserDisplay ?? AppServices.Dialogs.Current?.Message;
        c.Check("이메일 아이디로 로그인", "고른 영역을 붙여 저장하고, 다시 열어도 그대로 나뉘고, 그 계정으로 들어감", $"{saved} → '{name}' + {realm} → {user}",
            saved == Email + "@corp-ad" && name == Email && realm == "corp-ad" && user == saved);

        async Task<ProfileEditViewModel> OpenEditAsync()
        {
            c.Pump(500); // 화면이 넘어가는 동안에는 열리지 않는다
            await c.Wait(list.EditCommand.ExecuteAsync(list.Profiles[0]));
            var opened = (ProfileEditViewModel)c.Nav.CurrentPage!.DataContext!;
            c.WaitFor(() => opened.Realms.Any(r => r.Realm == "corp-ad") && !opened.IsFetchingRealms);
            return opened;
        }
    }

    private static ProfilesViewModel Profiles(CheckContext c) => (ProfilesViewModel)c.Nav.CurrentPage!.DataContext!;

    /// <summary>목록의 첫 서버를 누른다.</summary>
    private static void Connect(CheckContext c)
    {
        var item = Profiles(c).Profiles[0];
        ClickAt(c, Visible<Button>(c).First(b => b.CommandParameter == item && b.Classes.Contains("row")));
    }

    /// <summary>브라우저가 열리면 인증 기관처럼 곧바로 앱이 기다리는 주소로 돌려보낸다.</summary>
    private static void Answer(string result)
    {
        BrowserSignIn.Open = address =>
        {
            var query = HttpUtility.ParseQueryString(address.Query);
            _ = Task.Run(async () =>
            {
                using var http = new HttpClient();
                await http.GetStringAsync($"{query["redirect_uri"]}?state={query["state"]}&{result}");
            });
            return Task.CompletedTask;
        };
    }

    private static void CheckEntered(CheckContext c)
    {
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is not ProfilesViewModel);
        c.Pump(500);
        c.Shot("login-openid-done");
        var user = c.Nav.CurrentPage?.DataContext switch
        {
            MainViewModel main => main.Session.UserDisplay,
            ClusterViewModel phone => phone.Session.UserDisplay,
            _ => "들어가지 못함"
        };
        c.Check("OpenID 로그인", "비밀번호를 묻지 않고 kim@sso 로 들어감", $"{user} · 창 '{AppServices.Dialogs.Current?.Message}'",
            user == "kim@sso" && AppServices.Dialogs.Current is null);
    }

    internal static async Task LogoutAsync(CheckContext c)
    {
        var leaving = AppServices.Navigator.PopAsync();
        c.WaitFor(() => leaving.IsCompleted || AppServices.Dialogs.Current is not null);
        if (AppServices.Dialogs.Current is not null) Confirm(c);
        await c.Wait(leaving);
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is ProfilesViewModel { IsLoaded: true });
        c.Pump(300);
    }
}
