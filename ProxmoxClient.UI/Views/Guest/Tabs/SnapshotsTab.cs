using Avalonia.Controls;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>
///     게스트 스냅숏 탭 — 이어진 순서대로 들여쓴 목록과 만들기·설명 편집·되돌리기·복제·삭제.
/// </summary>
public sealed class SnapshotsTab : UserControl
{
    private static readonly IReadOnlyList<TableColumn> Columns =
    [
        new() { Key = "tree", HeaderKey = "MainWindow_40", Width = 200 },
        new() { Key = "created", HeaderKey = "SnapshotDialog_02", Width = 170, Format = TableFormats.EpochDate, Mobile = MobileColumn.Summary },
        new() { Key = "ram", HeaderKey = "Common_Memory", Width = 90, Mobile = MobileColumn.Summary },
        new() { Key = "description", HeaderKey = "FirewallWindow_13", Width = 0, Mobile = MobileColumn.Summary }
    ];

    /// <summary>자동 스냅숏처럼 길게 이어지면 이름이 오른쪽으로 밀려난다 — 이 깊이까지만 들여쓴다.</summary>
    private const int MaxIndent = 8;

    private readonly ProxmoxApiClient _api;
    private readonly PveResource _guest;
    private readonly TableTab _table;
    private HashSet<string> _names = [];
    private bool _isSupported = true; // 디스크와 장치가 스냅숏을 지원하는가 — 읽기 전에는 막지 않는다

    public SnapshotsTab(ProxmoxApiClient api, PveResource guest, PermissionsInfo permissions)
    {
        _api = api;
        _guest = guest;
        var lacking = permissions.Missing("VM.Snapshot");
        Content = _table = new TableTab(LoadAsync, Columns, "SnapshotsTab_Hint",
        [
            new TableAction
            {
                LabelKey = "SnapshotDialog_08", IconKey = "IconCamera", Enabled = () => _isSupported, Lacks = _ => lacking,
                Run = (_, _) => CreateAsync()
            },
            new TableAction
            {
                LabelKey = "SnapshotDialog_EditNote", IconKey = "IconPencil", NeedsSelection = true, IsDefault = true, Lacks = _ => lacking,
                Run = EditNoteAsync
            },
            new TableAction
            {
                LabelKey = "Snapshot_Rollback", IconKey = "IconUndo", NeedsSelection = true,
                Lacks = _ => permissions.Missing("VM.Snapshot", "VM.Snapshot.Rollback"),
                Run = RollbackAsync
            },
            new TableAction
            {
                LabelKey = "Bk_CloneFromHere", IconKey = "IconCopy", NeedsSelection = true, Lacks = _ => permissions.Missing("VM.Clone"),
                Run = async (row, _) =>
                {
                    await AppServices.Navigator.PushViewAsync(Loc.T("CloneWindow_01"), new CloneWindow(_api, _guest, row!["_name"]));
                    return null;
                }
            },
            new TableAction
            {
                LabelKey = "Gs_SnapshotConfig", IconKey = "IconList", NeedsSelection = true,
                Run = (row, owner) => Task.FromResult(AppUi.ShowView(owner, Loc.T("Gs_SnapshotConfigTitle", row!["_name"]),
                    SnapshotConfig.View(_api, _guest, row["_name"])))
            },
            new TableAction
            {
                LabelKey = "Common_Delete", IconKey = "IconTrash", NeedsSelection = true, Lacks = _ => lacking,
                Confirm = row => Loc.T("Snapshot_DeleteText", row!["_name"]),
                Run = async (row, _) => await WaitAsync(
                    await _api.DeleteSnapshotAsync(_guest.Node, _guest.Kind, _guest.VmId, row!["_name"]),
                    Loc.T("Snapshot_Deleting", row["_name"]))
            }
        ], refreshEvery: GuestNavigator.RefreshEvery)
        {
            Banner = () => Task.FromResult(_isSupported ? null : new TableBanner(Loc.T("Gs_NoSnapshot")))
        };
        AttachedToVisualTree += async (_, _) => await CheckSupportAsync();
    }

    /// <summary>다른 곳에서 건 스냅숏·전원 작업이 끝나면 바로 맞춘다.</summary>
    public void OnTaskChanged(PveTask task)
    {
        if (task.IsRunning) return;

        _ = _table.RefreshAsync();
        _ = CheckSupportAsync();
    }

