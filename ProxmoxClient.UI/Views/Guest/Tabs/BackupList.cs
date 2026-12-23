using System.Globalization;
using System.Net.Http;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views.Shared;
using static ProxmoxClient.Presentation.Shared.ActionHelpers;
using static ProxmoxClient.Presentation.Shared.FormHelpers;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, string>;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>이 게스트의 백업 — 최신순.</summary>
/// <param name="Unread">읽지 못한 저장소. 그 안의 백업은 빠져 있다.</param>
internal sealed record GuestBackups(IReadOnlyList<Row> Items, IReadOnlyList<string> Unread)
{
    private const int StaleDays = 7;

    public Row? Last => Items.Count > 0 ? Items[0] : null;

    /// <summary>마지막 백업 뒤로 지난 날 — 백업이 없으면 null.</summary>
    public int? Age => Last is { } last ? (int)(DateTimeOffset.UtcNow - BackupList.Created(last)).TotalDays : null;

    public bool IsStale => Age is null or >= StaleDays;

    /// <summary>"3일 전 (2026-12-20 03:00) · 3.2 GB · local"</summary>
    public string LastText
    {
        get
        {
            if (Last is not { } last) return Loc.T(Unread.Count == 0 ? "Common_None" : "Common_Unknown");

            var hours = (int)(DateTimeOffset.UtcNow - BackupList.Created(last)).TotalHours;
            var ago = Age > 0 ? Loc.T("Guest2_DaysAgo", Age) : hours > 0 ? Loc.T("Guest2_HoursAgo", hours) : Loc.T("Guest2_JustNow");
            return $"{ago} ({TableFormats.EpochDate(last["ctime"])}) · {TableFormats.Bytes(Value(last, "size"))} · {last["place"]}";
        }
    }
}

/// <summary>
///     이 게스트의 백업 파일 목록 — 볼 수 있는 백업 저장소를 모두 훑는다(이전하기 전 노드에 남은 백업도 보인다).
/// </summary>
internal static class BackupList
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "ctime", HeaderKey = "BackupList_Created", Width = 140, Format = TableFormats.EpochDate },
        new() { Key = "place", HeaderKey = "Table_Storage", Width = 110, Mobile = MobileColumn.Summary },
        new() { Key = "size", HeaderKey = "Table_Size", Width = 90, Format = TableFormats.Bytes, Mobile = MobileColumn.Summary },
        new() { Key = "protected", HeaderKey = "BackupList_Protected", Width = 90, Format = TableFormats.Flag },
        new() { Key = "notes", HeaderKey = "Table_Comment", Width = 160, Mobile = MobileColumn.Summary },
        new() { Key = "volid", HeaderKey = "BackupList_File", Width = 0, Format = TableFormats.VolumeName }
    ];

    /// <param name="loaded">목록을 읽을 때마다 부른다.</param>
    public static TableTab Create(ProxmoxApiClient api, PveResource guest, bool canRestore, Action<GuestBackups>? loaded = null)
    {
        var actions = new List<TableAction>
        {
            new()
            {
                LabelKey = "BackupList_ShowConfig", IconKey = "IconList", NeedsSelection = true,
                Run = async (row, owner) =>
                {
                    if (row is null) return null;

                    var text = await api.Guests.BackupConfigAsync(row["node"], row["volid"]);
                    return TextViewWindow.ShowModal(owner, Loc.T("BackupList_ConfigTitle", row["volid"]), text);
                }
            },
            new()
            {
                LabelKey = "BackupList_Notes", IconKey = "IconPencil", NeedsSelection = true,
                Run = (row, owner) => row is null ? Task.FromResult<string?>(null) : EditNotesAsync(api, row, owner)
            },
            DeleteAction(row => Loc.T("BackupList_DeleteConfirm", row["volid"]),
                row => api.Storage.DeleteVolumeAsync(row["node"], row["storage"], row["volid"]), "BackupList_Deleted")
        };

        if (canRestore)
            actions.Insert(0, BackupRestore.Action(api, row => row["node"]));

        return new TableTab(async () =>
        {
            var backups = await FindAsync(api, guest);
            loaded?.Invoke(backups);
            return backups.Items;
        }, Columns, "BackupList_Hint", actions);
    }

    /// <summary>백업 저장소를 한꺼번에 읽는다 — 하나를 못 읽어도 나머지는 보인다.</summary>
    public static async Task<GuestBackups> FindAsync(ProxmoxApiClient api, PveResource guest)
    {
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
        return new GuestBackups(files
            .SelectMany(f => f.Files.Select(file => (Row)new Dictionary<string, string>(file, StringComparer.Ordinal)
            {
                ["storage"] = f.Storage.Storage, ["node"] = f.Storage.Node, ["place"] = f.Place
            }))
            .OrderByDescending(Created).ToList(), unread);
    }

    public static DateTimeOffset Created(Row backup)
    {
        return DateTimeOffset.FromUnixTimeSeconds(long.Parse(Value(backup, "ctime"), CultureInfo.InvariantCulture));
    }

    /// <summary>메모·보호 설정만 바꾼다(볼륨 내용은 그대로).</summary>
    private static Task<string?> EditNotesAsync(ProxmoxApiClient api, Row row, object? owner)
    {
        return SubmitAsync(owner, Loc.T("BackupList_NotesTitle", row["volid"]),
        [
            new FormField { Key = "notes", LabelKey = "Table_Comment", Initial = Value(row, "notes") },
            new FormField
            {
                Key = "protected", LabelKey = "BackupList_Protected", Kind = FormFieldKind.Bool,
                Initial = Value(row, "protected") is "1" or "true" ? "1" : "0"
            }
        ], values => api.Storage.UpdateVolumeAsync(row["node"], row["storage"], row["volid"], values),
            "BackupList_Saved", titleIsKey: false);
    }
}
