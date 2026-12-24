using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>apt 이력 — 언제 누가 무엇을 설치하고 지웠는지. 한 줄을 열면 패키지마다의 버전과 그때의 변경 기록·화면 출력을 본다.</summary>
internal static class AptHistory
{
    private const int MaxRuns = 200;

    private static readonly IReadOnlyList<TableColumn> RunColumns =
    [
        new() { Key = "start-time", HeaderKey = "Main2_TaskStart", Width = 130, Format = TableFormats.EpochMinutes },
        new()
        {
            Key = "state", HeaderKey = "Table_State", Width = 80, Format = StateName,
            Full = run => Value(run, "error") is { Length: > 0 } error ? $"{StateName("error")}: {error}" : null
        },
        // sudo 등을 거치지 않았으면 비어 있다 — root 로 바로 실행한 것이다
        new()
        {
            Key = "requested-by", HeaderKey = "Nd_RunBy", Width = 90, Blank = _ => "root", Mobile = MobileColumn.Summary,
            MobileText = run => Value(run, "requested-by") is { Length: > 0 } user ? user : "root"
        },
        new() { Key = "_changes", HeaderKey = "Nd_Changes", Width = 130, Mobile = MobileColumn.Summary },
        new() { Key = "_names", HeaderKey = "Table_Package", Width = 0, Mobile = MobileColumn.Detail },
        new() { Key = "command-line", HeaderKey = "AgentTool_Command", Width = 180, Mobile = MobileColumn.Summary },
        new() { Key = "comment", HeaderKey = "NodeTab_Notes", Width = 120, HideWhenEmpty = true, Mobile = MobileColumn.Detail }
    ];

    private static readonly IReadOnlyList<TableColumn> PackageColumns =
    [
        new() { Key = "package", HeaderKey = "Table_Package", Width = 0 },
        new() { Key = "action", HeaderKey = "Nd_AptAction", Width = 100, Format = ActionName, Mobile = MobileColumn.Summary },
        new() { Key = "old-version", HeaderKey = "Nd_OldVersion", Width = 180, Mobile = MobileColumn.Detail },
        new() { Key = "new-version", HeaderKey = "Table_NewVersion", Width = 180, Mobile = MobileColumn.Summary, MobileText = Versions }
    ];

    public static TableSpec Tab(ProxmoxApiClient api, string node, bool canSeeOutput)
    {
        return new TableSpec(async () => (await api.Nodes.AptHistoryAsync(node, MaxRuns)).Select(ToRun).ToList(), RunColumns, "Nd_AptHistoryHint",
            [
                new TableAction
                {
                    LabelKey = "Nh_Details", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
                    Run = (run, owner) => Task.FromResult(ShowRun(api, node, run!, canSeeOutput, owner))
                }
            ], filterable: true) { TapOpens = true };
    }

    /// <summary>대기 중인 업데이트 모두의 변경 기록.</summary>
    public static string? ShowPending(ProxmoxApiClient api, string node, object? owner)
    {
        return AppUi.ShowView(owner, UiText.T("Nd_AllChangelogs"), Changelogs(() => api.Nodes.UpdateChangelogsAsync(node), "Nd_AllChangelogsHint"));
    }

    /// <summary>[목록 복사] — 패키지마다 한 줄.</summary>
    public static TableAction CopyList(Func<IReadOnlyList<Row>> packages, Func<Row, string> line)
    {
        return new TableAction
        {
            LabelKey = "Nd_CopyList", IconKey = "IconCopy", Enabled = () => packages().Count > 0,
            Run = async (_, owner) =>
            {
                await AppUi.CopyAsync(owner, UiText.T("Nd_CopyList"), string.Join("\n", packages().Select(line)));
                return null;
            }
        };
    }

    private static string? ShowRun(ProxmoxApiClient api, string node, Row run, bool canSeeOutput, object? owner)
    {
        var packages = ProxmoxApiClient.NestedRows(run["_packages"]);
        var start = TableFormats.EpochMinutes(run["start-time"]);
        var actions = new List<TableAction>
        {
            new()
            {
                LabelKey = "NodeApt_Changelog", IconKey = "IconList",
                Run = (_, window) => Task.FromResult(AppUi.ShowView(window, UiText.T("NodeApt_ChangelogTitle", start),
                    Changelogs(() => api.Nodes.AptRunChangelogsAsync(node, run), string.Empty)))
            }
        };
        if (canSeeOutput)
            actions.Add(new TableAction
            {
                LabelKey = "Nd_AptOutput", IconKey = "IconTerminal",
                Run = (_, window) => Task.FromResult(AppUi.ShowView(window, UiText.T("Nd_AptOutputTitle", start),
                    Report(async () => await api.Nodes.AptRunOutputAsync(node, run), "apt-output")))
            });
        actions.Add(CopyList(() => packages, change => $"{change["package"]} {VersionsAndAction(change)}"));

        return AppUi.ShowView(owner, UiText.T("Nd_AptRunTitle", start), new TableSpec(() => Task.FromResult(packages), PackageColumns, string.Empty, actions)
        {
            Banner = () => Task.FromResult(Value(run, "error") is { Length: > 0 } error ? new TableBanner(error, IsError: true) : null)
        });
    }

