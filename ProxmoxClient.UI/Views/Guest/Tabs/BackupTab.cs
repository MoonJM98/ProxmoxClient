using System.Diagnostics;
using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Versioning;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>
///     게스트 백업 탭 — 웹 UI 백업 창처럼 저장소·모드·압축·알림·보호·정리·메모를 고르고 백업 작업을 시작한다.
///     알림(8.1)·보호·메모(7.1)·변경 감지(8.3)는 서버가 모르는 버전이면 칸을 숨기고 보내지 않는다.
/// </summary>
public sealed class BackupTab : UserControl
{
    private readonly ProxmoxApiClient _api;
    private readonly PveResource _guest;
    private readonly Action? _close;
    private readonly ComboBox _storage = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _mode = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _compress = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _detection = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _notify = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _mailto = new();
    private readonly CheckBox _protected = new() { Content = Loc.T("DcBackup_Protected") };
    private readonly CheckBox _prune = new() { Content = Loc.T("Bk_Prune") };
    private readonly TextBlock _pruneHint = Hint();
    private readonly NoticeBar _limit = new();
    private readonly TextBox _notes = new()
    {
        Text = "{{guestname}}", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64,
        VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly StackPanel _rowDetection;
    private readonly StackPanel _rowNotify;
    private readonly StackPanel _rowMailto;
    private readonly StackPanel _rowProtected;
    private readonly StackPanel _rowPrune;
    private readonly StackPanel _rowNotes;
    private readonly Button _start;
    private readonly TextBlock _status = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap };
    private List<PveStorage> _storages = [];
    private RetentionRules _rules = RetentionRules.Parse(null);
    private int _unprotected;
    private string _pickedCompress = "zstd"; // 웹 UI 기본값
    private bool _busy;
    private bool _loaded;

    /// <summary>사용자가 저장소·모드·압축을 직접 골랐는지 — 그 뒤 도착한 기본값으로 덮지 않는다.</summary>
    private bool _userPicked;

    /// <param name="close">따로 연 창이면 닫는 방법 — 백업이 시작되면 부른다. 무엇을 백업할지 보고 누르는 창이라 다시 묻지 않는다.</param>
    public BackupTab(ProxmoxApiClient api, PveResource guest, Action? close = null)
    {
        _api = api;
        _guest = guest;
        _close = close;

        ComboChoices.Fill(_mode,
            [("snapshot", "BackupWindow_06"), ("suspend", "BackupWindow_07"), ("stop", "BackupWindow_08")]);
        ComboChoices.Fill(_compress,
        [
            ("0", "BackupWindow_10"), ("zstd", "BackupTab_CompressZstd"), ("lzo", "BackupTab_CompressLzo"),
            ("gzip", "BackupTab_CompressGzip")
        ]);
        ComboChoices.Fill(_detection, [("", "StorageField_Default"), ("data", "data"), ("metadata", "metadata")]);
        _mode.SelectedIndex = _detection.SelectedIndex = 0;

        foreach (var box in new[] { _storage, _mode, _compress })
            box.DropDownOpened += (_, _) => _userPicked = true;
        _storage.SelectionChanged += (_, _) =>
        {
            _prune.IsChecked = false; // 저장소마다 규칙이 다르다
            _rules = RetentionRules.Parse(null);
            ShowRetention();
            ShowCompression();
            _ = ReadRetentionAsync();
        };
        _compress.SelectionChanged += (_, _) =>
        {
            if (_compress.IsEnabled) _pickedCompress = ComboChoices.Selected(_compress);
        };
        _prune.IsCheckedChanged += (_, _) => ShowRetention();
        _protected.IsCheckedChanged += (_, _) => ShowRetention();

        _rowDetection = GuestFormRow.Create("DcBackup_PbsDetection", _detection, "Bk_PbsDetectionHint");
        _rowNotify = GuestFormRow.Create("DcBackup_NotifyMode", _notify);
        _rowMailto = GuestFormRow.Create("DcNotify_MailTo", _mailto, "Bk_MailtoHint");
        _rowMailto.IsVisible = false;
        _notify.SelectionChanged += (_, _) => _rowMailto.IsVisible = _rowNotify.IsVisible && ComboChoices.Selected(_notify) == "legacy-sendmail";
        _rowProtected = new StackPanel { Children = { _protected, Hint(Loc.T("BackupTab_ProtectedHint")) } };
        _rowPrune = new StackPanel { IsVisible = false, Children = { _prune, _pruneHint } };
        _rowNotes = GuestFormRow.Create("DcBackup_NotesTemplate", _notes, "BackupTab_NotesHint");
        ShowCompression();

        _start = ActionBar.IconButton(Loc.T("BackupWindow_12"), "IconArchive", this);
        _start.Classes.Add("accent");
        _start.Click += async (_, _) => await BackupAsync();

        var form = new StackPanel
        {
            Classes = { "body" },
            Margin = new Thickness(16), Spacing = 12,
            Children =
            {
                GuestFormRow.Create("BackupWindow_03", _storage, "BackupWindow_04"),
                GuestFormRow.Create("BackupWindow_05", _mode),
                GuestFormRow.Create("BackupWindow_09", _compress),
                _rowDetection,
                _rowNotify,
                _rowMailto,
                _rowProtected,
                _rowPrune,
                _limit,
                _rowNotes
            }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _start } };
        if (close is not null && PlatformInfo.IsDesktop)
        {
            var cancel = new Button { Content = Loc.T("Common_Cancel"), MinWidth = 88 };
            cancel.Click += (_, _) => close();
            buttons.Children.Insert(0, cancel);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            cancel.MinHeight = _start.MinHeight = 40; // 다른 입력 창의 단추와 같게
        }

