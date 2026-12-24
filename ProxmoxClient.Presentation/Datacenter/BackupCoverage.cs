using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>어느 백업 작업에도 없는 게스트 — 표 위에서 알리고, 그 자리에서 작업에 넣는다.</summary>
internal static class BackupCoverage
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "vmid", HeaderKey = "Table_Guest", Width = 80, Mobile = MobileColumn.Summary },
        new() { Key = "name", HeaderKey = "Table_Name", Width = 0, Mobile = MobileColumn.Title },
        new() { Key = "type", HeaderKey = "Table_Type", Width = 80, Format = SearchTab.TypeName, Mobile = MobileColumn.Summary }
    ];

    public static async Task<TableBanner?> BannerAsync(ProxmoxApiClient api, bool canEdit)
    {
        var guests = await api.Jobs.NotBackedUpAsync();
        if (guests.Count == 0) return null;

        var names = Names(guests.Select(g => $"{g["vmid"]} {Value(g, "name")}").ToList(), 3);
        var show = new TableAction
        {
            LabelKey = "Dc2_ShowList", IconKey = "IconList",
            Run = (_, owner) => Task.FromResult(AppUi.ShowView(owner, UiText.T("DcBackup_NotBackedUp"),
                new TableSpec(() => api.Jobs.NotBackedUpAsync(), Columns, "DcBackup_NotBackedUpHint",
                    canEdit ? [AddToJob(api, row => [row!["vmid"]], needsSelection: true)] : null)))
        };
        return new TableBanner(UiText.T("Dc2_NotBackedUp", guests.Count, names), false,
            canEdit ? [show, AddToJob(api, _ => guests.Select(g => g["vmid"]).ToList(), needsSelection: false)] : [show]);
    }

    private static TableAction AddToJob(ProxmoxApiClient api,
        Func<IReadOnlyDictionary<string, string>?, IReadOnlyList<string>> guests, bool needsSelection)
    {
        return new TableAction
        {
            LabelKey = "Dc2_AddToJob", IconKey = "IconPlus", NeedsSelection = needsSelection,
            Run = (row, owner) => AddAsync(api, guests(row), owner)
        };
    }

    /// <summary>게스트를 골라 둔 작업이 있으면 어디에 넣을지 묻고, 그 작업의 편집 창을 게스트를 더 고른 채로 연다.</summary>
    private static async Task<string?> AddAsync(ProxmoxApiClient api, IReadOnlyList<string> guests, object? owner)
    {
        var jobs = (await api.Jobs.ListBackupJobsAsync()).Where(job => BackupJobEditor.SelectionOf(job) == "vmid")
            .Select(job => (job["id"], $"{job["id"]} - {Value(job, "schedule")} - {Value(job, "storage")}")).ToList();
        if (jobs.Count == 0) return await BackupJobEditor.EditAsync(api, null, owner, guests);

        var picked = await AppUi.FormAsync(owner, UiText.T("Dc2_AddToJob"),
        [
            new FormField { Key = "job", LabelKey = "Dc2_WhichJob", Kind = FormFieldKind.Choice, Choices = [("", "Dc2_NewJob"), ..jobs] }
        ]);
        return picked is null ? null : await BackupJobEditor.EditAsync(api, picked["job"] is { Length: > 0 } id ? id : null, owner, guests);
    }
}
