using System.Net.Http;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Storage;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Storage;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>이 게스트의 백업 — 최신순.</summary>
/// <param name="Unread">읽지 못한 저장소. 그 안의 백업은 빠져 있다.</param>
/// <param name="Lacking">백업을 볼 수 없는 사용자에게 모자란 권한.</param>
internal sealed record GuestBackups(IReadOnlyList<Row> Items, IReadOnlyList<string> Unread, string? Lacking = null)
{
    private const int StaleDays = 7;

    public Row? Last => Items.Count > 0 ? Items[0] : null;

    /// <summary>마지막 백업 뒤로 지난 날 — 백업이 없으면 null.</summary>
    public int? Age => Last is { } last ? (int)(DateTimeOffset.UtcNow - BackupRows.Created(last)).TotalDays : null;

    public bool IsStale => Lacking is null && Age is null or >= StaleDays;

    /// <summary>"3일 전 (2026-12-20 03:00) · 3.2 GB · local"</summary>
    public string LastText => Last is { } last
        ? $"{Ago(last)} ({TableFormats.EpochDate(last["ctime"])}) · {TableFormats.Bytes(Value(last, "size"))} · {last["place"]}"
        : Lacking is null ? NoneText : $"{NoneText} · {Loc.T("Rs_NeedsPrivilege", Lacking)}";

    /// <summary>"3일 전 · local" — 한 줄에 다 적을 수 없는 휴대폰 상세에.</summary>
    public string ShortText => Last is { } last ? $"{Ago(last)} · {last["place"]}" : NoneText;

    private string NoneText => Loc.T(Unread.Count == 0 && Lacking is null ? "Common_None" : "Common_Unknown");

    private string Ago(Row last)
    {
        var hours = (int)(DateTimeOffset.UtcNow - BackupRows.Created(last)).TotalHours;
        return Age > 0 ? Loc.T("Guest2_DaysAgo", Age) : hours > 0 ? Loc.T("Guest2_HoursAgo", hours) : Loc.T("Guest2_JustNow");
    }
}

/// <summary>
///     이 게스트의 백업 파일 목록 — 볼 수 있는 백업 저장소를 모두 훑는다(이전하기 전 노드에 남은 백업도 보인다).
/// </summary>
internal static class BackupList
{
    private static readonly IReadOnlyList<TableColumn> Columns =
        BackupRows.Columns(new TableColumn { Key = "place", HeaderKey = "Table_Storage", Width = 110, Mobile = MobileColumn.Summary });

    /// <param name="loaded">목록을 읽을 때마다 부른다.</param>
    public static TableTab Create(ProxmoxApiClient api, PveResource guest, PermissionsInfo permissions, Action<GuestBackups>? loaded = null)
    {
        var place = (Row row) => (row["node"], row["storage"]);
        List<TableAction> actions =
        [
            BackupRestore.Action(api, row => row["node"], permissions.CanAllocate),
            FileRestoreBrowser.Create(api, place), ..BackupActions.Create(api, place, canChange: true)
        ];
        return new TableTab(async () =>
        {
            var backups = await FindAsync(api, guest, permissions);
            loaded?.Invoke(backups);
            return backups.Items;
        }, Columns, "BackupList_Hint", actions);
    }

    /// <summary>백업 저장소를 한꺼번에 읽는다 — 하나를 못 읽어도 나머지는 보인다.</summary>
    public static async Task<GuestBackups> FindAsync(ProxmoxApiClient api, PveResource guest, PermissionsInfo permissions)
    {
        if (permissions.LackingBackups() is { } lacking) return new GuestBackups([], [], lacking);

        // 여러 노드가 함께 쓰는 저장소는 한 번만, 되도록 이 게스트의 노드로 읽는다
        var storages = (await api.GetClusterStoragesAsync())
            .Where(s => s.Content.Split(',').Contains("backup"))
            .OrderByDescending(s => s.IsActive).ThenByDescending(s => s.Node == guest.Node)
            .DistinctBy(s => s.IsShared ? s.Storage : s.Id)
            .Select(s => (Storage: s, Place: s.IsShared || s.Node == guest.Node ? s.Storage : $"{s.Storage} ({s.Node})"))
            .ToList();
        var unread = storages.Where(s => !s.Storage.IsActive).Select(s => s.Place).ToList();
        var files = await Task.WhenAll(storages.Where(s => s.Storage.IsActive).Select(async s =>
        {
            try
            {
                return (s.Storage, s.Place, Files: await api.Storage.ContentAsync(s.Storage.Node, s.Storage.Storage, "backup", guest.VmId));
            }
            catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
            {
                PresentationLog.Warn($"[백업] {s.Place} 읽기 실패: {ex.Message}");
                unread.Add(s.Place);
                return (s.Storage, s.Place, Files: []);
            }
        }));
        return new GuestBackups(BackupRows.Sorted(files
            .SelectMany(f => f.Files.Where(file => BackupRows.IsOf(guest, file)).Select(file => new Dictionary<string, string>(file, StringComparer.Ordinal)
            {
                ["storage"] = f.Storage.Storage, ["node"] = f.Storage.Node, ["place"] = f.Place
            }))), unread);
    }
}
