using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     Ceph 유지 보수(9.2+) — 상태 경고 음소거, 설치할 수 있는 릴리스, CephFS 삭제. 서버가 9.2 보다 낮으면 버튼·탭이 저절로 빠진다.
/// </summary>
internal static class CephMaintenance
{
    private static readonly IReadOnlyList<TableColumn> MuteColumns =
    [
        new() { Key = "code", HeaderKey = "CephMute_Code", Width = 200 },
        new() { Key = "summary", HeaderKey = "Table_Description", Width = 0 },
        new() { Key = "ttl", HeaderKey = "CephMute_Ttl", Width = 110 },
        new() { Key = "sticky", HeaderKey = "CephMute_Sticky", Width = 70, Format = TableFormats.Flag }
    ];

    private static readonly IReadOnlyList<TableColumn> ReleaseColumns =
    [
        new() { Key = "release", HeaderKey = "Table_Name", Width = 120 },
        new() { Key = "version", HeaderKey = "NodeApt_Version", Width = 120 },
        new() { Key = "available", HeaderKey = "CephRelease_Available", Width = 80, Format = TableFormats.Flag },
        new() { Key = "is-default", HeaderKey = "CephRelease_Default", Width = 80, Format = TableFormats.Flag },
        new() { Key = "unsupported", HeaderKey = "CephRelease_Unsupported", Width = 0, Format = TableFormats.Flag }
    ];

    public static SubTabSpec MutesTab(ProxmoxApiClient api, bool canEdit)
    {
        return new SubTabSpec("CephMute_Tab", () => new TableSpec(() => CephTabs.Guard(() => api.Ceph.HealthMutesAsync()),
                MuteColumns, "CephMute_Hint", MuteActions(api).NeedingModify(canEdit)),
            api.Ceph.Feature(nameof(CephApi.HealthMutesAsync)));
    }

    /// <summary>상태 화면의 경고 하나(code·message·muted)를 끄거나 다시 켠다.</summary>
    public static IReadOnlyList<TableAction> CheckActions(ProxmoxApiClient api)
    {
        var feature = api.Ceph.Feature(nameof(CephApi.SetHealthMuteAsync));
        return
        [
            new TableAction
            {
                LabelKey = "St_CephMute", IconKey = "IconPause", Requires = feature, AppliesTo = row => Value(row, "muted") != "1",
                Run = (row, owner) => MuteAsync(api, row!, owner)
            },
            new TableAction
            {
                LabelKey = "St_CephUnmute", IconKey = "IconPlay", Requires = feature, AppliesTo = row => Value(row, "muted") == "1",
                Confirm = row => UiText.T("St_CephUnmuteConfirm", row!["message"]),
                Run = async (row, _) => await RunTaskAsync(api, api.Ceph.SetHealthMuteAsync(row!["code"], false), "CephMute_Done")
            }
        ];
    }

    private static async Task<string?> MuteAsync(ProxmoxApiClient api, IReadOnlyDictionary<string, string> check, object? owner)
    {
        var title = UiText.T("St_CephMuteTitle", check["code"]);
        var values = await AppUi.FormAsync(owner, title,
        [
            new FormField
            {
                Key = "about", Kind = FormFieldKind.Section, LabelKey = check["message"], Hint = UiText.T("St_CephMuteAbout")
            },
            new FormField
            {
                Key = "ttl", LabelKey = "St_CephMuteFor", Kind = FormFieldKind.Choice,
                Choices =
                [
                    ("", "St_CephMuteForever"), ("1h", "St_CephMute1h"), ("1d", "St_CephMute1d"), ("1w", "St_CephMute1w"),
                    ("4w", "St_CephMute4w")
                ]
            },
            new FormField { Key = "sticky", LabelKey = "St_CephMuteSticky", Kind = FormFieldKind.Bool }
        ]);
        if (values is null) return null;

        using var flow = AppUi.BeginWrite(title, confirmed: true); // 이 창에서 이미 확인했다
        await api.Ceph.SetHealthMuteAsync(check["code"], true, values["ttl"], values["sticky"] == "1");
        return UiText.T("CephMute_Done");
    }

