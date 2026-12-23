using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest.Hardware;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>
///     게스트 스냅숏 탭 — 이어진 순서대로 들여쓴 목록(설명 편집·되돌리기·복제·삭제)과 아래의 새 스냅숏 칸.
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
    private readonly TextBox _newName = new();
    private readonly TextBox _newDescription = new();
    private readonly CheckBox _includeRam = new() { Content = Loc.T("SnapshotDialog_09") };
    private readonly TextBlock _note = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _create;
    private readonly TextBlock _status = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 8, 16, 10) };
    private HashSet<string> _names = [];
    private string _suggested = string.Empty;
    private SnapshotOptions _options = SnapshotOptions.Unknown;

    public SnapshotsTab(ProxmoxApiClient api, PveResource guest)
    {
        _api = api;
        _guest = guest;

        // 휴대폰: 아래에 늘 펼친 입력 칸 대신 위 단추로 입력 창을 띄운다(목록이 화면을 다 쓰게)
        var mobile = !PlatformInfo.IsDesktop;
        var createAction = new TableAction
        {
            LabelKey = "SnapshotDialog_06", IconKey = "IconCamera", Enabled = () => _options.IsSupported,
            Run = (_, _) => CreateFromFormAsync()
        };
        _table = new TableTab(LoadAsync, Columns, "SnapshotsTab_Hint",
        [
            ..(mobile ? [createAction] : Array.Empty<TableAction>()),
            new TableAction
            {
                LabelKey = "SnapshotDialog_EditNote", IconKey = "IconPencil", NeedsSelection = true,
                Run = EditNoteAsync
            },
            new TableAction
            {
                LabelKey = "Snapshot_Rollback", IconKey = "IconUndo", NeedsSelection = true,
                Run = RollbackAsync
            },
            new TableAction
            {
                LabelKey = "Bk_CloneFromHere", IconKey = "IconCopy", NeedsSelection = true,
                Run = async (row, _) =>
                {
                    await AppServices.Navigator.PushViewAsync(Loc.T("CloneWindow_01"), new CloneWindow(_api, _guest, row!["name"]));
                    return null;
                }
            },
            new TableAction
            {
                LabelKey = "Common_Delete", IconKey = "IconTrash", NeedsSelection = true,
                Confirm = row => Loc.T("Snapshot_DeleteText", row!["_name"]),
                Run = async (row, _) => await WaitAsync(
                    await _api.DeleteSnapshotAsync(_guest.Node, _guest.Kind, _guest.VmId, row!["_name"]),
                    Loc.T("Snapshot_Deleting", row["_name"]))
            }
        ], refreshEvery: GuestNavigator.RefreshEvery)
        {
            Banner = () => Task.FromResult(_options.IsSupported ? null : new TableBanner(Loc.T("Gs_NoSnapshot")))
        };

        _create = ActionBar.IconButton(Loc.T("SnapshotDialog_08"), "IconCamera", this);
        _create.Classes.Add("accent");
        _create.Click += async (_, _) => await CreateFromCardAsync();

        // RAM 상태 저장은 VM 만(컨테이너 스냅숏에는 없다). VM 도 꺼져 있으면 저장할 메모리가 없다 — 켜져 있을 때만 고른다
        _includeRam.IsVisible = _guest.Kind == ResourceKind.Qemu;
        _includeRam.IsEnabled = false;
        _includeRam.IsCheckedChanged += (_, _) => ShowNote();
        AttachedToVisualTree += async (_, _) =>
        {
            FillName();
            await LoadOptionsAsync();
        };

        var form = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Loc.T("SnapshotDialog_06"), Classes = { "section" } },
                new TextBlock { Text = Loc.T("MainWindow_40"), Classes = { "label" } },
                _newName,
                new TextBlock { Text = Loc.T("FirewallWindow_13"), Classes = { "label" } },
                _newDescription,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 0),
                    Children = { _includeRam, _create }
                },
                _note
            }
        };

        var card = new Border { Classes = { "card" }, Margin = new Thickness(12, 0, 12, 0), Child = form, IsVisible = !mobile };
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
        Grid.SetRow(_table, 0);
        Grid.SetRow(card, 1);
        Grid.SetRow(_status, 2);
        grid.Children.Add(_table);
        grid.Children.Add(card);
        grid.Children.Add(_status);
        Content = grid;
    }

    /// <summary>다른 곳에서 건 스냅숏·전원 작업이 끝나면 바로 맞춘다.</summary>
    public void OnTaskChanged(PveTask task)
    {
        if (task.IsRunning) return;

        _ = _table.RefreshAsync();
        _ = LoadOptionsAsync();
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

    /// <summary>직접 고친 이름은 두고, 아니면 지금 시각으로 채운다.</summary>
    private void FillName()
    {
        if (_newName.Text is { Length: > 0 } name && name != _suggested) return;

        _newName.Text = _suggested = SuggestName();
    }

    private async Task LoadOptionsAsync()
    {
        var before = _options;
        _options = await SnapshotOptions.LoadAsync(_api, _guest);
        _create.IsEnabled = _options.IsSupported;
        _includeRam.IsEnabled = _options.CanIncludeRam;
        if (_options.CanIncludeRam != before.CanIncludeRam) _includeRam.IsChecked = _options.CanIncludeRam;
        ToolTip.SetTip(_includeRam, _options.CanIncludeRam ? null : Loc.T("Snapshot_RamNeedsRunning"));
        ShowNote();
        if (_options.IsSupported != before.IsSupported) await _table.RefreshAsync();
    }

    /// <summary>메모리를 담으면 얼마나 커지는지, 빼면 무엇을 잃을 수 있는지. 확인란이 움직이지 않게 줄은 늘 남긴다.</summary>
    private void ShowNote()
    {
        var withRam = _includeRam.IsChecked == true;
        _note.IsVisible = _options.CanIncludeRam;
        _note.Text = withRam ? _options.RamHint
            : _options.NeedsRam ? $"{Loc.T("Gs_SnapshotFiles")}. {Loc.T("Gs_SnapshotFilesHint")}" : string.Empty;
        _note.Foreground = HardwareInput.Brush(withRam ? "SubtleTextBrush" : "BrushWarn");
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
            var values = await FormDialog.SubmitAsync(Loc.T("Snapshot_RollbackTitle"),
            [
                new FormField { Key = "warning", LabelKey = "Guest2_RollbackWarning", Kind = FormFieldKind.Section, Hint = warning },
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

    /// <summary>작업이 끝날 때까지 기다린 뒤 결과 문구를 돌려준다(실패도 문구로 — 화면 상태 줄에 보인다).</summary>
    private async Task<string?> WaitAsync(string upid, string label)
    {
        _status.Text = Loc.T("SnapshotDialog_Running", label);
        try
        {
            var task = await _api.WaitTaskAsync(upid);
            return task.IsOk ? Loc.T("SnapshotDialog_Done", label) : Loc.T("SnapshotDialog_Failed", label, task.Status);
        }
        finally
        {
            _status.Text = string.Empty;
        }
    }

    /// <summary>휴대폰: 이름·설명·RAM 을 입력 창으로 받아 만든다.</summary>
    private async Task<string?> CreateFromFormAsync()
    {
        await LoadOptionsAsync();
        var upid = string.Empty;
        var values = await FormDialog.SubmitAsync(Loc.T("SnapshotDialog_06"), _options.Fields(SuggestName()),
            async v => upid = await CreateAsync(v["name"], v["description"], v.GetValueOrDefault("ram") == "1"));
        return values is null ? null : await WaitAsync(upid, Loc.T("Snapshot_Creating", values["name"]));
    }

    /// <summary>PC: 아래의 새 스냅숏 칸으로 만든다.</summary>
    private async Task CreateFromCardAsync()
    {
        var name = _newName.Text?.Trim() ?? string.Empty;
        if (!GuestInputChecks.IsSnapshotName(name))
        {
            await Ask.InfoAsync(Loc.T("Snapshot_NameInvalid"), Loc.T("ProfileDialog_M08"));
            return;
        }

        _create.IsEnabled = false;
        var label = Loc.T("Snapshot_Creating", name);
        try
        {
            using var flow = WriteConfirmation.Begin(label);
            _status.Text = await WaitAsync(
                await CreateAsync(name, _newDescription.Text?.Trim() ?? string.Empty, _includeRam.IsChecked == true), label);
            await _table.ReloadAsync();
            _newName.Text = _newDescription.Text = string.Empty;
            FillName();
            _includeRam.IsChecked = _options.CanIncludeRam;
        }
        catch (WriteCancelledException)
        {
        }
        catch (Exception ex)
        {
            _status.Text = Loc.T("SnapshotDialog_Failed", label, ex.Message);
        }
        finally
        {
            _create.IsEnabled = _options.IsSupported;
        }
    }

    private Task<string> CreateAsync(string name, string description, bool includeRam)
    {
        return _api.CreateSnapshotAsync(_guest.Node, _guest.Kind, _guest.VmId, name,
            description.Length == 0 ? null : description, includeRam);
    }
}