        _status.Bind(IsVisibleProperty, _status.GetObservable(TextBlock.TextProperty, text => !string.IsNullOrEmpty(text)));

        var bottom = new Border
        {
            Classes = { "DialogFooter" }, Padding = new Thickness(16, 10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = Loc.T("BackupWindow_11"), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap },
                    buttons,
                    _status
                }
            }
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroll = new ScrollViewer { Content = new LeftColumn(form, 540) };
        Grid.SetRow(scroll, 0);
        Grid.SetRow(bottom, 1);
        grid.Children.Add(scroll);
        grid.Children.Add(bottom);
        Content = grid;

        AttachedToVisualTree += async (_, _) =>
        {
            if (_loaded) return; // 탭을 다시 보일 때마다 저장소·선택을 되돌리지 않는다

            _loaded = true;
            if (_close is not null && !PlatformInfo.IsTouch) Dispatcher.UIThread.Post(() => _storage.Focus()); // 맨 위 칸부터
            await ShowSupportedOptionsAsync();
            await LoadStoragesAsync();
        };
    }

    /// <summary>서버가 모르는 칸은 숨긴다 — 버전을 못 읽으면 모두 보인다(서버가 거절하면 오류로 알린다).</summary>
    private async Task ShowSupportedOptionsAsync()
    {
        try
        {
            await _api.GetServerVersionAsync();
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            Debug.WriteLine($"[백업] 서버 버전 읽기 실패: {ex.Message}");
        }

        _rowNotes.IsVisible = _rowProtected.IsVisible = Supports("7.1");
        _rowNotify.IsVisible = Supports("8.1");
        ComboChoices.Fill(_notify,
        [
            ("", "DcBackup_NotifyAuto"), ("notification-system", "DcBackup_NotifySystem"), ("legacy-sendmail", "DcBackup_NotifyEmail"),
            ..Supports("9.3") ? new[] { ("none", "Bk_NotifyNone") } : []
        ]);
        _notify.SelectedIndex = 0;
    }

    private bool Supports(string version) => _api.Supports(PveApiVersion.Parse(version));

    /// <summary>백업 서버(PBS)는 늘 ZSTD 로 압축하고, CT 는 바뀐 파일을 찾는 방식을 고를 수 있다. 다른 저장소로 바꾸면 고른 압축으로 돌아온다.</summary>
    private void ShowCompression()
    {
        var isPbs = Storage?.PluginType == "pbs";
        _compress.IsEnabled = !isPbs;
        ComboChoices.Select(_compress, isPbs ? "zstd" : _pickedCompress);
        _rowDetection.IsVisible = isPbs && _guest.Kind == ResourceKind.Lxc && Supports("8.3");
    }

    /// <summary>이 게스트의 노드에서 쓸 수 있는 백업 저장소만 고른다.</summary>
    private async Task LoadStoragesAsync()
    {
        try
        {
            _storages = (await _api.GetClusterStoragesAsync())
                .Where(s => s.Node == _guest.Node && s.IsActive && s.Content.Split(',').Contains("backup")).ToList();
            _storage.ItemsSource = _storages.Select(StorageText.WithFree).ToList();
            if (_storages.Count > 0)
            {
                _storage.SelectedIndex = 0;
                await ApplyDefaultsAsync();
            }
            else
            {
                _status.Show(Loc.T("BackupWindow_M01"), StatusLevel.Warning);
                _start.IsEnabled = false;
            }
        }
        catch (Exception ex)
        {
            _status.Show(Loc.T("BackupWindow_M04", ex.Message), StatusLevel.Error);
        }
    }

    /// <summary>노드 백업 기본값(/etc/vzdump.conf)의 저장소·모드·압축을 미리 골라 둔다 — 못 읽으면 지금 선택 그대로.</summary>
    private async Task ApplyDefaultsAsync()
    {
        try
        {
            var defaults = await _api.Nodes.VzdumpDefaultsAsync(_guest.Node);
            if (_userPicked) return;

            if (defaults.TryGetValue("storage", out var storage))
            {
                var index = _storages.FindIndex(s => s.Storage == storage);
                if (index >= 0) _storage.SelectedIndex = index;
            }

            if (defaults.TryGetValue("mode", out var mode)) ComboChoices.Select(_mode, mode);
            // 서버는 설정하지 않은 압축도 스키마 기본값 "0"(없음)으로 돌려주므로, 그때는 웹 UI 처럼 ZSTD 를 둔다
            if (defaults.TryGetValue("compress", out var compress) && compress is not ("0" or ""))
                _pickedCompress = compress == "1" ? "lzo" : compress;
            ShowCompression();
            if (defaults.TryGetValue("notification-mode", out var notify))
                ComboChoices.Select(_notify, notify == "auto" ? string.Empty : notify);
            _mailto.Text = Value(defaults, "mailto");
            if (defaults.TryGetValue("protected", out var isProtected))
                _protected.IsChecked = isProtected is "1" or "true";
            if (defaults.TryGetValue("notes-template", out var notes) && notes.Length > 0)
                _notes.Text = notes.Replace("\\n", "\n", StringComparison.Ordinal)
                    .Replace("\\\\", "\\", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            Debug.WriteLine($"[백업] {_guest.Node} 백업 기본값 읽기 실패: {ex.Message}");
        }
    }

    private PveStorage? Storage => _storages.ElementAtOrDefault(_storage.SelectedIndex);

    /// <summary>고른 저장소의 보관 규칙과 이 게스트의 백업 수 — 규칙을 못 읽으면 칸이 없고, 정리하지 않는다.</summary>
    private async Task ReadRetentionAsync()
    {
        if (Storage is not { } storage) return;

        try
        {
            var defaults = await _api.Nodes.VzdumpDefaultsAsync(_guest.Node, storage.Storage);
            if (storage != Storage) return; // 그사이 다른 저장소를 골랐다

            _rules = RetentionRules.Parse(Value(defaults, "prune-backups"));
            _unprotected = 0;
            ShowRetention();
            if (_rules.Limit == 0) return;

            var backups = await _api.Storage.ContentAsync(_guest.Node, storage.Storage, "backup", _guest.VmId);
            if (storage != Storage) return;

            _unprotected = backups.Count(b => BackupList.IsOf(_guest, b) && Value(b, "protected") is not ("1" or "true"));
            ShowRetention();
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            Debug.WriteLine($"[백업] {storage.Storage} 보관 규칙 읽기 실패: {ex.Message}");
        }
    }

    private void ShowRetention()
    {
        _rowPrune.IsVisible = _rules.Limit > 0;
        _pruneHint.Text = Loc.T("Bk_PruneHint", RulesText);
        // 서버는 정리하지 않는데 한도까지 찼으면 백업을 거절한다(보호할 백업은 세지 않는다)
        var full = _rules.Limit > 0 && _unprotected >= _rules.Limit && _prune.IsChecked != true && _protected.IsChecked != true;
        _limit.Text = full ? Loc.T("Bk_BackupLimit", _rules.Limit) : null;
    }

    /// <summary>"최근 보관 3 · 주별 보관 2"</summary>
    private string RulesText => string.Join(" · ", _rules.Items.Select(r => $"{Loc.T("StorageField_" + r.Key.Replace('-', '_'))} {r.Count}"));

    private async Task BackupAsync()
    {
        if (_busy) return;

        if (Storage is not { } storage)
        {
            _status.Show(Loc.T("BackupWindow_M01"), StatusLevel.Warning);
            return;
        }

        var mode = ComboChoices.Selected(_mode);
        var compress = ComboChoices.Selected(_compress);

        _busy = true;
        _start.IsEnabled = false;
        _status.Show(Loc.T("BackupWindow_M02"));
        try
        {
            string upid;
            // 따로 연 창은 다시 묻지 않지만, 옛 백업을 지울 때는 무엇이 지워지는지 알린다
            using (WriteConfirmation.Begin(Loc.T("BackupWindow_12"), confirmed: _close is not null && !Prunes,
                       changes: _ => Prunes ? [Loc.T("Bk_PruneConfirm", RulesText)] : []))
                upid = await _api.BackupGuestAsync(_guest.Node, _guest.Kind, _guest.VmId, storage.Storage, mode, compress,
                    ExtraOptions());
            if (_close is not null)
            {
                if (this.IsAttachedToVisualTree()) _close(); // 보내는 사이 뒤로 갔으면 닫을 것이 없다
                return;
            }

            _status.Show(Loc.T("Guest2_BackupRunning"));
            var task = await AppUi.Current.WaitTaskAsync(_api, upid);
            _status.Show(task.IsOk ? Loc.T("Guest2_BackupDone") : Loc.T("Guest2_BackupFailed", task.Status), StatusNames.TaskLevel(task.Status));
            await ReadRetentionAsync(); // 백업이 늘어 한도에 찼을 수 있다
        }
        catch (WriteCancelledException)
        {
            _status.Show(string.Empty);
        }
        catch (Exception ex)
        {
            _status.Show(Loc.T("BackupWindow_M04", ex.Message), StatusLevel.Error);
        }
        finally
        {
            _busy = false;
            _start.IsEnabled = true;
        }
    }

    private bool Prunes => _rowPrune.IsVisible && _prune.IsChecked == true;

    /// <summary>보이는 추가 칸만 보낸다 — 숨긴 칸(서버가 모르는 버전)은 보내지 않는다.</summary>
    private Dictionary<string, string> ExtraOptions()
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_rowDetection.IsVisible) options["pbs-change-detection-mode"] = ComboChoices.Selected(_detection);
        if (_rowNotify.IsVisible) options["notification-mode"] = ComboChoices.Selected(_notify);
        if (_rowMailto.IsVisible) options["mailto"] = _mailto.Text?.Trim() ?? string.Empty;
        if (_rowProtected.IsVisible && _protected.IsChecked == true) options["protected"] = "1";
        if (Prunes) options["remove"] = "1";
        // 서버는 메모 템플릿을 한 줄로 받는다 — 역슬래시·줄바꿈은 두 글자 표기(역슬래시 두 개, 역슬래시+n)로 보낸다
        if (_rowNotes.IsVisible)
            options["notes-template"] = (_notes.Text ?? string.Empty).Trim()
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);
        return options;
    }

    private static TextBlock Hint(string? text = null)
    {
        return new TextBlock { Text = text, Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = TextScale.Font(12) };
    }
}
