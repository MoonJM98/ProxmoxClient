using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>
///     게스트 요약 탭(PC — 휴대폰은 상세 화면이 요약이다) — 상태·자원 사용량·그래프. 화면이 보이는 동안만 주기적으로 새로 읽는다.
/// </summary>
public sealed class SummaryTab : UserControl
{
    private readonly ProxmoxApiClient _api;
    private readonly PveResource _guest;
    private readonly PermissionsInfo _permissions;
    private readonly PeriodicRefresher _refresher;
    private readonly Ellipse _dot = new() { Classes = { "dot" } };
    private readonly TextBlock _statusName = new() { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _node = ValueText();
    private readonly TextBlock _cores = ValueText();
    private readonly TextBlock _uptime = ValueText();
    private readonly TextBlock _pool = ValueText();
    private readonly TagList _tags = new() { Wraps = true };
    private readonly TextBlock _noTags = new() { Text = "-" };
    private readonly MarkdownView _notes = new();
    private readonly LoadState _config; // 메모와 만든 때·고유 ID
    private readonly TextBlock _backup = ValueText();
    private readonly LoadState _lastBackup;
    private readonly TextBlock _created = ValueText();
    private readonly ContentControl _uid = new();
    private readonly ProgressBar _cpuBar = Meter();
    private readonly ProgressBar _memBar = Meter();
    private readonly ProgressBar _diskBar = Meter();
    private readonly TextBlock _cpuText = SubtleText();
    private readonly TextBlock _memText = SubtleText();
    private readonly TextBlock _diskText = SubtleText();
    /// <summary>상태를 새로 읽지 못한 까닭 — 아래의 값이 옛것임을 알게 맨 위에 둔다.</summary>
    private readonly TextBlock _status = new SelectableTextBlock
        { TextWrapping = TextWrapping.Wrap, IsVisible = false, [KeyboardNavigation.IsTabStopProperty] = false };
    /// <summary>작업 결과 — 주기 조회의 상태(<see cref="_status" />)가 지우지 않게 따로 둔다.</summary>
    private readonly TextBlock _actionStatus = new SelectableTextBlock
        { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, IsVisible = false, [KeyboardNavigation.IsTabStopProperty] = false };
    private readonly OptionsTab? _options;
    private CancellationTokenSource? _lifetime;

    /// <param name="actions">상단 작업 버튼(이전·템플릿 변환·삭제 등 — 권한에 맞게 호출자가 고른다).</param>
    /// <param name="options">태그·메모를 고칠 때 쓰는 게스트 옵션. 고칠 권한이 없으면 null.</param>
    public SummaryTab(ProxmoxApiClient api, PveResource guest, PermissionsInfo permissions, IReadOnlyList<TableAction> actions,
        OptionsTab? options = null)
    {
        _api = api;
        _guest = guest;
        _permissions = permissions;
        _options = options;
        _refresher = new PeriodicRefresher(GuestNavigator.RefreshEvery, () => RefreshAsync());
        _config = new LoadState(LoadConfigAsync);
        _lastBackup = new LoadState(LoadBackupAsync, "Common_Unknown") { Failure = { Margin = new Thickness(0, PlatformInfo.IsTouch ? -12 : 0) } }; // 줄 높이만 글자에 맞춘다

        var stack = new StackPanel { Margin = PageMargin.All, Spacing = 12, Children = { _status } };
        if (actions.Count > 0)
        {
            var actionPanel = new WrapPanel();
            ActionBar.Populate(actionPanel, actions, this, _actionStatus);
            stack.Children.Add(actionPanel);
        }

        _actionStatus.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBlock.TextProperty) return;

            _actionStatus.IsVisible = !string.IsNullOrEmpty(_actionStatus.Text);
            _ = RefreshAsync(now: true); // 이전처럼 노드·상태가 바뀌는 작업이 있다
        };
        stack.Children.Add(_actionStatus);
        stack.Children.Add(SideBySide(IdentityCard(), NotesCard()));
        stack.Children.Add(UsageCard());
        stack.Children.Add(GraphCard());
        Content = new ScrollViewer { Content = stack };

