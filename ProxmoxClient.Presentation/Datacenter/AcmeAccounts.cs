using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Formatting;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>인증 기관 계정의 등록과, 계정·인증 기관의 정보. 사설 인증 기관은 주소를 직접 적는다.</summary>
internal static class AcmeAccounts
{
    /// <summary>인증 기관을 고르면 그 기관의 약관과 필요한 키를 알아보고, 동의를 받아 등록한다.</summary>
    public static async Task<string?> RegisterAsync(ProxmoxApiClient api, object? owner)
    {
        var used = (await api.Acme.ListAccountsAsync()).Select(account => account["name"]).ToHashSet();
        Row? meta = null;
        var account = await AppUi.SubmitFormAsync(owner, UiText.T("DcAcme_Register"),
        [
            new FormField
            {
                Key = "name", LabelKey = "Table_Name", Required = true, Initial = used.Contains("default") ? string.Empty : "default",
                Check = name => used.Contains(name) ? UiText.T("Nd_AcmeNameUsed") : GuestInputChecks.IsConfigId(name) ? null : UiText.T("Nd_AcmeNameBad")
            },
            new FormField
            {
                Key = "contact", LabelKey = "Table_Email", Required = true, Check = email => email.Contains('@') ? null : UiText.T("DcOpt_BadEmail")
            },
            ..await DirectoryFieldsAsync(api)
        ], async values => meta = await api.Acme.DirectoryMetaAsync(DirectoryOf(values)));
        if (account is null) return null;

        var directory = DirectoryOf(account);
        var terms = Value(meta!, "termsOfService");
        var fields = new List<FormField> { new() { Key = "directory", Kind = FormFieldKind.Section, LabelKey = "DcAcme_Directory", Hint = directory } };
        if (terms.Length > 0)
            fields.AddRange(
            [
                new FormField { Key = "terms", LabelKey = "Nd_AcmeTerms", Initial = terms, IsReadOnly = true },
                new FormField { Key = "accept", LabelKey = "DcAcme_AcceptTos", Kind = FormFieldKind.Bool, Initial = "0" }
            ]);
        var needsKey = NeedsKey(meta!);
        // 널리 알려진 기관은 필요하다고 할 때만 묻는다
        if ((needsKey || IsCustom(account)) && api.Acme.Feature(nameof(AcmeApi.RegisterAccountAsync)).Accepts("eab-kid"))
            fields.AddRange(
            [
                new FormField
                {
                    Key = "eab", Kind = FormFieldKind.Section, LabelKey = "Nd_AcmeEab", Hint = UiText.T(needsKey ? "Nd_AcmeEabNeeded" : "Nd_AcmeEabOptional")
                },
                new FormField { Key = "eab-kid", LabelKey = "Nd_AcmeEabKid", Required = needsKey },
                new FormField { Key = "eab-hmac-key", LabelKey = "Nd_AcmeEabKey", Kind = FormFieldKind.Password, Required = needsKey }
            ]);

        return await SubmitTaskAsync(api, owner, UiText.T("DcAcme_Register"), fields,
            values => api.Acme.RegisterAccountAsync(NonEmpty(new Dictionary<string, string>
            {
                ["name"] = account["name"], ["contact"] = account["contact"], ["directory"] = directory, ["tos_url"] = terms,
                ["eab-kid"] = Value(values, "eab-kid"), ["eab-hmac-key"] = Value(values, "eab-hmac-key")
            })), "DcAcme_Registered",
            values => terms.Length > 0 && values["accept"] != "1" ? UiText.T("DcAcme_TosRequired")
                : Value(values, "eab-kid").Length > 0 != Value(values, "eab-hmac-key").Length > 0 ? UiText.T("Nd_AcmeEabBoth")
                : null);
    }

    public static CardsSpec Account(ProxmoxApiClient api, string name)
    {
        return new CardsSpec(async () =>
        {
            var directories = await api.Acme.DirectoriesAsync();
            return [AccountCard(name, await api.Acme.AccountAsync(name), directories)];
        });
    }

