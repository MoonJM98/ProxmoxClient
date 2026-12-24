using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest.Hardware;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest;

/// <summary>
///     게스트 복제 화면. 연결 복제는 템플릿에서만 되므로 템플릿이 아니면 방식 줄을 숨기고 전체 복제만 한다.
///     서버 쓰기는 쓰기 확인 흐름(<see cref="WriteConfirmation" />)을 거쳐 작업 이름이 확인 창에 보인다.
/// </summary>
public sealed class CloneWindow : UserControl
{
    private const int MinVmid = 100;

    private readonly ProxmoxApiClient _api;
    private readonly PveResource _guest;
    private readonly TextBox _newId = HardwareInput.Numeric(decimals: false, width: PlatformInfo.IsDesktop ? 140 : 0);
    private readonly TextBox _name = new();
    private readonly RadioButton _full;
    private readonly RadioButton _linked;
    private readonly ComboBox _snapshot = Combo();
    private readonly ComboBox _targetNode = Combo();
    private readonly ComboBox _storage = Combo();
    private readonly ComboBox _pool = Combo();
    private readonly ComboBox _format = Combo();
    private readonly AdvancedToggle _advanced = new();
    private readonly Control _rowMode;
    private readonly Control _rowSnapshot;
    private readonly Control _rowTarget;
    private readonly Control _rowPool;
    private readonly Control _rowFormat;
    private readonly StackPanel _form;
    private readonly Button _clone = new() { Content = Loc.T("CloneWindow_11") };
    private readonly Button _cancel = new() { Content = Loc.T("AppSettingsWindow_13") };
    private readonly GuestTaskRow _task;
    private readonly TextBlock _status = new() { Classes = { "DialogStatus" } };
    private bool _done;
    private IReadOnlyList<(string Value, string Label)> _online = [];
    private IReadOnlyList<StorageInfo> _storages = [];

    /// <param name="from">스냅숏 목록에서 열었으면 그 스냅숏.</param>
    public CloneWindow(ProxmoxApiClient api, PveResource guest, string? from = null)
    {
        _api = api;
        _guest = guest;

        var group = "clone-mode-" + Guid.NewGuid().ToString("N");
        // 템플릿은 연결 복제가 기본이다
        _full = new RadioButton { Content = Loc.T("CloneWindow_06"), GroupName = group, IsChecked = !guest.IsTemplate };
        _linked = new RadioButton { Content = Loc.T("CloneWindow_07"), GroupName = group, IsChecked = guest.IsTemplate };
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { _full, _linked } };

        _rowMode = HardwareInput.Form(Loc.T("BackupWindow_05"), modes, Loc.T("CloneWindow_05"));
        _rowMode.IsVisible = guest.IsTemplate;
        var stopFirst = guest is { Kind: ResourceKind.Lxc, IsPoweredOn: true };
        _rowSnapshot = HardwareInput.Form(Loc.T("Bk_CloneFrom"), _snapshot, stopFirst ? Loc.T("Bk_CloneRunningCt") : null);
        _rowSnapshot.IsVisible = stopFirst || from is not null;
        // 목록이 늦거나 오지 않아도 고른 시점으로 — 모르는 채 지금 상태를 복제하지 않게
        if (from is not null) Fill(_snapshot, Loc.T("Bk_CloneNow"), [(from, from)], from);
        _rowTarget = HardwareInput.Form(Loc.T("CloneWindow_08"), _targetNode);
        _rowPool = HardwareInput.Form(Loc.T("Table_Pool"), _pool);
        _rowFormat = HardwareInput.Form(Loc.T("HwEd_Format"), _format);

        _clone.Click += async (_, _) => await (_done ? AppServices.Navigator.PopAsync() : CloneAsync());
        _cancel.Click += async (_, _) => await AppServices.Navigator.PopAsync();
        _task = new GuestTaskRow(api);