    private static IReadOnlyList<TableAction> MuteActions(ProxmoxApiClient api)
    {
        return
        [
            new TableAction
            {
                LabelKey = "CephMute_Add", IconKey = "IconPause",
                Run = (_, owner) => SubmitTaskAsync(api, owner, UiText.T("CephMute_Add"),
                [
                    new FormField { Key = "code", LabelKey = "CephMute_Code", Required = true, Trim = true,
                        Hint = UiText.T("CephMute_CodeHint") },
                    new FormField
                    {
                        Key = "ttl", LabelKey = "CephMute_Ttl", Trim = true, Hint = UiText.T("CephMute_TtlHint")
                    },
                    new FormField { Key = "sticky", LabelKey = "CephMute_Sticky", Kind = FormFieldKind.Bool }
                ], values => api.Ceph.SetHealthMuteAsync(values["code"], true, values["ttl"], values["sticky"] == "1"),
                    "CephMute_Done")
            },
            new TableAction
            {
                LabelKey = "CephMute_Remove", IconKey = "IconPlay", NeedsSelection = true,
                Run = async (row, _) => await RunTaskAsync(api,
                    api.Ceph.SetHealthMuteAsync(row!["code"], false), "CephMute_Done")
            }
        ];
    }

    /// <summary>클러스터 전체 데몬 순차 재시작과 릴리스 보기 — 플래그 탭(클러스터 단위)에 둔다.</summary>
    public static IReadOnlyList<TableAction> ClusterActions(ProxmoxApiClient api, string node, bool canEdit)
    {
        return
        [
            CephRestart.Cluster(api, node).NeedingModify(canEdit),
            new TableAction
            {
                LabelKey = "CephMeta_Show", IconKey = "IconList",
                Run = async (_, owner) => AppUi.ShowText(owner, UiText.T("CephMeta_Show"),
                    await api.Ceph.ClusterMetadataJsonAsync())
            },
            new TableAction
            {
                LabelKey = "CephRelease_Show", IconKey = "IconBox",
                Requires = api.Ceph.Feature(nameof(CephApi.ReleasesAsync)),
                Run = (_, owner) => Task.FromResult(AppUi.ShowView(owner, UiText.T("CephRelease_Show"),
                    new TableSpec(() => api.Ceph.ReleasesAsync(node), ReleaseColumns, "CephRelease_Hint")))
            }
        ];
    }

    /// <summary>CephFS 삭제(9.2+) — 이름을 그대로 입력해야 지운다. 풀·PVE 저장소도 함께 지울지 고른다.</summary>
    public static TableAction DeleteFileSystem(ProxmoxApiClient api, string node)
    {
        return new TableAction
        {
            LabelKey = "Action_Delete", IconKey = "IconTrash", NeedsSelection = true,
            Requires = api.Ceph.Feature(nameof(CephApi.DeleteFileSystemAsync)),
            Run = (row, owner) => DeleteFileSystemAsync(api, node, Value(row!, "name"), owner)
        };
    }

    private static Task<string?> DeleteFileSystemAsync(ProxmoxApiClient api, string node, string name,
        object? owner)
    {
        return SubmitTaskAsync(api, owner, UiText.T("CephFs_DeleteTitle", name),
        [
            new FormField { Key = "remove-pools", LabelKey = "CephFs_RemovePools", Kind = FormFieldKind.Bool },
            new FormField { Key = "remove-storages", LabelKey = "NodeDisks_CleanupConfig", Kind = FormFieldKind.Bool },
            TypeToConfirmField(expected: name)
        ], values => api.Ceph.DeleteFileSystemAsync(node, name, values["remove-pools"] == "1",
            values["remove-storages"] == "1"), "CephFs_Deleted", TypedMatches(name));
    }
}
