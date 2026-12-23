using ProxmoxClient.Core.Models;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     노드 설정의 ACME 항목 — acme(계정과 HTTP 로 확인하는 도메인들), acmedomain0~5(도메인마다 플러그인·별칭).
///     서버는 보낸 키를 통째로 바꾸므로 고친 키만 보내고, 창에 없는 값은 읽은 그대로 이어 붙인다.
/// </summary>
internal static class NodeAcme
{
    private const string DefaultAccount = "default";

    /// <summary>서버가 받는 acmedomain 은 0~5 다(웹 화면은 0~4 만 만든다).</summary>
    public const int Slots = 6;

    public static string DomainKey(int slot) => $"acmedomain{slot}";

    public static string PluginKey(int slot) => $"plugin{slot}";

    public static string Account(Row config) => Acme(config).Get("account", DefaultAccount);

    public static IReadOnlyList<string> HttpDomains(Row config)
    {
        return Acme(config).Get("domains").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static PropertyString Domain(Row config, int slot) => PropertyString.Parse(Value(config, DomainKey(slot)), "domain");

    /// <summary>DNS 플러그인 이름. HTTP 로 확인하는 도메인(적지 않았거나 standalone)은 빈칸.</summary>
    public static string Plugin(PropertyString domain) => domain.Get("plugin") is var plugin && plugin == "standalone" ? "" : plugin;

    /// <summary>창에서 고친 키만 담은 저장 내용. 비운 도메인은 delete 로 지운다.</summary>
    public static Dictionary<string, string> Changes(Row config, Row input)
    {
        var form = new Dictionary<string, string>(StringComparer.Ordinal);
        if (input["account"] != Account(config)) form["acme"] = Acme(config).With("account", input["account"]).Format();

        var cleared = new List<string>();
        for (var slot = 0; slot < Slots; slot++)
        {
            var now = Domain(config, slot);
            var (name, plugin) = (input[DomainKey(slot)], input[PluginKey(slot)]);
            if (name == now.Get("domain") && plugin == Plugin(now)) continue;

            if (name.Length > 0) form[DomainKey(slot)] = now.With("domain", name).With("plugin", plugin).Format();
            else cleared.Add(DomainKey(slot));
        }

        if (cleared.Count > 0) form["delete"] = string.Join(",", cleared);
        return form;
    }

    private static PropertyString Acme(Row config) => PropertyString.Parse(Value(config, "acme"));
}
