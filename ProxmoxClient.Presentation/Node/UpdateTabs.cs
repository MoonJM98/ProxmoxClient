using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드 업데이트 화면 — 웹 UI 처럼 '업데이트'와 'APT 저장소' 하위 탭.</summary>
internal static class UpdateTabs
{
    /// <summary>저장소 하위 탭의 이름 — 안내의 [저장소 보기]가 연다.</summary>
    public const string RepositoriesKey = "NodeApt_Repositories";

    private static readonly IReadOnlyList<TableColumn> UpdateColumns =
    [
        new() { Key = "Package", HeaderKey = "Table_Package", Width = 180 },
        new()
        {
            Key = "OldVersion", HeaderKey = "Table_CurrentVersion", Width = 140, Mobile = MobileColumn.Summary,
            // 새로 딸려 오는 패키지(새 커널 등)는 지금 버전이 없다
            MobileText = Versions
        },
        new() { Key = "Version", HeaderKey = "Table_NewVersion", Width = 140 },
        new() { Key = "Title", HeaderKey = "Table_Description", Width = 0 },
        new() { Key = "Origin", HeaderKey = "DcNotify_Origin", Width = 90, Mobile = MobileColumn.Detail }
    ];

    private static readonly IReadOnlyList<TableColumn> RepositoryColumns =
    [
        new() { Key = "state", HeaderKey = "Table_State", Width = 80, Format = StateName, Mobile = MobileColumn.Status },
        new() { Key = "Types", HeaderKey = "Table_Type", Width = 70 },
        new() { Key = "URIs", HeaderKey = "NodeApt_Uri", Width = 0, Mobile = MobileColumn.Title },
        new() { Key = "Suites", HeaderKey = "NodeApt_Suites", Width = 110, Mobile = MobileColumn.Summary },
        new() { Key = "Components", HeaderKey = "NodeApt_Components", Width = 160, Mobile = MobileColumn.Summary },
        new() { Key = "Comment", HeaderKey = "Table_Comment", Width = 140, Mobile = MobileColumn.Summary, HideWhenEmpty = true },
        new() { Key = "path", HeaderKey = "Table_File", Width = 200 }
    ];

    private static readonly IReadOnlyList<TableColumn> PackageVersionColumns =
    [
        new() { Key = "Package", HeaderKey = "NodeApt_Package", Width = 200 },
        // Version 은 설치된 버전이 아니라 받을 수 있는 버전이다
        new() { Key = "OldVersion", HeaderKey = "Nh_PackageInstalledVersion", Width = 180, Mobile = MobileColumn.Summary },
        new() { Key = "running", HeaderKey = "Nh_PackageRunning", Width = 200, HideWhenEmpty = true, Mobile = MobileColumn.Detail },
        new() { Key = "CurrentState", HeaderKey = "Table_State", Width = 110, Format = InstallState, Mobile = MobileColumn.Status },
        new() { Key = "Title", HeaderKey = "Table_Description", Width = 0 }
    ];

    /// <summary>
    ///     보기는 Sys.Audit, 목록을 새로 받거나 저장소를 바꾸는 것과 변경 기록은 Sys.Modify 다. 볼 수 없는 하위 탭은 뺀다.
    /// </summary>
    /// <param name="openRepositories">저장소 하위 탭으로 옮긴다.</param>
    public static SubTabsSpec Create(ProxmoxApiClient api, string node, PermissionsInfo permissions, Action? openRepositories = null)
    {
        var tabs = new List<SubTabSpec>();
        if (permissions.CanSysModify || !api.Nodes.UpdatesNeedModify)
            tabs.Add(new SubTabSpec("NodeTab_Updates", () => Updates(api, node, permissions, openRepositories)));
        if (permissions.CanSysAudit)
        {
            tabs.Add(new SubTabSpec(RepositoriesKey, () => Repositories(api, node, permissions.CanSysModify)));
            tabs.Add(new SubTabSpec("Nd_AptHistory", () => AptHistory.Tab(api, node, permissions.CanSyslog),
                api.Nodes.Feature(nameof(NodesApi.AptHistoryAsync))));
        }

        return new SubTabsSpec(tabs);
    }

