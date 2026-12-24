using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     내 계정 — 로그인한 사용자의 암호·2단계 인증·API 토큰·권한을 사용자 탭을 거치지 않고 연다.
///     API 토큰으로 접속했으면 암호와 2단계 인증은 다룰 수 없어 뺀다.
/// </summary>
internal static class AccountActions
{
    private static string? Token(ProxmoxApiClient api) => api.Profile.AuthMode == AuthMode.ApiToken ? api.Profile.ApiTokenId : null;

    /// <summary>로그인한 사용자 — API 토큰으로 접속했으면 그 주인.</summary>
    internal static string User(ProxmoxApiClient api) => Token(api)?.Split('!')[0] ?? api.AuthenticatedUser ?? api.Profile.UserName;

    /// <summary>서버가 본인으로 치는지 — API 토큰으로 접속하면 그 주인도 본인이 아니다.</summary>
    internal static bool IsSelf(ProxmoxApiClient api, string userId) => Token(api) is null && userId == User(api);

    /// <summary>내 비밀번호를 적는 칸 — 서버는 root@pam 에게는 묻지 않고, 다른 사용자에게는 꼭 받는다.</summary>
    internal static IReadOnlyList<FormField> PasswordField(ProxmoxApiClient api, string key = "password") => api.IsRoot ? [] :
    [
        new FormField { Key = key, LabelKey = "DcUsers_MyPassword", Kind = FormFieldKind.Password, Required = true, Hint = UiText.T("DcUsers_MyPasswordHint", User(api)) }
    ];

    /// <param name="canEditUsers">User.Modify 가 있는지.</param>
    public static IReadOnlyList<TableAction> Create(ProxmoxApiClient api, bool canEditUsers)
    {
        var (token, user) = (Token(api), User(api));
        var actions = new List<TableAction>();
        if (token is null && UserActions.CanChangePassword(user))
            actions.Add(new TableAction
            {
                LabelKey = "DcUsers_Password", IconKey = "IconKey",
                Run = (_, owner) => UserActions.ChangePasswordAsync(api, user, owner)
            });
        if (token is null)
            actions.Add(new TableAction
            {
                LabelKey = "DcTab_Tfa", IconKey = "IconShield", Requires = api.Tfa.Feature(nameof(TfaApi.ListAsync)),
                Run = (_, owner) => Task.FromResult(AppUi.ShowView(owner, UiText.T("Mb_MyTfaTitle", user), Tfa(api, user)))
            });
        actions.Add(For(TokenActions.Open(api, canEditUsers), user));
        actions.Add(For(UserPermissions.Action(api, row => row["userid"]), token ?? user));
        return actions.Where(action => action.Requires is not { IsAvailable: false }).ToList();
    }

    /// <summary>사용자 표에서 줄을 골라 하는 작업을 정해진 사용자에게.</summary>
    private static TableAction For(TableAction action, string userId)
    {
        return action with
        {
            NeedsSelection = false,
            Run = (_, owner) => action.Run(new Dictionary<string, string> { ["userid"] = userId }, owner)
        };
    }

    private static TableSpec Tfa(ProxmoxApiClient api, string user)
    {
        return new TableSpec(async () => (await TfaState.WithLockAsync(api.Tfa.ListAsync())).Where(row => Value(row, "userid") == user).ToList(),
            AccessExtras.TfaColumns.Where(column => column.Key != "userid").ToList(), "Mb_MyTfaHint",
            [..AppParts.Current.TfaRegistration(api), ..AccessExtras.TfaActions(api)]);
    }
}
