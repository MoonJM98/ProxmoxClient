using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     노드 인증서 — 직접 준비한 인증서 올리기/지우기와 ACME(Let's Encrypt 등) 도메인 설정·발급·갱신.
///     인증서가 바뀌면 서버 지문도 바뀌므로 다음 연결 때 지문 확인을 다시 묻는다.
/// </summary>
internal static class CertificateActions
{
    public static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, string node)
    {
        return
        [
            new TableAction
            {
                LabelKey = "NodeCert_Upload", IconKey = "IconDownload",
                Run = (_, owner) => SubmitAsync(owner, "NodeCert_UploadTitle",
                [
                    new FormField
                    {
                        Key = "certificates", LabelKey = "NodeCert_Chain", Kind = FormFieldKind.Multiline,
                        Required = true
                    },
                    new FormField { Key = "key", LabelKey = "NodeCert_Key", Kind = FormFieldKind.Multiline }
                ], values =>
                {
                    return api.Nodes.UploadCertificateAsync(node, NonEmpty(values));
                }, "NodeCert_Uploaded")
            },
            new TableAction
            {
                LabelKey = "NodeCert_DeleteCustom", IconKey = "IconTrash",
                Confirm = _ => UiText.T("NodeCert_DeleteCustomConfirm", node),
                Run = async (_, _) =>
                {
                    await api.Nodes.DeleteCustomCertificateAsync(node);
                    return UiText.T("NodeCert_CustomDeleted");
                }
            },
            DigestGuard.Wrap(new TableAction
            {
                LabelKey = "NodeCert_AcmeSettings", IconKey = "IconSettings",
                Run = (_, owner) => EditAcmeAsync(api, node, owner)
            }),
            new TableAction
            {
                LabelKey = "NodeCert_AcmeOrder", IconKey = "IconShield",
                Confirm = _ => UiText.T("NodeCert_AcmeOrderConfirm", node),
                Run = async (_, _) => await RunTaskAsync(api,
                    api.Nodes.OrderAcmeCertificateAsync(node), "NodeCert_AcmeOrdered")
            },
            new TableAction
            {
                LabelKey = "NodeCert_AcmeRenew", IconKey = "IconRefresh",
                Run = async (_, _) => await RunTaskAsync(api,
                    api.Nodes.RenewAcmeCertificateAsync(node), "NodeCert_AcmeRenewed")
            },
            new TableAction
            {
                LabelKey = "NodeCert_AcmeRevoke", IconKey = AppUi.DestructiveIcon("IconBan"),
                Confirm = _ => UiText.T("NodeCert_AcmeRevokeConfirm", node),
                Run = async (_, _) => await RunTaskAsync(api,
                    api.Nodes.RevokeAcmeCertificateAsync(node), "NodeCert_AcmeRevoked")
            }
        ];
    }

    /// <summary>ACME 계정과 도메인마다의 검증 방식 — 고친 것만 보낸다(<see cref="NodeAcme" />).</summary>
    private static async Task<string?> EditAcmeAsync(ProxmoxApiClient api, string node, object? owner)
    {
        var config = await api.Nodes.GetConfigAsync(node);
        var accounts = (await api.Acme.ListAccountsAsync())
            .Select(a => (Value(a, "name"), Value(a, "name")))
            .ToList();
        var plugins = (await api.Acme.ListPluginsAsync())
            .Where(p => Value(p, "type") == "dns")
            .Select(p => (Value(p, "plugin"), Value(p, "plugin")))
            .Prepend((string.Empty, "NodeCert_Standalone"))
            .ToList();

        // 정한 적이 없으면 서버는 default 를 쓴다 — 그런 계정이 없으면 비워 두고 고르게 한다
        var account = NodeAcme.Account(config);
        var hasAccount = Value(config, "acme").Length > 0 || accounts.Exists(a => a.Item1 == account);
        var fields = new List<FormField>
        {
            new()
            {
                Key = "account", LabelKey = "NodeCert_AcmeAccount", Kind = FormFieldKind.Choice, Choices = accounts, Required = true,
                Initial = hasAccount ? account : string.Empty, Hint = accounts.Count == 0 ? UiText.T("Nh_AcmeNoAccount") : null
            }
        };
        if (NodeAcme.HttpDomains(config) is { Count: > 0 } http)
            fields.Add(new FormField
            {
                Key = "http", LabelKey = "Nh_AcmeHttpDomains", Kind = FormFieldKind.Section,
                Hint = UiText.T("Nh_AcmeHttpHint", string.Join(", ", http))
            });
        for (var i = 0; i < NodeAcme.Slots; i++) AddDomain(fields, i, NodeAcme.Domain(config, i), plugins);

        return await SubmitAsync(owner, "NodeCert_AcmeSettings", fields, input =>
        {
            var form = NodeAcme.Changes(config, input);
            return form.Count == 0 ? Task.FromResult(string.Empty) : api.Nodes.UpdateConfigAsync(node, form, DigestGuard.Of(config));
        }, "NodeCert_AcmeSaved");
    }

    private static void AddDomain(List<FormField> fields, int slot, PropertyString now, IReadOnlyList<(string, string)> plugins)
    {
        var key = NodeAcme.DomainKey(slot);
        fields.Add(new FormField
        {
            Key = key, LabelKey = UiText.T("Nh_AcmeDomain", slot + 1), Initial = now.Get("domain"),
            Check = name => Uri.CheckHostName(name) == UriHostNameType.Dns && name.Contains('.') ? null : UiText.T("Nh_BadDomain", name),
            // 쓰는 칸과 그다음 빈칸 하나만 보인다
            VisibleWhen = v => now.Has("domain") || v[key].Length > 0
                               || Enumerable.Range(0, slot).All(i => v[NodeAcme.DomainKey(i)].Length > 0)
        });
        fields.Add(new FormField
        {
            Key = NodeAcme.PluginKey(slot), LabelKey = UiText.T("Nh_AcmePlugin", slot + 1), Kind = FormFieldKind.Choice,
            Choices = plugins, Initial = NodeAcme.Plugin(now),
            Hint = now["alias"] is { } alias ? UiText.T("Nh_AcmeAlias", alias) : null,
            VisibleWhen = v => v[key].Length > 0
        });
    }
}
