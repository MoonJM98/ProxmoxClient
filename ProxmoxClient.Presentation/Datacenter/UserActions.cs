using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Formatting;
using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>
///     사용자(로그인 계정) 추가·수정·암호 — 웹 UI dc/UserEdit.js·PasswordEdit 와 같은 칸과 규칙.
///     암호는 PVE 영역에서만 쓰며 8자 이상 + 확인 칸. 그룹은 목록에서 고르고, 만료일은 날짜(비우면 만료 없음).
///     수정할 때는 서버에서 사용자를 다시 읽어 그룹을 채우고, 바뀐 경우에만 groups 를 보낸다
///     (groups 를 보내면 서버는 그 목록으로 통째로 바꾸므로 빈 값이 가면 모든 그룹에서 빠진다).
/// </summary>
internal static class UserActions
{
    public const int MinPasswordLength = 8;

    /// <summary>자기 암호와 API 토큰은 권한이 없어도 다룬다.</summary>
    public static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, PermissionsInfo permissions)
    {
        var lacking = permissions.Missing("User.Modify");
        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => permissions.MissingForUsers, Run = (_, owner) => AddAsync(api, owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = _ => lacking,
                Run = (row, owner) => EditAsync(api, row!["userid"], owner)
            },
            DeleteAction(row => UiText.T("DcUsers_DeleteConfirm", row["userid"]),
                row => api.Users.DeleteAsync(row["userid"]), "DcUsers_Deleted",
                row => row["userid"] != "root@pam", "DcUsers_RootProtected") with { Lacks = _ => permissions.MissingForUsers },
            new TableAction
            {
                LabelKey = "DcUsers_Password", IconKey = "IconKey", NeedsSelection = true,
                AppliesTo = row => CanChangePassword(row["userid"]), BlockedKey = "DcUsers_PasswordRealmOnly",
                Lacks = row => row is null || AccountActions.IsSelf(api, row["userid"]) ? null : permissions.MissingForUsers,
                Run = (row, owner) => ChangePasswordAsync(api, row!["userid"], owner)
            },
            TokenActions.Open(api, lacking is null),
            UnlockTfaAction(api) with { Lacks = _ => lacking },
            UserPermissions.Action(api, row => row["userid"]) with
            {
                Lacks = row => row is null || AccountActions.IsSelf(api, row["userid"]) ? null : permissions.Missing("Sys.Audit")
            }
        ];
    }

    /// <summary>2단계 인증 잠금 풀기(PVE 8.0+ — 낮은 서버엔 버튼이 없다).</summary>
    private static TableAction UnlockTfaAction(ProxmoxApiClient api)
    {
        return new TableAction
        {
            LabelKey = "DcUsers_UnlockTfa", IconKey = "IconShield", NeedsSelection = true,
            AppliesTo = TfaState.IsLocked, BlockedKey = "Sec_TfaNotLocked",
            Requires = api.Users.Feature(nameof(UsersApi.UnlockTfaAsync)),
            Confirm = row => UiText.T("DcUsers_UnlockTfaConfirm", row!["userid"]),
            Run = async (row, _) =>
            {
                await api.Users.UnlockTfaAsync(row!["userid"]);
                return UiText.T("DcUsers_TfaUnlocked", row["userid"]);
            }
        };
    }

    // ------------------------------------------------------------ 추가

    private static async Task<string?> AddAsync(ProxmoxApiClient api, object? owner)
    {
        var realms = (await api.Realms.ListAsync()).Select(r => (r["realm"], r["realm"])).ToList();
        var groups = await GroupChoicesAsync(api);

        return await SubmitAsync(owner, "DcUsers_AddTitle",
        [
            new FormField
            {
                Key = "name", LabelKey = "DcUsers_UserName", Required = true, Trim = true,
                // 이메일 아이디에도 영역이 붙는다 — 영역까지 적은 것이면 두 번 붙은 것이 보인다
                LiveHint = values => values["name"].Contains('@') ? UiText.T("Sec_FullUserId", $"{values["name"]}@{values["realm"]}") : null
            },
            new FormField
            {
                Key = "realm", LabelKey = "DcTab_Realms", Kind = FormFieldKind.Choice, Choices = realms,
                Initial = realms.Any(r => r.Item1 == "pve") ? "pve" : realms.FirstOrDefault().Item1 ?? ""
            },
            new FormField { Key = "password", LabelKey = "DcUsers_InitialPassword", Kind = FormFieldKind.Password,
                Hint = UiText.T("DcUsers_PasswordPveOnly", MinPasswordLength) },
            new FormField { Key = "confirm", LabelKey = "DcUsers_ConfirmPassword", Kind = FormFieldKind.Password },
            new FormField { Key = "groups", LabelKey = "DcTab_Groups", Kind = FormFieldKind.MultiChoice,
                Choices = groups },
            ExpireField(""),
            new FormField { Key = "enable", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool, Initial = "1" },
            new FormField { Key = "comment", LabelKey = "Table_Comment" },
            new FormField { Key = "firstname", LabelKey = "Table_FirstName" },
            new FormField { Key = "lastname", LabelKey = "Table_LastName" },
            new FormField { Key = "email", LabelKey = "Table_Email", Trim = true }
        ], values =>
        {
            var form = NonEmpty(values);
            foreach (var key in new[] { "name", "realm", "password", "confirm", "expire" }) form.Remove(key);
            form["userid"] = $"{values["name"].Trim()}@{values["realm"]}";
            form["enable"] = values["enable"];
            // 암호는 PVE 영역만 — PAM·LDAP 등은 그 인증 시스템의 암호를 쓴다
            if (values["realm"] == "pve" && values["password"].Length > 0) form["password"] = values["password"];
            if (ExpireDate.Changed(values["expire"], "") is { } expire) form["expire"] = expire;
            return api.Users.CreateAsync(form);
        }, "DcUsers_Added", validate: values => ValidateNew(values));
    }

    private static string? ValidateNew(IReadOnlyDictionary<string, string> values)
    {
        if (values["realm"] == "pve" && PasswordProblem(values["password"], values["confirm"]) is { } problem)
            return problem;
        return ValidateCommon(values);
    }

    private static string? ValidateCommon(IReadOnlyDictionary<string, string> values)
    {
        return ExpireProblem(values["expire"]) ??
               (values["email"].Trim() is { Length: > 0 } email && !email.Contains('@') ? UiText.T("DcOpt_BadEmail") : null);
    }

    /// <summary>웹 UI 와 같이 8자 이상 + 확인 칸 일치.</summary>
    public static string? PasswordProblem(string password, string confirm)
    {
        if (password.Length < MinPasswordLength) return UiText.T("DcUsers_PasswordShort", MinPasswordLength);
        return password == confirm ? null : UiText.T("Ct_PasswordMismatch");
    }

    // ------------------------------------------------------------ 수정

    private static async Task<string?> EditAsync(ProxmoxApiClient api, string userId, object? owner)
    {
        // 목록 행에는 그룹·키가 없을 수 있으므로(서버 버전·full 여부) 사용자 한 명을 다시 읽는다
        var user = await api.Users.GetAsync(userId);
        string Value(string key) => user.TryGetValue(key, out var v) ? v : string.Empty;
        var currentGroups = NormalizeList(Value("groups"));
        var groups = await GroupChoicesAsync(api);

        List<FormField> fields =
        [
            new() { Key = "groups", LabelKey = "DcTab_Groups", Kind = FormFieldKind.MultiChoice,
                Choices = groups, Initial = currentGroups },
            ExpireField(Value("expire")),
            new() { Key = "enable", LabelKey = "Table_Enabled", Kind = FormFieldKind.Bool,
                Initial = Value("enable") is "0" ? "0" : "1" },
            new() { Key = "comment", LabelKey = "Table_Comment", Initial = Value("comment") },
            new() { Key = "firstname", LabelKey = "Table_FirstName", Initial = Value("firstname") },
            new() { Key = "lastname", LabelKey = "Table_LastName", Initial = Value("lastname") },
            new() { Key = "email", LabelKey = "Table_Email", Initial = Value("email"), Trim = true }
        ];
        if (TfaState.KeyIds(Value("keys")) is { } keys)
            fields.Add(new FormField { Key = "_keys", LabelKey = $"{UiText.T("DcUsers_KeyIds")}: {keys}", Kind = FormFieldKind.Section });

        return await SubmitAsync(owner, UiText.T("DcUsers_EditTitle", userId), fields, async values =>
        {
            // 고친 것만 보낸다 — 이 API 에는 digest 가 없어, 그사이 다른 사람이 바꾼 칸을 되돌리지 않게.
            // delete 도 없다 — 비운 칸은 빈 문자열로 보내 지운다(웹 UI 와 같다)
            var form = fields.Where(f => f.IsInput && values[f.Key] != f.Initial)
                .ToDictionary(f => f.Key, f => values[f.Key], StringComparer.Ordinal);
            form.Remove("expire");
            if (ExpireDate.Changed(values["expire"], Value("expire")) is { } expire) form["expire"] = expire;
            form.Remove("groups");
            if (NormalizeList(values["groups"]) != currentGroups) form["groups"] = NormalizeList(values["groups"]);
            return form.Count == 0 ? string.Empty : await api.Users.UpdateAsync(userId, form);
        }, "DcUsers_Updated", titleIsKey: false, validate: ValidateCommon);
    }

    /// <summary>"a, b" 또는 "a,b" → "a,b"(이름순) — 바뀌었는지 비교용.</summary>
    private static string NormalizeList(string text)
    {
        return string.Join(',', text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .OrderBy(g => g, StringComparer.Ordinal));
    }

    private static async Task<IReadOnlyList<(string, string)>> GroupChoicesAsync(ProxmoxApiClient api)
    {
        return (await api.Access.ListGroupsAsync()).Select(r => r["groupid"])
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase).Select(g => (g, g)).ToList();
    }

    // ------------------------------------------------------------ 만료일

    /// <summary>만료 칸 — 날짜로만 고치므로 지금 끝나는 시각을 안내에 적는다.</summary>
    /// <param name="initial">권하는 날짜 — 없으면 지금 만료.</param>
    /// <param name="rules">지킬 것이 더 있으면 다음 줄에 적는다.</param>
    internal static FormField ExpireField(string epoch, bool required = false, string? initial = null, string? rules = null)
    {
        var hint = required ? ExpireDate.Format : UiText.T("DcUsers_ExpireHint", ExpireDate.Format);
        if (ExpireDate.Time(epoch) is { } now) hint += $" · {UiText.T("Sec_ExpiresNow", TimeFormatter.Minutes(now))}";
        if (rules is not null) hint += $"\n{rules}";
        return new FormField { Key = "expire", LabelKey = "Table_Expires", Required = required, Initial = initial ?? ExpireDate.Text(epoch), Hint = hint };
    }

    /// <summary>형식이 틀렸으면 그 까닭.</summary>
    internal static string? ExpireProblem(string text)
    {
        return ExpireDate.Epoch(text) is null ? UiText.T("DcUsers_BadExpire", ExpireDate.Format) : null;
    }

    // ------------------------------------------------------------ 암호

    /// <summary>암호를 서버가 가진 영역(PAM·PVE)인지 — 다른 영역의 암호는 그 인증 서버에 있다.</summary>
    internal static bool CanChangePassword(string userId)
    {
        return userId.EndsWith("@pam", StringComparison.Ordinal) || userId.EndsWith("@pve", StringComparison.Ordinal);
    }

    /// <summary>암호 변경(PUT access/password) — PAM·PVE 영역만. 새 암호는 8자 이상 + 확인.</summary>
    internal static async Task<string?> ChangePasswordAsync(ProxmoxApiClient api, string userId, object? owner)
    {
        // 내 암호 확인(confirmation-password)은 8.1+ — 낮은 서버엔 입력 창이 이 칸을 빼 준다(target)
        return await SubmitAsync(owner, UiText.T("DcUsers_PasswordTitle", userId),
        [
            ..AccountActions.PasswordField(api, "confirmation-password"),
            new FormField { Key = "password", LabelKey = "DcUsers_NewPassword", Kind = FormFieldKind.Password,
                Required = true },
            new FormField { Key = "confirm", LabelKey = "DcUsers_ConfirmPassword", Kind = FormFieldKind.Password,
                Required = true }
        ], async values =>
        {
            var form = NonEmpty(values);
            form.Remove("confirm");
            return await api.Users.ChangePasswordAsync(userId, form);
        }, "DcUsers_PasswordChanged", titleIsKey: false,
            validate: values => PasswordProblem(values["password"], values["confirm"]),
            target: api.Users.Feature(nameof(UsersApi.ChangePasswordAsync)));
    }
}
