using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드 창의 표 화면들 — 서버 경로와 보여 줄 열만 정의한다.</summary>
internal static class NodeTables
{
    private static readonly IReadOnlyList<TableColumn> CertificateColumns =
    [
        new() { Key = "filename", HeaderKey = "Table_File", Width = 140 },
        new() { Key = "_state", HeaderKey = "Table_State", Width = 80, Format = CertificateInfo.StateName, Mobile = MobileColumn.Status },
        new() { Key = "notafter", HeaderKey = "Table_Expires", Width = 180, Format = CertificateInfo.Expires, Mobile = MobileColumn.Summary,
            MobileText = CardText.Named("notafter", "Table_Expires", CertificateInfo.Expires) },
        new() { Key = "issuer", HeaderKey = "Table_Issuer", Width = 160, Format = CertificateInfo.CommonName },
        new() { Key = "san", HeaderKey = "Table_San", Width = 0 }
    ];

    public static TableSpec Network(ProxmoxApiClient api, string node, bool canEdit)
    {
        var changes = string.Empty;
        return new TableSpec(async () =>
        {
            (var interfaces, changes) = await api.Nodes.NetworkAsync(node);
            return interfaces.Select(NetworkInterfaces.ToRow).ToList();
        }, NetworkInterfaces.Columns, "NodeNetwork_Hint", AppParts.Current.NetworkActions(api, node).NeedingModify(canEdit))
        {
            Banner = () => Task.FromResult(NetworkChanges.Banner(api, node, changes, canEdit))
        };
    }

    /// <param name="show">고른 인증서의 자세한 내용을 보인다.</param>
    public static TableSpec Certificates(ProxmoxApiClient api, string node, bool canEdit, Action<Row>? show = null)
    {
        var actions = new List<TableAction>();
        if (show is not null)
            actions.Add(new TableAction
            {
                LabelKey = "Nh_Details", IconKey = "IconInfo", NeedsSelection = true, IsDefault = true,
                Run = (row, _) =>
                {
                    show(row!);
                    return Task.FromResult<string?>(null);
                }
            });
        actions.AddRange(CertificateActions.Actions(api, node).NeedingModify(canEdit));
        return new TableSpec(async () => (await api.Nodes.CertificatesAsync(node)).Select(ToRow).ToList(), CertificateColumns,
            "NodeCertificates_Hint", actions);

        static Row ToRow(Row certificate) => new Dictionary<string, string>(certificate)
        {
            ["_state"] = CertificateInfo.State(certificate, DateTimeOffset.UtcNow)
        };
    }
}