    /// <summary>등록하기 전에 인증 기관의 약관과 조건을 본다.</summary>
    public static async Task<string?> ShowDirectoryAsync(ProxmoxApiClient api, object? owner)
    {
        Row? meta = null;
        var picked = await AppUi.SubmitFormAsync(owner, UiText.T("DcAcme_DirectoryMeta"), await DirectoryFieldsAsync(api),
            async values => meta = await api.Acme.DirectoryMetaAsync(DirectoryOf(values)));
        return picked is null ? null
            : AppUi.ShowView(owner, UiText.T("DcAcme_DirectoryMeta"), new CardsSpec(() =>
                Task.FromResult<IReadOnlyList<InfoCard>>([DirectoryCard(DirectoryOf(picked), meta!)])));
    }

    private static async Task<IReadOnlyList<FormField>> DirectoryFieldsAsync(ProxmoxApiClient api)
    {
        var known = (await api.Acme.DirectoriesAsync()).Select(d => (Value(d, "url"), Value(d, "name"))).ToList();
        return
        [
            new FormField
            {
                Key = "directory", LabelKey = "DcAcme_Directory", Kind = FormFieldKind.Choice, Required = true,
                Choices = [..known, ("custom", "Nd_AcmeCustom")], Initial = known.Count > 0 ? known[0].Item1 : "custom"
            },
            new FormField
            {
                Key = "url", LabelKey = "Nd_AcmeUrl", Required = true, Placeholder = "https://ca.example.com/acme/acme/directory",
                Hint = UiText.T("Nd_AcmeUrlHint"), VisibleWhen = IsCustom,
                Check = url => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                               || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? null : UiText.T("StorageDownload_UrlInvalid")
            }
        ];
    }

    private static bool IsCustom(Row values) => values["directory"] == "custom";

    private static string DirectoryOf(Row values) => values[IsCustom(values) ? "url" : "directory"];

    private static bool NeedsKey(Row meta) => Value(meta, "externalAccountRequired") is "1" or "true";

    /// <summary>인증 기관이 답한 것 — account 안에 그대로 들어 있다.</summary>
    private static Row AnswerOf(Row account) => ProxmoxApiClient.NestedRows(Value(account, "account")).FirstOrDefault() ?? new Dictionary<string, string>();

    /// <summary>계정의 이메일 — 여럿이면 쉼표로 잇는다.</summary>
    internal static string ContactOf(Row account) => Value(AnswerOf(account), "contact").Replace("mailto:", string.Empty);

    internal static InfoCard AccountCard(string name, Row account, IReadOnlyList<Row> directories)
    {
        var answer = AnswerOf(account);
        var url = Value(account, "directory");
        return new InfoCard(name,
        [
            ("Table_Email", ContactOf(account)),
            ("Table_State", StatusName(Value(answer, "status"))),
            ("BackupList_Created", DateTimeOffset.TryParse(Value(answer, "createdAt"), CultureInfo.InvariantCulture, out var created)
                ? TimeFormatter.Full(created.UtcDateTime)
                : string.Empty),
            ("DcAcme_Directory", directories.Where(d => Value(d, "url") == url).Select(d => Value(d, "name")).FirstOrDefault(string.Empty)),
            ("Nd_AcmeUrl", url),
            ("Nd_AcmeTerms", Value(account, "tos")),
            ("Nd_AcmeLocation", Value(account, "location"))
        ]) { Links = ["Nd_AcmeTerms"] };
    }

    internal static InfoCard DirectoryCard(string directory, Row meta)
    {
        return new InfoCard("DcAcme_Directory",
        [
            ("Nd_AcmeUrl", directory),
            ("Nd_AcmeTerms", Value(meta, "termsOfService")),
            ("Nd_AcmeWebsite", Value(meta, "website")),
            ("Nd_AcmeCaa", Value(meta, "caaIdentities")),
            ("Nd_AcmeEab", NeedsKey(meta) ? UiText.T("Nd_AcmeEabNeeded") : string.Empty)
        ]) { Links = ["Nd_AcmeTerms", "Nd_AcmeWebsite"] };
    }

    private static string StatusName(string status)
    {
        return status switch
        {
            "valid" => UiText.T("Nd_AcmeValid"),
            "deactivated" => UiText.T("Nd_AcmeDeactivated"),
            "revoked" => UiText.T("Nd_AcmeRevoked"),
            _ => status
        };
    }
}
