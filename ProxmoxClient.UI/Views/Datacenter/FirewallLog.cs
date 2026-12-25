using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>노드·게스트의 방화벽 기록.</summary>
internal static class FirewallLog
{
    public static LogTab Create(ProxmoxApiClient api, FirewallScope scope)
    {
        return new LogTab(new LogSource
        {
            HasPeriod = api.Firewall.SupportsParam(nameof(FirewallApi.LogPageAsync), "since"),
            Levels = [("", "Cluster_FilterAll"), ("blocked", "Nh_LogBlocked")],
            Read = query => PagedLog.ReadAsync(query,
                (start, limit) => api.Firewall.LogPageAsync(scope, start, limit, query.Since, query.Until),
                query.Level.Length > 0 ? IsBlocked : null)
        }, "DcFirewall_LogHint", scope.BasePath.Replace('/', '-'), TimeSpan.FromSeconds(5));
    }

    private static bool IsBlocked(string line)
    {
        return line.Contains("DROP:", StringComparison.Ordinal) || line.Contains("REJECT:", StringComparison.Ordinal);
    }
}