        var header = new TextBlock
        {
            Text = $"{guest.Kind.Label()} {guest.VmId} - {guest.Name}", [!TextBlock.FontSizeProperty] = TextScale.Font(15),
            FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
        };
        _form = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                header,
                HardwareInput.Form(Loc.T("CloneWindow_03"), _newId),
                HardwareInput.Form(Loc.T("MainWindow_40"), _name, Loc.T("CloneWindow_04")),
                _rowMode,
                _rowSnapshot,
                _rowTarget,
                HardwareInput.Form(Loc.T("CloneWindow_09"), _storage, guest.IsTemplate ? Loc.T("CloneWindow_10") : null),
                _advanced,
                _rowPool,
                _rowFormat
            }
        };

        var footer = new DialogFooter { Primary = _clone, Cancel = _cancel, Status = _status };
        DockPanel.SetDock(footer, Dock.Bottom);
        var body = new StackPanel { Classes = { "body" }, Margin = PageMargin.All, Spacing = 16, Children = { _form, _task } };
        Content = new DockPanel { Children = { footer, new ScrollViewer { Content = new LeftColumn(body) } } };

        _full.IsCheckedChanged += (_, _) =>
        {
            UpdateRows();
            _ = ShowTargetsAsync();
        };
        _snapshot.SelectionChanged += (_, _) => _ = ShowTargetsAsync();
        _targetNode.SelectionChanged += (_, _) => _ = ShowStoragesAsync();
        _storage.SelectionChanged += (_, _) => UpdateRows();
        _advanced.IsCheckedChanged += (_, _) => UpdateRows();
        UpdateRows();
        AttachedToVisualTree += async (_, _) => await LoadChoicesOnceAsync();
    }

    private bool IsFull => _full.IsChecked == true;

    private bool _loaded;

    /// <summary>고를 것들과 다음 빈 VMID — 하나를 읽지 못해도 나머지는 고를 수 있게 따로 읽는다.</summary>
    private async Task LoadChoicesOnceAsync()
    {
        if (_loaded) return;

        _loaded = true;
        await Task.WhenAll(new[] { SuggestIdAsync, LoadPointsAsync, LoadPoolsAsync }.Select(async load =>
        {
            try
            {
                await load();
            }
            catch (Exception ex)
            {
                _status.Show(ex.Message, StatusLevel.Error);
            }
        }));
    }

    private async Task SuggestIdAsync()
    {
        var next = await _api.GetNextVmIdAsync();
        if (string.IsNullOrEmpty(_newId.Text)) _newId.Text = $"{next}"; // 기다리는 사이 적은 번호는 그대로 둔다
    }

    /// <summary>복제할 시점과 노드.</summary>
    private async Task LoadPointsAsync()
    {
        var snapshots = _guest.IsTemplate
            ? Task.FromResult<IReadOnlyList<PveSnapshot>>([])
            : _api.GetSnapshotsAsync(_guest.Node, _guest.Kind, _guest.VmId);
        var nodes = _api.GetNodesAsync();
        await Task.WhenAll(snapshots, nodes);

        _online = PlaceChoices.OnlineNodes(await nodes, except: _guest.Node);
        var points = (await snapshots).Where(s => s.Name != "current").OrderByDescending(s => s.SnapTimeUtc)
            .Select(s => (s.Name, Label: s.SnapTimeUtc is { } time ? $"{s.Name} · {TimeFormatter.Minutes(time)}" : s.Name)).ToList();
        // 고른 스냅숏이 그사이 지워졌어도 남긴다 — 보내면 서버가 없다고 알린다
        if (Value(_snapshot) is { Length: > 0 } picked && !points.Exists(p => p.Name == picked)) points.Insert(0, (picked, picked));
        _rowSnapshot.IsVisible |= points.Count > 0;
        // 시점이 정해지면 노드가, 노드가 정해지면 저장소가 이어서 채워진다
        Fill(_snapshot, Loc.T("Bk_CloneNow"), points);
    }

    private async Task LoadPoolsAsync()
    {
        Fill(_pool, Loc.T("Common_None"), (await _api.Pools.ListAsync()).Select(pool => (pool["poolid"], pool["poolid"])));
        UpdateRows();
    }

    /// <summary>켜진 노드 가운데 서버가 이 복제를 받을 수 있다고 한 곳만 — 방식과 시점에 따라 다르다.</summary>
    private async Task ShowTargetsAsync()
    {
        var asked = (IsFull, Value(_snapshot));
        var targets = _online;
        try
        {
            var support = await _api.Guests.CloneSupportAsync(_guest, IsFull, Value(_snapshot));
            if (support.TryGetValue("nodes", out var nodes)) targets = _online.Where(node => nodes.Split(", ").Contains(node.Value)).ToList();
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            PresentationLog.Warn($"[복제] 복제할 수 있는 노드 조회 실패: {ex.Message}"); // 켜진 노드를 모두 보인다 — 복제할 때 서버가 다시 본다
        }

        if (asked != (IsFull, Value(_snapshot))) return; // 기다리는 사이 다시 골랐다

        Fill(_targetNode, Loc.T("CloneWindow_M01", _guest.Node), targets);
        var localDisks = _guest.Kind == ResourceKind.Qemu && _online.Count > 0 && targets.Count == 0;
        HardwareInput.SetHint(_rowTarget, localDisks ? Loc.T("Bk_CloneLocalDisks") : null);
    }

    /// <summary>고른 노드로 복제할 때 쓸 수 있는 저장소 — 다른 노드로는 두 노드가 함께 쓰는 것만.</summary>
    private async Task ShowStoragesAsync()
    {
        if (_targetNode.SelectedItem is null) return; // 목록을 바꾸는 중

        var target = Value(_targetNode);
        IReadOnlyList<StorageInfo> storages = [];
        try
        {
            storages = await StorageInfo.LoadAsync(_api, _guest.Node, _guest.Kind == ResourceKind.Qemu ? "images" : "rootdir",
                target: target.Length > 0 ? target : null);
        }
        catch (Exception ex)
        {
            _status.Show(ex.Message, StatusLevel.Error);
        }

        if (target != Value(_targetNode)) return;

        _storages = storages;
        Fill(_storage, Loc.T("CloneWindow_M02"), PlaceChoices.ForNewVolume(_storages));
    }

    /// <summary>저장소는 전체 복제에서, 형식은 여러 형식을 담는 저장소로 복제할 때만 고른다.</summary>
    private void UpdateRows()
    {
        _storage.IsEnabled = IsFull;
        var formats = IsFull && _storages.FirstOrDefault(s => s.Id == Value(_storage)) is { Formats.Count: > 1 } picked ? picked.FormatChoices() : [];
        Fill(_format, Loc.T("CloneWindow_M02"), formats);
        _format.IsEnabled = formats.Count > 0;

        var (hasPools, isVm) = (_pool.ItemCount > 1, _guest.Kind == ResourceKind.Qemu);
        _advanced.IsVisible = hasPools || isVm;
        _rowPool.IsVisible = hasPools && _advanced.IsChecked == true;
        _rowFormat.IsVisible = isVm && _advanced.IsChecked == true;
    }

    private async Task CloneAsync()
    {
        if (!int.TryParse(_newId.Text, out var newId) || newId < MinVmid)
        {
            _status.Show(Loc.T("CloneWindow_M03", MinVmid), StatusLevel.Error);
            return;
        }

        if (WizardChecks.Name(_name.Text ?? string.Empty) is { } badName)
        {
            _status.Show(badName, StatusLevel.Error);
            return;
        }

        _clone.IsEnabled = _form.IsEnabled = false;
        _status.Show(Loc.T("CloneWindow_M05"));
        try
        {
            if (await NewGuestId.ProblemAsync(_api, newId) is { } used)
            {
                _status.Show(used, StatusLevel.Error);
                return;
            }

            List<string> chosen = [$"{Loc.T("CloneWindow_03")}: {newId}"];
            if (_rowSnapshot.IsVisible) chosen.Add($"{Loc.T("Bk_CloneFrom")}: {_snapshot.SelectedItem ?? Loc.T("Bk_CloneNow")}");
            using var flow = WriteConfirmation.Begin(Loc.T("CloneWindow_11"), changes: _ => chosen);
            var upid = await _api.CloneGuestAsync(_guest.Node, _guest.Kind, _guest.VmId, newId, _name.Text?.Trim(), IsFull,
                Value(_targetNode), IsFull ? Value(_storage) : null, Value(_snapshot), Value(_pool), Value(_format));
            var task = ProxmoxApiClient.ParseUpid(upid);
            task.Status = "running";
            _task.Show(task);
            _cancel.Content = Loc.T("Common_Close");
            _status.Show(Loc.T("Guest2_CloneRunning", newId));

            task = await AppUi.Current.WaitTaskAsync(_api, upid);
            _task.Show(task);
            _done = task.Succeeded;
            _status.Show(_done ? FormHelpers.DoneText(task, Loc.T("Guest2_Cloned", newId)) : string.Empty, StatusNames.TaskLevel(task.Status));
        }
        catch (WriteCancelledException)
        {
            _status.Show(string.Empty);
        }
        catch (Exception ex)
        {
            _status.Show(Loc.T("CloneWindow_M07", ex.Message), StatusLevel.Error);
        }
        finally
        {
            _clone.IsEnabled = true;
            _form.IsEnabled = !_done; // 실패하면 고쳐서 다시 할 수 있다
            if (_done)
            {
                _clone.Content = Loc.T("Common_Close"); // 남은 일은 닫는 것뿐이다
                _cancel.IsVisible = false;
            }
        }
    }

    private static ComboBox Combo() => new() { HorizontalAlignment = HorizontalAlignment.Stretch };

    private static string Value(ComboBox box) => (box.SelectedItem as Choice)?.Value ?? string.Empty;

    /// <summary>맨 위에 기본(빈 값)을 두고 채운다. 고르고 있던 것이 목록에 있으면 그대로 둔다.</summary>
    private static void Fill(ComboBox box, string defaultLabel, IEnumerable<(string Value, string Label)> choices, string? pick = null)
    {
        var value = pick ?? Value(box);
        var items = choices.Select(c => new Choice(c.Value, c.Label)).Prepend(new Choice("", defaultLabel)).ToList();
        box.ItemsSource = items;
        box.SelectedIndex = Math.Max(0, items.FindIndex(item => item.Value == value));
    }

    /// <summary>콤보 칸 한 줄 — 값(빈 문자열 = 기본)과 보이는 글.</summary>
    private sealed record Choice(string Value, string Label)
    {
        public override string ToString() => Label;
    }
}
