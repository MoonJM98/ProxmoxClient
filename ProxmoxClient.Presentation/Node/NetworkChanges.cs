using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Node;

/// <summary>
///     적용하지 않은 네트워크 변경 — 고친 것은 서버의 interfaces.new 에만 있다가 [적용]하거나 노드를 다시 시작할 때 반영된다.
///     잘못 고쳐도 바로 접속이 끊기지 않는 대신, 남아 있는 것을 모르고 재부팅할 수 있어 표 위에 알린다.
/// </summary>
internal static class NetworkChanges
{
    private const int MaxConfirmLines = 60;

    /// <param name="diff">지금 설정과의 차이. 비면 알릴 것이 없다.</param>
    /// <param name="canEdit">아니면 내용만 볼 수 있다.</param>
    public static TableBanner? Banner(ProxmoxApiClient api, string node, string diff, bool canEdit)
    {
        if (diff.Trim().Length == 0) return null;

        var show = new TableAction
        {
            LabelKey = "Nh_NetworkShowChanges", IconKey = "IconEye",
            Run = (_, owner) => Task.FromResult(AppUi.ShowDiff(owner, UiText.T("Nh_NetworkChangesTitle", node), diff))
        };
        return new TableBanner(UiText.T("Nh_NetworkPending"), false, [show, .. Actions(api, node).NeedingModify(canEdit)]);
    }

    private static IReadOnlyList<TableAction> Actions(ProxmoxApiClient api, string node)
    {
        return
        [
            new TableAction
            {
                LabelKey = "NodeNetwork_Apply", IconKey = "IconCheck", Run = (_, owner) => ApplyAsync(api, node, owner)
            },
            new TableAction
            {
                LabelKey = "NodeNetwork_Revert", IconKey = "IconUndo", IsDanger = true,
                Confirm = _ => UiText.T("NodeNetwork_RevertConfirm", node),
                Run = async (_, _) =>
                {
                    await api.Nodes.RevertNetworkAsync(node);
                    return UiText.T("NodeNetwork_Reverted");
                }
            }
        ];
    }

    /// <summary>표를 읽은 뒤 더 바뀌었을 수 있어, 지금 적용될 내용을 다시 읽어 보이고 묻는다.</summary>
    private static async Task<string?> ApplyAsync(ProxmoxApiClient api, string node, object? owner)
    {
        var (_, diff) = await api.Nodes.NetworkAsync(node);
        if (diff.Trim().Length == 0) return UiText.T("NodeNetwork_NoChanges");
        if (!await AppUi.ConfirmAsync(owner, UiText.T("NodeNetwork_ApplyDiff", ShortDiff(diff), node), UiText.T("NodeNetwork_Apply")))
            return null;

        using var flow = AppUi.BeginWrite(UiText.T("NodeNetwork_Apply"), confirmed: true);
        return await RunTaskAsync(api, api.Nodes.ApplyNetworkAsync(node), "Nh_NetworkApplied");
    }

    /// <summary>확인 창에 맞게 줄인다(머리 줄 빼고 앞 60줄).</summary>
    private static string ShortDiff(string diff)
    {
        var lines = diff.ReplaceLineEndings("\n").Split('\n')
            .Where(l => !l.StartsWith("--- ", StringComparison.Ordinal) && !l.StartsWith("+++ ", StringComparison.Ordinal))
            .ToList();
        return lines.Count <= MaxConfirmLines
            ? string.Join('\n', lines).Trim()
            : string.Join('\n', lines.Take(MaxConfirmLines)) + $"\n… (+{lines.Count - MaxConfirmLines})";
    }
}