    private static TextSpec Changelogs(Func<Task<IReadOnlyList<Row>>> load, string hintKey)
    {
        return Report(async () => ChangelogText(await load()), "changelog", hintKey);
    }

    private static TextSpec Report(Func<Task<string>> load, string fileName, string hintKey = "")
    {
        return new TextSpec(async () => (await load(), string.Empty), null, hintKey) { LogName = fileName, FromTop = true };
    }

    internal static Row ToRun(Row run)
    {
        var packages = ProxmoxApiClient.NestedRows(Value(run, "packages"));
        var row = new Dictionary<string, string>(run)
        {
            // 끝난 시각이 없으면 아직 돌거나 중간에 끊긴 것이다 — 어느 쪽인지 모르는 서버는 running 도 주지 않는다
            ["state"] = Value(run, "error").Length > 0 ? "error"
                : Value(run, "end-time").Length > 0 ? "ok"
                : Value(run, "running") switch { "1" or "true" => "running", "" => "unknown", _ => "warning" },
            ["_changes"] = string.Join(" · ", packages.GroupBy(change => change["action"]).Select(same => $"{ActionName(same.Key)} {same.Count()}")),
            ["_names"] = string.Join(", ", packages.Select(change => change["package"])), ["_packages"] = Value(run, "packages")
        };
        row.Remove("packages");
        return row;
    }

    /// <summary>한 글로 — 함께 바뀐 패키지와 버전을 앞세우고, 기록은 데비안 변경 기록의 꼴로 적는다.</summary>
    internal static string ChangelogText(IReadOnlyList<Row> groups)
    {
        return string.Join("\n\n\n", groups.Select(group =>
        {
            var entries = ProxmoxApiClient.NestedRows(Value(group, "entries"));
            IEnumerable<string> parts =
            [
                string.Join("\n", ProxmoxApiClient.NestedRows(Value(group, "packages")).GroupBy(VersionsAndAction)
                    .Select(same => $"■ {string.Join(", ", same.Select(change => change["package"]))}  {same.Key}")),
                Value(group, "error") is { Length: > 0 } error ? error
                    : entries.Count == 0 ? UiText.T("Nd_ChangelogNone")
                    : TableFormats.Flag(Value(group, "unlisted-version")).Length > 0 ? UiText.T("Nd_ChangelogUnlisted") : "",
                ..entries.Select(entry => $"{entry["package"]} ({entry["version"]}) {Value(entry, "distributions")}; urgency={Value(entry, "urgency")}\n\n"
                    + $"{Value(entry, "changes").Trim('\n')}\n\n -- {Value(entry, "maintainer")}  {Value(entry, "date")}")
            ];
            return string.Join("\n\n", parts.Where(part => part.Length > 0));
        }));
    }

    /// <summary>"9.3.1 → 9.3.2" — 새로 설치했거나 지운 것은 그 버전만.</summary>
    private static string Versions(Row change)
    {
        var versions = new[] { Value(change, "old-version"), Value(change, "new-version") }.Where(version => version.Length > 0).Distinct();
        return string.Join(" → ", versions);
    }

    /// <summary>"9.3.1 → 9.3.2", "1.4.2 (설치)".</summary>
    private static string VersionsAndAction(Row change)
    {
        return Versions(change) is var versions && versions.Contains('→') ? versions : $"{versions} ({ActionName(change["action"])})".TrimStart();
    }

    private static string StateName(string state)
    {
        return UiText.T(state switch
        {
            "ok" => "TaskStatus_Ok",
            "error" => "TaskStatus_Failed",
            "running" => "TaskStatus_Running",
            "warning" => "TaskStatus_Aborted",
            _ => "Nd_AptNoEnd"
        });
    }

    private static string ActionName(string action)
    {
        return action switch
        {
            "install" => UiText.T("Nd_AptInstall"),
            "reinstall" => UiText.T("Nd_AptReinstall"),
            "upgrade" => UiText.T("NodeApt_Upgrade"),
            "downgrade" => UiText.T("Nd_AptDowngrade"),
            "remove" => UiText.T("Hw_Remove"),
            "purge" => UiText.T("Nd_AptPurge"),
            "disappear" => UiText.T("Nd_AptReplaced"),
            _ => action
        };
    }
}
