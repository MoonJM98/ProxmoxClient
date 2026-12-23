using ProxmoxClient.Core.Api;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>권한 추가 창에서 고를 것 — 누구에게(사용자·그룹·API 토큰), 어느 경로에. 값 옆에 이름을 함께 보인다.</summary>
internal static class AclChoices
{
    private static readonly (string Path, string LabelKey)[] Everywhere =
    [
        ("/", "Sec_PathAll"), ("/access", "Tables_GroupAccess"), ("/access/groups", "DcTab_Groups"), ("/access/realm", "DcTab_Realms"),
        ("/mapping", "DcTab_Mappings"), ("/mapping/cpu", "CpuModel_Tab"), ("/mapping/dir", "DcMapping_Dir"),
        ("/mapping/hwrng", "Sec_PathHwrng"), ("/mapping/notifications", "DcTab_Notifications"), ("/mapping/pci", "DcMapping_Pci"),
        ("/mapping/usb", "DcMapping_Usb"), ("/nodes", "Tab_Nodes"), ("/pool", "DcTab_Pools"), ("/sdn", "DcTab_Sdn"),
        ("/sdn/fabrics", "DcSdn_Fabrics"), ("/sdn/zones", "DcSdn_Zones"), ("/storage", "DcTab_Storage"), ("/vms", "Tab_Guests")
    ];

    /// <summary>ID 모양으로 종류를 안다 — 토큰은 '사용자!이름', 사용자는 '이름@영역'이고 그룹에는 둘 다 쓸 수 없다.</summary>
    public static (string Parameter, string LabelKey) Kind(string id)
    {
        return id.Contains('!') ? ("tokens", "DcAcl_WhoToken")
            : id.Contains('@') ? ("users", "DcAcl_WhoUser")
            : ("groups", "DcAcl_WhoGroup");
    }

    public static async Task<IReadOnlyList<(string, string)>> PrincipalsAsync(ProxmoxApiClient api)
    {
        var users = await api.Users.ListAsync();
        var groups = await api.Access.ListGroupsAsync();
        var tokens = await api.Users.ListAllTokensAsync();
        return
        [
            ..Sorted(users.Select(u => (u["userid"], Describe("DcTab_Users", $"{Value(u, "firstname")} {Value(u, "lastname")}".Trim(), Value(u, "comment"))))),
            ..Sorted(groups.Select(g => (g["groupid"], Describe("DcTab_Groups", Value(g, "comment"))))),
            ..Sorted(tokens.Select(t => ($"{t["userid"]}!{t["tokenid"]}", UiText.T("DcTokens_Button"))))
        ];
    }

    private static IEnumerable<(string, string)> Sorted(IEnumerable<(string Id, string Label)> found)
    {
        return found.OrderBy(f => f.Id, StringComparer.OrdinalIgnoreCase);
    }

    private static string Describe(string kindKey, params string[] about)
    {
        return string.Join(" · ", about.Where(a => a.Length > 0).Prepend(UiText.T(kindKey)));
    }

    public static async Task<IReadOnlyList<(string, string)>> PathsAsync(ProxmoxApiClient api)
    {
        return Paths(await ReadableAsync(api.Cluster.ResourcesAsync()), await ReadableAsync(api.Sdn.ListAsync("vnets")));
    }

    /// <summary>권한이 없거나 옛 서버라 못 읽은 것은 목록에서만 빠진다 — 경로는 적을 수 있다.</summary>
    private static async Task<IReadOnlyList<Row>> ReadableAsync(Task<IReadOnlyList<Row>> rows)
    {
        try
        {
            return await rows;
        }
        catch (ProxmoxApiException)
        {
            return [];
        }
    }

    /// <summary>늘 있는 경로와, 서버에 있는 노드·게스트·저장소·풀·SDN 의 경로.</summary>
    internal static IReadOnlyList<(string, string)> Paths(IReadOnlyList<Row> resources, IReadOnlyList<Row> vnets)
    {
        var paths = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, labelKey) in Everywhere) paths[path] = labelKey;
        foreach (var row in resources)
        {
            switch (Value(row, "type"))
            {
                case "node":
                    paths[$"/nodes/{row["node"]}"] = "Table_Node";
                    paths[$"/nodes/{row["node"]}/certificates"] = "NodeTab_Certificates";
                    break;
                case "qemu" or "lxc":
                    paths[$"/vms/{row["vmid"]}"] = Value(row, "name");
                    break;
                case "storage":
                    paths[$"/storage/{row["storage"]}"] = "DcTab_Storage";
                    break;
                case "pool":
                    paths[$"/pool/{row["pool"]}"] = "DcTab_Pools";
                    break;
                case "sdn" or "network": // PVE 8 은 영역만 sdn 으로, PVE 9 는 영역·패브릭을 network 로 준다
                    var isZone = ClusterTabs.IsSdnZone(row);
                    paths[$"/sdn/{(isZone ? "zone" : row["network-type"])}s/{ClusterTabs.SdnName(row)}"] = isZone ? "DcSdn_Zone" : "DcSdn_Fabrics";
                    break;
            }
        }

        foreach (var vnet in vnets)
            paths[$"/sdn/zones/{Value(vnet, "zone")}/{Value(vnet, "vnet")}"] = Describe("DcSdn_Vnet", Value(vnet, "alias"));
        return paths.Select(p => (p.Key, p.Value)).ToList();
    }
}
