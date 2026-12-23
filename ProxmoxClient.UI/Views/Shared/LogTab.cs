using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>서버 로그 하나(시스템·방화벽·Ceph) — 최근 줄을 읽어 맨 아래(최신)부터 보인다.</summary>
public sealed class LogTab : UserControl, IShortcutTarget
{
    /// <summary>같은 줄이 되풀이돼도 자리를 찾게 이만큼 이어진 줄을 견준다.</summary>
    private const int OverlapLines = 5;

    private readonly Func<Task<IReadOnlyList<string>>> _load;
    private readonly ObservableCollection<string> _lines = [];
    private readonly TextBlock _status = new() { Classes = { "DialogStatus" }, Margin = new Thickness(0, 10, 0, 0) };
    private readonly LogView _log;
    private readonly PeriodicRefresher? _refresher;
    private bool _busy;

    /// <param name="fileName">저장할 때 권하는 파일 이름.</param>
    /// <param name="refreshEvery">주면 보이는 동안 그 간격으로 새 줄을 이어 붙인다(가볍게 읽을 수 있는 로그만).</param>
    public LogTab(Func<Task<IReadOnlyList<string>>> load, string hintKey, string fileName,
        TimeSpan? refreshEvery = null)
    {
        _load = load;
        var refresh = ActionBar.IconButton(L.T("MainWindow_03"), "IconRefresh", this, !PlatformInfo.IsDesktop);
        refresh.Click += async (_, _) => await ReloadAsync();
        _log = new LogView(_lines, fileName, hintKey, buttons: refresh);
        DockPanel.SetDock(_status, Dock.Bottom);
        Content = new DockPanel
        {
            Margin = PlatformInfo.IsDesktop ? new Thickness(20, 16) : new Thickness(12),
            Children = { _status, _log }
        };

        if (refreshEvery is { } interval) _refresher = new PeriodicRefresher(interval, ReloadAsync);
        AttachedToVisualTree += async (_, _) =>
        {
            _refresher?.Start();
            await ReloadAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher?.Stop();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled) e.Handled = OnShortcut(e);
    }

    public bool OnShortcut(KeyEventArgs e)
    {
        if (e.Key == Key.F5) _ = ReloadAsync();
        else if (IShortcutTarget.IsFind(e)) _log.FocusFind();
        else return false;

        return true;
    }

    public async Task ReloadAsync()
    {
        if (_busy) return;

        _busy = true;
        try
        {
            Merge(await _load());
            _status.Text = L.T("SyslogTab_Loaded", _lines.Count);
        }
        catch (Exception ex)
        {
            _status.Text = L.T("MainViewModel_M07", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>이미 보이는 줄은 그대로 두고 새 줄만 뒤에 붙인다 — 읽던 자리가 움직이지 않게.</summary>
    private void Merge(IReadOnlyList<string> fresh)
    {
        var tail = _lines.TakeLast(OverlapLines).ToList();
        var known = tail.Count == 0 ? 0 : fresh.Count;
        while (known > 0 && !fresh.Take(known).TakeLast(tail.Count).SequenceEqual(tail)) known--;

        if (known == 0) _lines.Clear();
        foreach (var line in fresh.Skip(known)) _lines.Add(line);
    }
}