    private static TableSpec Updates(ProxmoxApiClient api, string node, PermissionsInfo permissions, Action? openRepositories)
    {
        var show = new TableAction
        {
            LabelKey = "Nh_AptShowRepositories", IconKey = "IconChevronRight",
            Run = (_, _) =>
            {
                openRepositories?.Invoke();
                return Task.FromResult<string?>(null);
            }
        };
        IReadOnlyList<Row> updates = [];
        return new TableSpec(async () => updates = await api.Nodes.ListUpdatesAsync(node), UpdateColumns,
            permissions.CanSysModify ? "NodeUpdates_Hint" : "Nh_UpdatesReadOnly", UpdateActions(api, node, permissions, () => updates))
        {
            Banner = async () => (await AptStatus.ReadAsync(api, node)).Banner(withAdvice: false, show)
        };
    }

    private static TableSpec Repositories(ProxmoxApiClient api, string node, bool canEdit)
    {
        AptStatus? status = null;
        return new TableSpec(async () =>
        {
            status = await AptStatus.ReadAsync(api, node);
            return status.Repositories.Repositories
                .Select(repo => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(repo)
                {
                    ["digest"] = status.Repositories.Digest, // 켜고 끌 때 함께 보낸다
                    ["state"] = StateOf(repo, status)
                })
                .ToList();
        }, RepositoryColumns, canEdit ? "NodeApt_Hint" : "Nh_AptReadOnly", RepositoryActions(api, node).NeedingModify(canEdit))
        {
            Banner = () => Task.FromResult(status?.Banner(withAdvice: true))
        };
    }

    /// <summary>상태 열의 값 — warning 으로 시작하면 표가 노랗게 그린다.</summary>
    private static string StateOf(IReadOnlyDictionary<string, string> repo, AptStatus status)
    {
        return AptRepositoryStatus.Of(repo, status.Repositories, status.HasSubscription) switch
        {
            AptProblemKind.EnterpriseWithoutSubscription => "warning-subscription",
            AptProblemKind.Free or AptProblemKind.Test => "warning-production",
            { } => "warning",
            null => AptRepositoryStatus.IsOn(repo, "Enabled") ? "enabled" : "disabled"
        };
    }

    private static string StateName(string state)
    {
        return UiText.T(state switch
        {
            "enabled" => "Common_Enabled",
            "disabled" => "Common_Disabled",
            "warning-subscription" => "Nh_RepoNeedsSubscription",
            "warning-production" => "Nh_RepoNotForProduction",
            _ => "Nh_RepoCheck"
        });
    }

    private static string InstallState(string state)
    {
        return UiText.T(state switch
        {
            "Installed" => "Nh_PackageInstalled",
            "NotInstalled" or "ConfigFiles" => "Nh_PackageMissing",
            _ => "Nh_PackageBroken"
        });
    }

    /// <summary>
    ///     커널과 pve-manager 는 새로 설치해도 다시 시작하기 전에는 옛 버전이 돈다. 설치하다 멈춘 패키지는 warning 으로 시작해 표가 노랗게 그린다.
    /// </summary>
    private static async Task<IReadOnlyList<Row>> PackagesAsync(ProxmoxApiClient api, string node)
    {
        return (await api.Nodes.PackageVersionsAsync(node)).Select(package => new Dictionary<string, string>(package, StringComparer.Ordinal)
        {
            ["running"] = Value(package, "RunningKernel") + Value(package, "ManagerVersion"),
            ["CurrentState"] = Value(package, "CurrentState") is var state and ("Installed" or "NotInstalled" or "ConfigFiles")
                ? state
                : "warning-" + Value(package, "CurrentState")
        }).ToList();
    }

    /// <summary>"9.0.10 → 9.0.11" — 처음 설치되는 것은 새 버전만.</summary>
    private static string Versions(Row update)
    {
        return Value(update, "OldVersion") is { Length: > 0 } old
            ? $"{old} → {Value(update, "Version")}"
            : UiText.T("Nh_NewPackage", Value(update, "Version"));
    }