    private async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> LoadAsync()
    {
        var snapshots = await _api.GetSnapshotsAsync(_guest.Node, _guest.Kind, _guest.VmId);
        _names = snapshots.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        return Tree(snapshots)
            .Select(s => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["tree"] = s.Label,
                ["_name"] = s.Snapshot.Name,
                ["created"] = TableFormats.Epoch(s.Snapshot.SnapTimeUtc),
                ["ram"] = s.Snapshot.HasRam ? Loc.T("SnapshotDialog_03") : string.Empty,
                ["description"] = s.Snapshot.Description?.Trim() ?? string.Empty
            })
            .ToList();
    }

    /// <summary>
    ///     부모 바로 아래에 자식을 들여써 이어진 순서를 보인다. "current" 는 현재 상태를 나타내는 가상 항목이라,
    ///     그 부모(지금 상태가 이어진 스냅숏)에 '지금' 을 붙인다. 부모가 목록에 없으면 맨 바깥에 둔다(웹 UI 와 같음).
    /// </summary>
    private static IEnumerable<(PveSnapshot Snapshot, string Label)> Tree(IReadOnlyList<PveSnapshot> snapshots)
    {
        var now = snapshots.FirstOrDefault(s => s.Name == "current")?.Parent;
        var children = snapshots.Where(s => s.Name != "current").OrderBy(s => s.SnapTimeUtc)
            .ToLookup(s => snapshots.Any(p => p.Name == s.Parent) ? s.Parent : null);
        return Below(null, 0);

        IEnumerable<(PveSnapshot, string)> Below(string? parent, int depth)
        {
            var indent = depth == 0 ? string.Empty : new string(' ', 4 * (Math.Min(depth, MaxIndent) - 1)) + "└ ";
            foreach (var snapshot in children[parent])
            {
                yield return (snapshot, indent + (snapshot.Name == now ? Loc.T("Guest2_SnapshotNow", snapshot.Name) : snapshot.Name));
                foreach (var child in Below(snapshot.Name, depth + 1)) yield return child;
            }
        }
    }

    private string SuggestName()
    {
        var name = $"snap-{DateTime.Now:yyyyMMdd-HHmm}";
        return _names.Contains(name) ? $"{name}-{DateTime.Now:ss}" : name;
    }

    private async Task CheckSupportAsync()
    {
        var supported = await SnapshotOptions.IsSupportedAsync(_api, _guest);
        if (supported == _isSupported) return;

        _isSupported = supported;
        await _table.RefreshAsync();
    }

    /// <summary>
    ///     스냅숏으로 되돌린다 — 경고와 함께 "되돌린 뒤 시작" 을 고르게 한다(start=1, 7.2+). 켜져 있던 게스트는 다시 켜는 것이 기본이다.
    ///     RAM 을 담은 VM 스냅숏은 서버가 알아서 켜므로 그 칸을 두지 않는다.
    /// </summary>
    private async Task<string?> RollbackAsync(IReadOnlyDictionary<string, string>? row, object? owner)
    {
        if (row is null) return null;

        var name = row["_name"];
        var warning = Loc.T("Snapshot_RollbackText", name, $"{_guest.VmId} {_guest.Name}");
        var canStart = _api.Supports(Core.Api.Versioning.PveApiVersion.Parse(ProxmoxApiClient.RollbackStartSince))
                       && row["ram"].Length == 0;
        var label = Loc.T("Snapshot_RollingBack", name);
        var upid = string.Empty;
        // 창에서 경고를 읽고 눌렀다 — 다시 묻지 않는다
        async Task SendAsync(bool start)
        {
            using var flow = WriteConfirmation.Begin(label, confirmed: true);
            upid = await _api.RollbackSnapshotAsync(_guest.Node, _guest.Kind, _guest.VmId, name, start);
        }

        if (canStart)
        {
            await GuestStatus.TryRefreshAsync(_api, _guest); // 지금 켜져 있는지가 처음 값이다
            var values = await FormDialog.SubmitAsync(Loc.T("Snapshot_RollbackTitle"),
            [
                new FormField { Key = "warning", LabelKey = "Guest2_RollbackWarning", Kind = FormFieldKind.Notice, Hint = warning },
                new FormField
                {
                    Key = "start", LabelKey = "Snapshot_RollbackStart", Kind = FormFieldKind.Bool, Initial = _guest.IsRunning ? "1" : "0"
                }
            ], form => SendAsync(form["start"] == "1"));
            if (values is null) return null;
        }
        else
        {
            if (!await Ask.ConfirmAsync(warning, Loc.T("Snapshot_RollbackTitle"), destructive: true)) return null;

            await SendAsync(false);
        }

        return await WaitAsync(upid, label);
    }

    /// <summary>설명(메모)만 바꾼다 — 스냅숏 내용은 그대로라 작업 없이 바로 끝난다.</summary>
    private async Task<string?> EditNoteAsync(IReadOnlyDictionary<string, string>? row, object? owner)
    {
        if (row is null) return null;

        var name = row["_name"];
        return await ActionHelpers.SubmitAsync(owner, Loc.T("SnapshotDialog_EditNoteTitle", name),
        [
            new FormField
            {
                Key = "description", LabelKey = "FirewallWindow_13", Kind = FormFieldKind.Multiline,
                Initial = row["description"], CanLoadFile = false
            }
        ], async values =>
        {
            await _api.UpdateSnapshotDescriptionAsync(_guest.Node, _guest.Kind, _guest.VmId, name, values["description"]);
            return string.Empty;
        }, Loc.T("SnapshotDialog_NoteSaved", name), titleIsKey: false);
    }

    /// <summary>작업이 끝날 때까지 기다린 뒤 결과 문구를 돌려준다(실패도 문구로 — 목록의 상태 줄에 보인다).</summary>
    private async Task<string?> WaitAsync(string upid, string label)
    {
        var task = await _api.WaitTaskAsync(upid);
        return task.IsOk ? Loc.T("SnapshotDialog_Done", label) : Loc.T("SnapshotDialog_Failed", label, task.Status);
    }

    /// <summary>이름·설명·메모리 포함을 창으로 받아 만든다.</summary>
    private async Task<string?> CreateAsync()
    {
        return await SnapshotForm.ShowAsync(_api, _guest, SuggestName()) is { } made
            ? await WaitAsync(made.Upid, Loc.T("Snapshot_Creating", made.Name))
            : null;
    }
}
