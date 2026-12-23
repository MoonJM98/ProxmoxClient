using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Node;

/// <summary>노드의 시스템 저널 — 9.3 부터는 서버가 심각도·서비스로 거르고 심각도를 함께 준다.</summary>
internal static class NodeLogs
{
    private const int PageLines = 500;
    private static readonly TimeSpan FollowEvery = TimeSpan.FromSeconds(5);
    private static readonly IReadOnlyList<(string, string)> Levels =
        [("", "Cluster_FilterAll"), ("4", "Nh_LogWarnings"), ("3", "Nh_LogErrors")];

    public static LogTab Syslog(ProxmoxApiClient api, string node)
    {
        var filters = api.FiltersJournal;
        var named = false; // 서비스 이름은 처음 읽을 때만 받는다
        return new LogTab(new LogSource
        {
            HasPeriod = true,
            HasServices = filters,
            Levels = filters ? Levels : [],
            Read = async query =>
            {
                var page = await ReadAsync(api, node, new JournalQuery
                {
                    Priority = query.Level, Unit = query.Unit, Program = query.Program, Kernel = query.Kernel,
                    WithUnits = !named
                }, query);
                named |= page.Units.Count > 0;
                return page;
            }
        }, "SyslogTab_Hint", $"syslog-{node}", FollowEvery);
    }

    /// <summary>한 서비스의 로그를 새 화면으로 — 저널을 서비스로 거르지 못하는 서버는 줄 번호로 나눠 읽는다(무거워 저절로 새로 읽지 않는다).</summary>
    public static void ShowService(ProxmoxApiClient api, string node, string service)
    {
        var follows = api.FiltersJournal;
        var log = new LogTab(follows
            ? new LogSource
            {
                HasPeriod = true, Levels = Levels,
                Read = query => ReadAsync(api, node, new JournalQuery { Priority = query.Level, Unit = service }, query)
            }
            : new LogSource
            {
                Read = query => PagedLog.ReadAsync(query, (start, limit) => api.Nodes.ServiceLogPageAsync(node, service, start, limit))
            }, "Nh_ServiceLogHint", $"{service}-{node}", follows ? FollowEvery : null);
        _ = AppServices.Navigator.PushViewAsync(L.T("Nh_ServiceLogTitle", service, node), log);
    }

    private static async Task<LogPage> ReadAsync(ProxmoxApiClient api, string node, JournalQuery filter, LogQuery query)
    {
        var page = await api.GetNodeJournalAsync(node, filter with
        {
            Lines = PageLines, After = query.After, Before = query.Before, Since = query.Since, Until = query.Until
        });
        // 받은 줄이 청한 만큼이면 그 앞에도 있을 수 있다. 기간은 한 번에 모두 온다
        var more = page.Entries.Count >= PageLines && query is { Since: null, After: null };
        return new LogPage(page.Entries.Select(Line).ToList(), more ? page.First : null, page.Last) { Units = page.Units };
    }

    private static LogText Line(JournalEntry entry)
    {
        return new LogText(entry.Text, entry.Priority switch
        {
            <= 3 => RowDetailSheet.Brush("BrushErr"),
            4 => RowDetailSheet.Brush("BrushWarn"),
            7 => RowDetailSheet.Brush("BrushDim"),
            _ => null
        });
    }
}
