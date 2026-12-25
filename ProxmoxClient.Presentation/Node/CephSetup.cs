using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     Ceph 첫 설정 — 네트워크를 골라 설정 파일(ceph.conf)을 만들고, 이어서 이 노드에 첫 모니터를 만든다(매니저는 서버가 함께).
///     클러스터에서 한 번만 한다.
/// </summary>
internal static partial class CephSetup
{
    public static TableAction Action(ProxmoxApiClient api, string node)
    {
        return new TableAction { LabelKey = "CephInit_Action", IconKey = "IconSettings", Run = (_, owner) => RunAsync(api, node, owner) };
    }

    private static async Task<string?> RunAsync(ProxmoxApiClient api, string node, object? owner)
    {
        var config = await ConfigAsync(api, node);
        if (config is not null && HasMonitor(config)) // 서버는 이미 있는 설정의 네트워크도 바꿔 버린다
        {
            await AppUi.AlertAsync(owner, UiText.T("St_CephSetupExists"), UiText.T("CephInit_Action"));
            return null;
        }

        string upid = string.Empty, problem = string.Empty;
        if (await AppUi.SubmitFormAsync(owner, UiText.T("St_CephSetupTitle", node), Fields(api, node, config), async values =>
            {
                await api.Ceph.InitAsync(node, NonEmpty(values));
                try
                {
                    upid = await api.Ceph.CreateServiceAsync(node, "mon");
                }
                catch (ProxmoxApiException ex)
                {
                    problem = ex.ReasonPhrase ?? ex.Message; // 설정은 이미 만들었다 — 창을 닫고 알린다
                }
            }, Validate) is null) return null;

        try
        {
            if (problem.Length == 0)
            {
                var done = await RunTaskAsync(api, Task.FromResult(upid), "CephInit_Done");
                await AppUi.AlertAsync(owner, UiText.T("St_CephSetupNext"), UiText.T("CephInit_Done"));
                return done;
            }
        }
        catch (InvalidOperationException ex)
        {
            problem = ex.Message;
        }

        throw new InvalidOperationException(UiText.T("St_CephSetupNoMonitor", problem));
    }

    /// <param name="config">이미 있는 설정(모니터를 만들지 못하고 끝났을 때). 없으면 null.</param>
    internal static IReadOnlyList<FormField> Fields(ProxmoxApiClient api, string node, string? config)
    {
        List<FormField> fields =
        [
            new() { Key = "about", LabelKey = "St_CephSetupAbout", Kind = FormFieldKind.Section, Hint = UiText.T("St_CephSetupAboutHint") },
            Network("network", "CephInit_Network", "CephInit_NetworkHint", isRequired: true),
            Network("cluster-network", "CephInit_ClusterNetwork", "CephInit_ClusterNetworkHint", isRequired: false)
        ];
        if (config is null) // 이미 있는 설정의 복제 수는 서버가 바꾸지 않는다
            fields.AddRange(
            [
                new FormField { Key = "size", LabelKey = "CephTab_Size", Initial = "3", Required = true, Advanced = true,
                    Number = new NumberRange(1, 7), Hint = UiText.T("St_CephSetupSizeHint") },
                new FormField { Key = "min_size", LabelKey = "CephTab_MinSize", Initial = "2", Required = true, Advanced = true,
                    Number = new NumberRange(1, 7), Hint = UiText.T("St_PoolMinSizeHint") }
            ]);
        return fields;

        FormField Network(string key, string labelKey, string hintKey, bool isRequired) => new()
        {
            Key = key, LabelKey = labelKey, Hint = UiText.T(hintKey), Required = isRequired, Advanced = !isRequired,
            Initial = Setting(config, key == "network" ? "public_network" : "cluster_network"),
            Suggest = async _ => Networks((await api.Nodes.NetworkAsync(node)).Interfaces),
            Check = text => IsNetwork(text) ? null : UiText.T("St_BadNetwork")
        };
    }

    /// <summary>켜진 인터페이스의 네트워크 — (192.168.10.0/24, "vmbr0 · 192.168.10.11 · 메모").</summary>
    internal static IReadOnlyList<(string, string)> Networks(IReadOnlyList<Row> interfaces)
    {
        return interfaces.Where(row => Value(row, "active") == "1" && Value(row, "iface") != "lo")
            .SelectMany(row => new[] { Value(row, "cidr"), Value(row, "cidr6") }.Where(IsNetwork)
                .Select(cidr => (NetworkOf(cidr), string.Join(" · ",
                    new[] { Value(row, "iface"), cidr[..cidr.IndexOf('/')], Value(row, "comments").Trim() }.Where(text => text.Length > 0)))))
            .ToList();
    }

    /// <summary>주소가 든 네트워크 — 192.168.10.11/24 → 192.168.10.0/24. 설정은 모든 노드가 함께 쓰므로 노드 주소를 적지 않는다.</summary>
    internal static string NetworkOf(string cidr)
    {
        var slash = cidr.IndexOf('/');
        var bytes = IPAddress.Parse(cidr[..slash]).GetAddressBytes();
        var prefix = int.Parse(cidr[(slash + 1)..]);
        for (var i = 0; i < bytes.Length; i++) bytes[i] &= (byte)(0xFF00 >> Math.Clamp(prefix - i * 8, 0, 8));
        return $"{new IPAddress(bytes)}/{prefix}";
    }

    private static bool IsNetwork(string text)
    {
        return GuestInputChecks.IsCidr(text, AddressFamily.InterNetwork) || GuestInputChecks.IsCidr(text, AddressFamily.InterNetworkV6);
    }

    private static string? Validate(Row values)
    {
        return int.TryParse(Value(values, "size"), out var size) && int.TryParse(Value(values, "min_size"), out var min) && min > size
            ? UiText.T("CephPool_MinOverSize")
            : null;
    }

    /// <summary>ceph.conf 원문. 아직 만들지 않았으면 null.</summary>
    private static Task<string?> ConfigAsync(ProxmoxApiClient api, string node)
    {
        return CephTabs.Guard<string?>(async () =>
        {
            try
            {
                return await api.Ceph.ConfigTextAsync(node);
            }
            catch (ProxmoxApiException ex) when (CephTabs.IsNotSetUp(ex))
            {
                return null;
            }
        });
    }

    internal static bool HasMonitor(string config)
    {
        return Setting(config, "mon_host").Length > 0 || config.Contains("[mon.", StringComparison.Ordinal);
    }

    /// <summary>ceph.conf 의 값 — 이름의 밑줄은 공백으로 적혀 있을 수도 있다.</summary>
    private static string Setting(string? config, string name)
    {
        return config is null ? string.Empty : SettingLine().Matches(config)
            .Where(line => line.Groups[1].Value.Replace(' ', '_') == name).Select(line => line.Groups[2].Value).FirstOrDefault(string.Empty);
    }

    [GeneratedRegex(@"^\s*([\w ]+?)\s*=\s*(\S.*?)\s*$", RegexOptions.Multiline)]
    private static partial Regex SettingLine();
}
