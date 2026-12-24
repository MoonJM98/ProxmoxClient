using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Formatting;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>API 토큰 — 사용자별 창과 모든 사용자의 표가 같은 작업을 쓴다. 비밀 값은 만들거나 다시 발급할 때 한 번만 받는다.</summary>
internal static class TokenActions
{
    /// <summary>곧 만료된다고 알릴 남은 날.</summary>
    private const int SoonDays = 30;

    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "userid", HeaderKey = "Mb_AclUser", Width = 150, Mobile = MobileColumn.Detail },
        new() { Key = "tokenid", HeaderKey = "Rs_Token", Width = 140, Mobile = MobileColumn.Title, MobileText = Id },
        new()
        {
            Key = "expire", HeaderKey = "Table_Expires", Width = 140, Format = TableFormats.EpochMinutes,
            Blank = _ => UiText.T("Rs_NeverExpires"), Mobile = MobileColumn.Summary,
            MobileText = row => ExpireDate.Time(Value(row, "expire")) is null ? UiText.T("Rs_NeverExpires")
                : $"{UiText.T("Table_Expires")} {TableFormats.EpochMinutes(row["expire"])}"
        },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 100, HideWhenEmpty = true, Mobile = MobileColumn.Status },
        new() { Key = "privsep", HeaderKey = "DcTokens_PrivSep", Width = 90, Format = TableFormats.Flag, Mobile = MobileColumn.Detail },
        new() { Key = "comment", HeaderKey = "Table_Comment", Width = 0, Mobile = MobileColumn.Summary }
    ];

    /// <summary>데이터센터의 'API 토큰' — 볼 수 있는 모든 사용자의 토큰을 만료가 빠른 것부터.</summary>
    /// <param name="canEdit">User.Modify — 없으면 자기 토큰만 고친다.</param>
    public static TableSpec All(ProxmoxApiClient api, bool canEdit)
    {
        return new TableSpec(async () => Rows(await api.Users.ListAllTokensAsync(), DateTime.Now), Columns, "Rs_TokensHint", Actions(api, canEdit));
    }

    /// <summary>만료가 빠른 것부터, 만료가 없는 것은 뒤에 — 만료됐거나 곧 만료될 것은 상태로 알린다.</summary>
    internal static IReadOnlyList<Row> Rows(IReadOnlyList<Row> tokens, DateTime now)
    {
        return tokens
            .OrderBy(t => ExpireDate.Time(Value(t, "expire")) ?? DateTime.MaxValue)
            .ThenBy(Id, StringComparer.OrdinalIgnoreCase)
            .Select(Row (t) => new Dictionary<string, string>(t)
            {
                ["_state"] = ExpireDate.Time(Value(t, "expire")) is not { } end || end > now.AddDays(SoonDays) ? "" : end <= now ? "expired" : "expiring"
            })
            .ToList();
    }

    private static string Id(Row token) => $"{token["userid"]}!{token["tokenid"]}";

    /// <summary>사용자 탭의 'API 토큰' 버튼 — 고른 사용자의 토큰을 따로 띄운 창에서 관리한다.</summary>
    /// <param name="canEdit">User.Modify — 자기 토큰은 없어도 고친다.</param>
    public static TableAction Open(ProxmoxApiClient api, bool canEdit)
    {
        return new TableAction
        {
            LabelKey = "DcTokens_Button", IconKey = "IconTicket", NeedsSelection = true,
            Run = (row, owner) =>
            {
                var user = row!["userid"];
                return Task.FromResult(AppUi.ShowView(owner, UiText.T("DcTokens_Title", user),
                    new TableSpec(async () => Rows((await api.Users.ListTokensAsync(user))
                            .Select(Row (token) => new Dictionary<string, string>(token) { ["userid"] = user }).ToList(), DateTime.Now),
                        Columns.Where(column => column.Key != "userid").ToList(), "DcTokens_Hint", Actions(api, canEdit, user))));
            }
        };
    }

    /// <param name="user">이 사용자의 토큰만 다루는 창. 없으면 줄의 사용자이고, 추가할 때 고른다.</param>
    private static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, bool canEdit, string? user = null)
    {
        var me = AccountActions.User(api);
        var own = api.Profile.AuthMode != AuthMode.ApiToken; // 토큰으로 접속하면 서버가 그 주인으로 치지 않는다
        string? Needs(string owner) => canEdit || own && owner == me ? null : "User.Modify";
        string? Lacks(Row? row) => row is null ? null : Needs(row["userid"]);

        return
        [
            new TableAction
            {
                LabelKey = "Action_Add", IconKey = "IconPlus", Lacks = _ => Needs(user ?? me),
                Run = (_, owner) => AddAsync(api, user ?? (canEdit ? null : me), owner)
            },
            new TableAction
            {
                LabelKey = "Action_Edit", IconKey = "IconPencil", NeedsSelection = true, Lacks = Lacks,
                Run = (row, owner) => EditAsync(api, row!, owner)
            },
            // 같은 토큰 ID·권한을 둔 채 비밀 값만 바꾼다(PVE 9.1+ — 낮은 서버엔 버튼이 없다)
            new TableAction
            {
                LabelKey = "DcTokens_Regenerate", IconKey = "IconRefresh", NeedsSelection = true, Lacks = Lacks,
                Requires = api.Users.Feature(nameof(UsersApi.RegenerateTokenAsync), "regenerate"),
                Confirm = row => UiText.T("DcTokens_RegenerateConfirm", Id(row!)),
                Run = async (row, owner) => await ShowSecretAsync(owner, Id(row!),
                    await api.Users.RegenerateTokenAsync(row!["userid"], row["tokenid"], new Dictionary<string, string>()))
            },
            UserPermissions.Action(api, Id),
            DeleteAction(row => UiText.T("DcTokens_DeleteConfirm", Id(row)),
                row => api.Users.DeleteTokenAsync(row["userid"], row["tokenid"]), "DcTokens_Deleted") with { Lacks = Lacks }
        ];
    }

    /// <param name="user">없으면 창에서 고른다.</param>
    private static async Task<string?> AddAsync(ProxmoxApiClient api, string? user, object? owner)
    {
        var policy = await PolicyAsync(api);
        var now = DateTime.Now;
        List<FormField> fields = [];
        if (user is null)
            fields.Add(new FormField { Key = "userid", LabelKey = "Mb_AclUser", Kind = FormFieldKind.Choice, Initial = AccountActions.User(api),
                Choices = (await api.Users.ListAsync()).Select(u => (u["userid"], u["userid"])).Order().ToList() });
        fields.Add(new FormField { Key = "tokenid", LabelKey = "Table_Name", Required = true });
        fields.Add(policy.RequiresPrivsep
            ? FixedPrivsep()
            : new FormField { Key = "privsep", LabelKey = "DcTokens_PrivSep", Kind = FormFieldKind.Bool, Initial = "1" });
        fields.Add(policy.UnderADay
            ? SecondsField(policy, null, now)
            : UserActions.ExpireField("", policy.RequiresExpiry, policy.Latest(now)?.ToString(ExpireDate.Format, CultureInfo.InvariantCulture),
                Rules(policy, "", now)));
        fields.Add(new FormField { Key = "comment", LabelKey = "Table_Comment" });

        Row? created = null;
        var title = user is null ? UiText.T("Rs_TokenAddTitle") : UiText.T("DcTokens_AddTitle", user);
        var sent = await AppUi.SubmitFormAsync(owner, title, fields, async values =>
        {
            var form = new Dictionary<string, string> { ["privsep"] = values.GetValueOrDefault("privsep", "1") };
            if (values["comment"].Length > 0) form["comment"] = values["comment"];
            if (NewExpire(policy, values, "") is { } expire) form["expire"] = expire;
            created = await api.Users.CreateTokenAsync(user ?? values["userid"], values["tokenid"], form);
        }, values => ExpireProblem(policy, values, "", DateTime.Now));
        if (sent is null || created is null) return null;

        await AppUi.ShowTokenSecretAsync(owner, Value(created, "full-tokenid"), Value(created, "value"));
        return UiText.T("DcTokens_Added");
    }

    private static async Task<string?> EditAsync(ProxmoxApiClient api, Row row, object? owner)
    {
        var policy = await PolicyAsync(api);
        var (user, id, epoch, privsep) = (row["userid"], row["tokenid"], Value(row, "expire"), Value(row, "privsep") is "0" ? "0" : "1");
        var (end, now) = (ExpireDate.Time(epoch), DateTime.Now);

        List<FormField> fields =
        [
            policy.RequiresPrivsep && privsep == "1"
                ? FixedPrivsep()
                : new FormField { Key = "privsep", LabelKey = "DcTokens_PrivSep", Kind = FormFieldKind.Bool, Initial = privsep },
            policy.UnderADay
                ? SecondsField(policy, epoch, now)
                : UserActions.ExpireField(epoch, end is not null && (policy.RequiresExpiry || policy.NoExtension), rules: Rules(policy, epoch, now))
        ];
        // 만료를 늦출 수 없는 정책이라도, 비밀 값을 함께 새로 받으면 된다
        if (end is not null && policy is { NoExtension: true, ExtendsOnRegenerate: true })
            fields.Add(new FormField { Key = "regenerate", LabelKey = "Sec_TokenRegenerate", Kind = FormFieldKind.Bool, Initial = "0",
                Hint = UiText.T("Sec_TokenRegenerateHint") });
        fields.Add(new FormField { Key = "comment", LabelKey = "Table_Comment", Initial = Value(row, "comment") });

        var secret = string.Empty;
        var sent = await AppUi.SubmitFormAsync(owner, UiText.T("DcTokens_EditTitle", Id(row)), fields, async values =>
        {
            var changed = fields.Where(f => f.Key is "privsep" or "comment" && values[f.Key] != f.Initial)
                .ToDictionary(f => f.Key, f => values[f.Key]);
            if (NewExpire(policy, values, epoch) is { } expire) changed["expire"] = expire;
            var form = UpdateForm(changed);
            if (values.GetValueOrDefault("regenerate") == "1") secret = await api.Users.RegenerateTokenAsync(user, id, form);
            else if (form.Count > 0) await api.Users.UpdateTokenAsync(user, id, form);
        }, values => ExpireProblem(policy, values, epoch, DateTime.Now));
        if (sent is null) return null;
        return secret.Length > 0 ? await ShowSecretAsync(owner, Id(row), secret) : UiText.T("DcTokens_Updated");
    }

    private static async Task<string> ShowSecretAsync(object? owner, string tokenId, string secret)
    {
        if (secret.Length == 0) return UiText.T("DcTokens_RegenerateUnsupported");

        await AppUi.ShowTokenSecretAsync(owner, tokenId, secret);
        return UiText.T("DcTokens_Regenerated");
    }

    // ------------------------------------------------------------ 토큰 정책

    private static async Task<TokenPolicy> PolicyAsync(ProxmoxApiClient api)
    {
        try
        {
            return TokenPolicy.Parse(Value(await api.Cluster.GetOptionsAsync(), "token-policy"));
        }
        catch (ProxmoxApiException)
        {
            return new TokenPolicy(); // 미리 알려 주지 못할 뿐이다 — 정책에 어긋나면 서버가 까닭을 돌려준다
        }
    }

    /// <summary>정책이 켜 두게 하는 권한 분리.</summary>
    private static FormField FixedPrivsep()
    {
        return new FormField { Key = "_privsep", LabelKey = UiText.T("Sec_TokenPrivsepFixed"), Kind = FormFieldKind.Section };
    }

    /// <summary>만료 칸 아래에 보일 정책.</summary>
    private static string? Rules(TokenPolicy policy, string epoch, DateTime now)
    {
        List<string> rules = [];
        if (policy.Latest(now) is { } latest) rules.Add(UiText.T("Sec_TokenMax", TimeFormatter.Minutes(latest)));
        else if (policy.RequiresExpiry) rules.Add(UiText.T("Sec_TokenNeedsExpiry"));
        if (policy.NoExtension && ExpireDate.Time(epoch) is not null) rules.Add(UiText.T("Sec_TokenNoExtension"));
        return rules.Count == 0 ? null : string.Join('\n', rules);
    }

    /// <summary>최대 시간이 하루보다 짧은 정책에서 날짜 대신 받는 칸.</summary>
    /// <param name="epoch">지금 만료 — 비워 두면 그대로다. 만들 때는 null.</param>
    private static FormField SecondsField(TokenPolicy policy, string? epoch, DateTime now)
    {
        var keep = epoch is null ? null : UiText.T("StorageHint_KeepSecret");
        if (ExpireDate.Time(epoch ?? "") is { } end) keep += $" · {UiText.T("Sec_ExpiresNow", TimeFormatter.Minutes(end))}";
        return new FormField
        {
            Key = "seconds", LabelKey = "Sec_TokenSeconds", Required = epoch is null, Initial = epoch is null ? $"{policy.MaxLifetime}" : "",
            Number = new NumberRange(1, policy.MaxLifetime), Hint = $"{keep}\n{Rules(policy, epoch ?? "", now)}".Trim()
        };
    }

    /// <summary>보낼 만료. 고치지 않았으면 null.</summary>
    private static string? NewExpire(TokenPolicy policy, Row values, string epoch)
    {
        if (values.TryGetValue("expire", out var date)) return ExpireDate.Changed(date, epoch);

        // 숫자 칸은 6e2 처럼 적은 것도 받는다
        return values["seconds"] is { Length: > 0 } seconds
            ? $"{policy.End((long)double.Parse(seconds, CultureInfo.InvariantCulture), DateTimeOffset.UtcNow)}"
            : null;
    }

    /// <summary>정할 수 없는 만료면 그 까닭. 고치지 않은 값은 정책에 어긋나도 둘 수 있다.</summary>
    internal static string? ExpireProblem(TokenPolicy policy, Row values, string epoch, DateTime now)
    {
        if (values.TryGetValue("expire", out var date) && UserActions.ExpireProblem(date) is { } problem) return problem;
        if (ExpireDate.Time(NewExpire(policy, values, epoch) ?? "") is not { } end) return null;

        if (policy.NoExtension && values.GetValueOrDefault("regenerate") != "1" && end > ExpireDate.Time(epoch)) return UiText.T("Sec_TokenNoExtension");
        return end > policy.Latest(now) ? UiText.T("Sec_TokenMax", TimeFormatter.Minutes(policy.Latest(now)!.Value)) : null;
    }
}
