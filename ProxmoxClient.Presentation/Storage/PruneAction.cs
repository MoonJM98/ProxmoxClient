using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Storage;

/// <summary>
///     백업 정리(웹 UI 의 Prune group) — 고른 백업의 게스트 백업들에 보존 규칙을 적용한다. 규칙은 저장소 설정으로
///     채워 두고 바꿀 수 있으며, 서버의 미리 보기로 지울 백업을 보여 준 뒤 확인을 받아야 지운다.
/// </summary>
internal static class PruneAction
{
    /// <summary>확인 문구에 이름을 늘어놓을 최대 개수 — 넘으면 "외 N개".</summary>
    private const int MaxListed = 15;

    public static TableAction Create(ProxmoxApiClient api, string node, string storage)
    {
        return new TableAction
        {
            LabelKey = "Prune_Action", IconKey = "IconScissors", NeedsSelection = true, IsDanger = true,
            AppliesTo = row => int.TryParse(Value(row, "vmid"), out _) && BackupRows.KindOf(row) is not null, BlockedKey = "Prune_NoGuest",
            Run = (row, owner) => RunAsync(api, node, storage, row!, owner)
        };
    }

    private static async Task<string?> RunAsync(ProxmoxApiClient api, string node, string storage,
        IReadOnlyDictionary<string, string> row, object? owner)
    {
        var (kind, vmid) = (BackupRows.KindOf(row)!.Value, int.Parse(row["vmid"]));
        var current = await CurrentRulesAsync(api, storage);
        string? upid = null;
        var kept = 0;
        var title = UiText.T("Prune_Title", vmid, storage);
        var sent = await AppUi.SubmitFormAsync(owner, title, StorageActions.PruneFields(current), async values =>
        {
            var rules = StorageActions.PruneBackups(values);
            if (rules.Length == 0) rules = "keep-all=1"; // 칸을 모두 비우면 아무것도 지우지 않는다
            var preview = await api.Storage.PrunePreviewAsync(node, storage, rules, kind, vmid);
            var removed = preview.Where(p => Value(p, "mark") == "remove").Select(p => Value(p, "volid")).ToList();
            kept = preview.Count - removed.Count;
            if (removed.Count == 0) return;

            var listed = string.Join('\n', removed.Take(MaxListed));
            if (removed.Count > MaxListed) listed += '\n' + UiText.T("Prune_More", removed.Count - MaxListed);
            // 지울 백업을 보이고 묻는다 — 되돌릴 수 없으므로 위험 표시로. 취소하면 규칙을 고칠 수 있다
            if (!await AppUi.ConfirmAsync(owner, UiText.T("Prune_Confirm", removed.Count, kept, listed),
                    UiText.T("TableTab_ConfirmTitle"), destructive: true))
                throw new WriteCancelledException("DELETE", "prunebackups");

            using var flow = AppUi.BeginWrite(title, confirmed: true);
            upid = await api.Storage.PruneAsync(node, storage, rules, kind, vmid);
        }, StorageActions.ValidateKeep);
        if (sent is null) return null;

        return upid is null
            ? UiText.T("Prune_NothingToRemove", kept)
            : await RunTaskAsync(api, Task.FromResult(upid), "Prune_Done");
    }

    /// <summary>
    ///     저장소 설정의 보존 규칙 — 설정 읽기(Datastore.Allocate)가 없는 사용자는 빈 값(모두 보관)에서 시작한다.
    /// </summary>
    private static async Task<string> CurrentRulesAsync(ProxmoxApiClient api, string storage)
    {
        try
        {
            var config = await api.Storage.GetAsync(storage);
            return config.TryGetValue("prune-backups", out var raw) ? PropertyString.FromJsonObject(raw) : "";
        }
        catch (ProxmoxApiException ex) when (ex.StatusCode == 403)
        {
            return string.Empty;
        }
    }
}