        AttachedToVisualTree += (_, _) => Start();
        DetachedFromVisualTree += (_, _) => Stop();
    }

    /// <summary>관리 창 머리글도 같은 게스트를 새로 읽는다 — 상태가 바뀌면 다음 주기를 기다리지 않고 맞춘다.</summary>
    private void OnGuestChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PveResource.Status)) Apply();
    }

    private static TextBlock ValueText()
    {
        return new TextBlock { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
    }

    private static TextBlock SubtleText()
    {
        return new TextBlock { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
    }

    private static ProgressBar Meter()
    {
        return new ProgressBar { Classes = { "usage" }, Minimum = 0, Maximum = 100 };
    }

    private static TextBlock Section(string labelKey)
    {
        return new TextBlock { Text = Loc.T(labelKey), Classes = { "section" }, Margin = new Thickness(0, 8, 0, 0) };
    }

    /// <summary>라벨 한 줄 — 왼쪽 라벨, 오른쪽 값(값이 길면 줄바꿈).</summary>
    private static void AddInfoRow(Grid grid, int row, string labelKey, Control value)
    {
        var label = new TextBlock { Text = Loc.T(labelKey), Classes = { "subtle" }, Margin = new Thickness(0, 0, 12, 6) };
        value.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(label, row);
        Grid.SetColumn(label, 0);
        Grid.SetRow(value, row);
        Grid.SetColumn(value, 1);
        label[!IsVisibleProperty] = value[!IsVisibleProperty];
        grid.Children.Add(label);
        grid.Children.Add(value);
    }

    private Border IdentityCard()
    {
        var info = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto")
        };
        AddInfoRow(info, 0, "MainWindow_41", _node);
        AddInfoRow(info, 1, "MainWindow_47", _cores);
        AddInfoRow(info, 2, "MainWindow_21", _uptime);
        AddInfoRow(info, 3, "Gs_Ip", new GuestAddressView(_api, _guest, _options));
        AddInfoRow(info, 4, "MainWindow_22", _pool);
        var tags = Editable("tags", "Guest2_TagsEdit", new Panel { Children = { _noTags, _tags } });
        if (PlatformInfo.IsDesktop) tags.HorizontalAlignment = HorizontalAlignment.Left; // 넓은 창에서도 연필이 태그 옆에
        AddInfoRow(info, 5, "MainWindow_23", tags);
        AddInfoRow(info, 6, "Guest2_LastBackupLabel", new Panel { Children = { _backup, _lastBackup.Failure, _lastBackup.Bar } });
        AddInfoRow(info, 7, "Gs_Created", _created);
        AddInfoRow(info, 8, "Gs_Uid", _uid);
        _created.IsVisible = _uid.IsVisible = false;

        var status = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 6),
            Children = { _dot, _statusName }
        };
        return new Border
        {
            Classes = { "card" },
            Child = new StackPanel { Spacing = 8, Children = { Section("MainWindow_42"), status, info } }
        };
    }

    private Border NotesCard()
    {
        return new Border
        {
            Classes = { "card" },
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Editable("description", "Guest2_NotesEdit", Section("NodeTab_Notes")),
                    _config.Failure,
                    new Panel { Children = { new ScrollViewer { MaxHeight = 170, Content = _notes }, _config.Bar } }
                }
            }
        };
    }

    /// <summary>고칠 권한이 있으면 오른쪽에 연필 단추를 둔다 — 편집은 옵션 탭과 같은 창·같은 저장이다.</summary>
    private Control Editable(string key, string labelKey, Control view)
    {
        if (_options is null) return view;

        var row = new DockPanel();
        ActionBar.Populate(row, [new TableAction
        {
            LabelKey = labelKey, IconKey = "IconPencil", IconOnly = true,
            Run = async (_, _) =>
            {
                if (key == "tags") await GuestTags.LoadAsync(_api);
                if (await _options.EditAsync(key) is { } result) AppServices.Dialogs.Toast(result);
                await Task.WhenAll(RefreshAsync(now: true), _config.RefreshAsync());
                return null;
            }
        }], this, _actionStatus);
        var edit = (Button)row.Children[0];
        edit.Classes.Add("icon");
        edit.Margin = new Thickness(0, -10); // 누르는 넓이는 그대로 두고 줄 높이만 글자에 맞춘다
        DockPanel.SetDock(edit, Dock.Right);
        row.Children.Add(view);
        return row;
    }

    /// <summary>넓으면 나란히, 좁으면 위아래로.</summary>
    private static Grid SideBySide(Control first, Control second)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), Children = { first, second } };
        grid.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= 640;
            Grid.SetColumnSpan(first, wide ? 1 : 2);
            Grid.SetColumnSpan(second, wide ? 1 : 2);
            Grid.SetColumn(second, wide ? 1 : 0);
            Grid.SetRow(second, wide ? 0 : 1);
            second.Margin = wide ? new Thickness(12, 0, 0, 0) : new Thickness(0, 12, 0, 0);
        };
        return grid;
    }

    private Border UsageCard()
    {
        return new Border
        {
            Classes = { "card" },
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Section("MainWindow_56"),
                    new StackPanel { Spacing = 3, Children = { new TextBlock { Text = "CPU" }, _cpuBar, _cpuText } },
                    new StackPanel { Spacing = 3, Children = { new TextBlock { Text = Loc.T("MainWindow_19") }, _memBar, _memText } },
                    new StackPanel { Spacing = 3, Children = { new TextBlock { Text = Main.UsageBar.DiskLabel(_guest.Kind) }, _diskBar, _diskText } }
                }
            }
        };
    }

    private Border GraphCard()
    {
        return new Border
        {
            Classes = { "card" },
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    Section("MainWindow_29"),
                    new UsageGraphBox(async (timeframe, cf) =>
                        new UsageHistory(timeframe, await _api.GetGuestRrdDataAsync(_guest.Node, _guest.Kind, _guest.VmId, timeframe, cf)))
                }
            }
        };
    }

    private void Start()
    {
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = new CancellationTokenSource();
        _guest.PropertyChanged += OnGuestChanged;
        Apply();
        _refresher.Start();
        _ = _refresher.RefreshNowAsync();
        _ = _lastBackup.RefreshAsync();
        _ = _config.RefreshAsync();
    }

    /// <summary>화면을 벗어나면 주기 조회를 멈추고 진행 중인 요청을 취소한다.</summary>
    private void Stop()
    {
        _refresher.Stop();
        _guest.PropertyChanged -= OnGuestChanged;
        _lifetime?.Cancel();
    }

    private CancellationToken Token => _lifetime?.Token ?? CancellationToken.None;

    private async Task RefreshAsync(bool now = false)
    {
        try
        {
            var exists = await GuestStatus.RefreshAsync(_api, _guest, now).WaitAsync(Token);
            _status.IsVisible = false;
            // 열 때 읽지 못한 것이 그대로 남지 않게
            if (exists && _config.HasFailed) _ = _config.RefreshAsync();
            if (exists && _lastBackup.HasFailed) _ = _lastBackup.RefreshAsync();
        }
        catch (Exception ex) when (!Token.IsCancellationRequested)
        {
            _status.Show(Loc.T("MainViewModel_M07", ErrorText.Describe(ex)), StatusLevel.Error);
            _status.IsVisible = true;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Apply(); // 게스트에 묻지 못해도 목록의 새 값은 들어와 있다
    }

    private Task LoadConfigAsync() => _notes.LoadAsync(async () =>
    {
        var config = (await _api.GetGuestPendingAsync(_guest.Node, _guest.Kind, _guest.VmId, Token)).Effective;
        var meta = GuestMeta.Of(config);
        _created.Text = meta.Created;
        _created.IsVisible = meta.Created.Length > 0;
        _uid.Content = CopyBox.Inline(meta.Uid, this);
        _uid.IsVisible = meta.Uid.Length > 0;
        return config.GetValueOrDefault("description");
    });

    /// <summary>마지막 백업 — 저장소를 모두 훑으므로 화면을 열 때 한 번만 읽는다. 없거나 오래됐으면 눈에 띄게.</summary>
    private async Task LoadBackupAsync()
    {
        try
        {
            var backups = await BackupList.FindAsync(_api, _guest, _permissions);
            _backup.Text = backups.LastText;
            if (backups.IsStale) _backup.Foreground = Hardware.HardwareInput.Brush("BrushWarn");
            else _backup.ClearValue(TextBlock.ForegroundProperty);
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            PresentationLog.Warn($"[요약] {_guest.VmId} 백업 조회 실패: {ex.Message}");
            _backup.Text = null; // 그 자리에 모른다는 말과 [다시 시도]가 나온다
            throw;
        }
    }

    /// <summary>진행 막대와 글자는 값 두 개(사용량·전체)를 함께 써야 해서 바인딩 대신 코드로 채운다.</summary>
    private void Apply()
    {
        _dot.Fill = Main.MainConv.StatusBrush.Convert(_guest.Status, typeof(IBrush), null, CultureInfo.CurrentCulture) as IBrush;
        _statusName.Text = StatusNames.Guest(_guest.Status, _guest.Lock);
        _node.Text = _guest.Node;
        var known = _guest.CpuCount > 0; // 꺼진 노드의 게스트는 서버가 크기를 알려 주지 않는다
        _cores.Text = known ? _guest.CpuCount.ToString(CultureInfo.InvariantCulture) : "-";
        _uptime.Text = Format.Uptime(_guest.UptimeDisplaySeconds);
        _pool.Text = string.IsNullOrEmpty(_guest.Pool) ? "-" : _guest.Pool;
        _tags.Tags = _guest.Tags;
        _noTags.IsVisible = _guest.Tags.Length == 0;

        _cpuBar.Value = Math.Clamp(_guest.CpuUsagePercent, 0, 100);
        _cpuText.Text = known ? Loc.T("SummaryTab_CpuUsage", _guest.CpuUsagePercent, _guest.CpuCount) : "-";
        SetUsage(_memBar, _memText, _guest.MemBytes, _guest.MaxMemBytes);
        _diskBar.IsVisible = Main.UsageBar.KnowsDisk(_guest.Kind, _guest.IsRunning);
        if (_diskBar.IsVisible) SetUsage(_diskBar, _diskText, _guest.DiskBytes, _guest.MaxDiskBytes);
        else _diskText.Text = SizeText(_guest.MaxDiskBytes);
    }

    private static void SetUsage(ProgressBar bar, TextBlock text, long used, long total)
    {
        bar.Value = total > 0 ? Math.Clamp(used * 100.0 / total, 0, 100) : 0;
        text.Text = total > 0
            ? Loc.T("SummaryTab_Usage", Format.Bytes(used), Format.Bytes(total), bar.Value)
            : "-";
    }

    private static string SizeText(long size) => size > 0 ? Format.Bytes(size) : "-";
}