    private static IReadOnlyList<TableAction> UpdateActions(ProxmoxApiClient api, string node, PermissionsInfo permissions, Func<IReadOnlyList<Row>> updates)
    {
        var canEdit = permissions.CanSysModify;
        var refresh = new TableAction
        {
            LabelKey = "NodeUpdates_RefreshRepo", IconKey = "IconDownload",
            Run = async (_, _) =>
            {
                using var flow = AppUi.BeginWrite(UiText.T("NodeUpdates_RefreshRepo"), confirmed: true); // 목록만 새로 받는다 — 묻지 않는다
                return await RunTaskAsync(api, api.Nodes.RefreshUpdatesAsync(node), "NodeUpdates_Refreshed");
            }
        }.NeedingModify(canEdit);
        // 웹 UI 의 '업그레이드'와 같다 — 노드 셸에서 apt dist-upgrade 를 실행해 진행을 직접 본다(앱마다 확인 흐름이 다르다).
        // 다른 계정에는 서버가 명령 대신 로그인 화면만 연다
        var upgrade = AppParts.Current.AptUpgrade(api, node) with { Lacks = _ => api.MissingRoot };
        return
        [
            .. canEdit && api.IsRoot ? new[] { upgrade, refresh } : [refresh, upgrade], // 휴대폰은 첫 단추만 밖에 보인다 — 할 수 있는 것이 앞이다
            new TableAction
            {
                LabelKey = "NodeApt_Changelog", IconKey = "IconList", NeedsSelection = true, IsDefault = true,
                Run = async (row, owner) =>
                {
                    var package = row!["Package"];
                    var text = await api.Nodes.ChangelogAsync(node, package, Value(row, "Version"));
                    return AppUi.ShowText(owner, UiText.T("NodeApt_ChangelogTitle", package), text);
                }
            }.NeedingModify(canEdit),
            new TableAction
            {
                LabelKey = "Nd_AllChangelogs", IconKey = "IconList", Enabled = () => updates().Count > 0,
                Requires = api.Nodes.Feature(nameof(NodesApi.UpdateChangelogsAsync)),
                Run = (_, owner) => Task.FromResult(AptHistory.ShowPending(api, node, owner))
            }.NeedingModify(canEdit),
            AptHistory.CopyList(updates, update => $"{update["Package"]} {Versions(update)}"),
            new TableAction
            {
                LabelKey = "NodeApt_Versions", IconKey = "IconBox",
                Run = (_, owner) => Task.FromResult(AppUi.ShowView(owner, UiText.T("NodeApt_VersionsTitle", node),
                    new TableSpec(() => PackagesAsync(api, node), PackageVersionColumns, "NodeApt_VersionsHint")))
            }
        ];
    }

    private static IReadOnlyList<TableAction> RepositoryActions(ProxmoxApiClient api, string node)
    {
        return
        [
            new TableAction
            {
                LabelKey = "NodeApt_Toggle", IconKey = "IconSwitch", NeedsSelection = true,
                Run = async (row, _) =>
                {
                    // 목록을 읽은 뒤 파일이 바뀌었으면 서버가 digest 로 거절한다(순번이 다른 저장소를 가리키지 않게)
                    var digest = Value(row!, "digest");
                    var enable = AptRepositoryStatus.IsOn(row!, "Enabled") ? "0" : "1";
                    await api.Nodes.ChangeRepositoryAsync(node, new Dictionary<string, string>
                    {
                        ["path"] = row!["path"], ["index"] = row["index"], ["enabled"] = enable, ["digest"] = digest
                    });
                    return UiText.T(enable == "1" ? "NodeApt_Enabled" : "NodeApt_Disabled");
                }
            },
            new TableAction
            {
                LabelKey = "NodeApt_AddStandard", IconKey = "IconPlus",
                Run = async (_, owner) =>
                {
                    var repos = await api.GetAptRepositoriesAsync(node);
                    var choices = repos.Standard.Where(repo => !AptRepositoryStatus.IsOn(repo, "status")).ToList();

                    return await SubmitAsync(owner, "NodeApt_AddStandard",
                    [
                        new FormField
                        {
                            Key = "handle", LabelKey = "NodeApt_Repository", Kind = FormFieldKind.Choice,
                            Choices = choices.Select(repo => (Value(repo, "handle"), Value(repo, "name"))).ToList(), Required = true
                        },
                        .. choices.Select(AboutRepository)
                    ], values => api.Nodes.AddRepositoryAsync(node, new Dictionary<string, string>
                    {
                        ["handle"] = values["handle"], ["digest"] = repos.Digest
                    }), "NodeApt_Added");
                }
            }
        ];
    }

    /// <summary>고른 표준 저장소의 지금 상태와 쓰임새.</summary>
    private static FormField AboutRepository(IReadOnlyDictionary<string, string> repo)
    {
        var handle = Value(repo, "handle");
        return new FormField
        {
            Key = "about-" + handle, Kind = FormFieldKind.Section,
            LabelKey = repo.ContainsKey("status") ? "Nh_RepoNowOff" : "Nh_RepoNowMissing",
            Hint = UiText.T(handle.EndsWith("no-subscription", StringComparison.Ordinal) ? "Nh_RepoAboutFree"
                : handle.EndsWith("test", StringComparison.Ordinal) ? "Nh_RepoAboutTest" : "Nh_RepoAboutEnterprise"),
            VisibleWhen = values => values["handle"] == handle
        };
    }
}
