using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     서버 로그 하나(시스템·방화벽·Ceph) — 최근 줄을 읽어 맨 아래(최신)부터 보이고, 위로 올리면 더 옛 줄을 잇는다.
///     조건을 바꾸면 처음부터 다시 읽는다.
/// </summary>
public sealed class LogTab : UserControl, IShortcutTarget
{
    /// <summary>같은 줄이 되풀이돼도 자리를 찾게 이만큼 이어진 줄을 견준다.</summary>
    private const int OverlapLines = 5;

    private readonly LogSource _source;
    private readonly AvaloniaList<LogText> _lines = [];
    private readonly TextBlock _status = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly LogView _log;
    private readonly LogConditions? _conditions;
    private readonly PeriodicRefresher? _refresher;
    private LogQuery _query = new(); // 보이는 줄을 읽은 조건 — 옛 줄도 이 기간에서 읽는다(최근 1시간은 읽을 때마다 달라진다)
    private string? _older;
    private string? _newer;
    private bool _stale; // 조건을 바꾼 뒤 아직 읽지 못해 보이는 줄은 앞의 조건 것이다
    private bool _busy;
    private int _reading; // 조건이 바뀌면 앞서 보낸 요청의 답은 버린다

    /// <param name="fileName">저장할 때 권하는 파일 이름.</param>
    /// <param name="refreshEvery">주면 보이는 동안 그 간격으로 새 줄을 이어 붙인다(가볍게 읽을 수 있는 로그만).</param>
    /// <param name="startAtEnd">맨 아래(최신)부터 보인다.</param>
    public LogTab(LogSource source, string hintKey, string fileName, TimeSpan? refreshEvery = null, bool startAtEnd = true)
    {
        _source = source;
        var refresh = ActionBar.IconButton(L.T("MainWindow_03"), "IconRefresh", this, !PlatformInfo.IsDesktop);
        refresh.Click += async (_, _) => await ReloadAsync();
        _log = new LogView(_lines, fileName, hintKey, startAtEnd, refresh);
        _log.NearTop += async () => await ReadOlderAsync();
        var body = new DockPanel { Margin = PageMargin.All };
        if (source.HasPeriod || source.Levels.Count > 0 || source.HasServices)
        {
            _conditions = new LogConditions(source);
            _conditions.Changed += async () => await ReadAsync(restart: true);
            DockPanel.SetDock(_conditions, Dock.Top);
            body.Children.Add(_conditions);
        }

        DockPanel.SetDock(_status, Dock.Bottom);
        body.Children.AddRange([_status, _log]);
        Content = body;
        if (_conditions is not null) LowScreen.Watch(this, low => Lay(body, low));

        if (refreshEvery is { } interval)
            _refresher = new PeriodicRefresher(interval, () => IsLive ? ReloadAsync() : Task.CompletedTask);
        AttachedToVisualTree += async (_, _) =>
        {
            _refresher?.Start();
            if (IsLive || _lines.Count == 0) await ReloadAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher?.Stop();
    }

    /// <summary>글자 줄만 주는 로그.</summary>
    public LogTab(Func<Task<IReadOnlyList<string>>> load, string hintKey, string fileName, bool startAtEnd = true)
        : this(new LogSource { Read = async _ => new LogPage((await load()).Select(line => new LogText(line)).ToList()) }, hintKey, fileName,
            startAtEnd: startAtEnd)
    {
    }

    /// <summary>새 줄을 따라가는지 — 기간을 골랐으면 아니다.</summary>
    private bool IsLive => _conditions is not { HasPeriod: true };

    /// <summary>눕힌 휴대폰에서는 조건과 함께 밀고, 밀어 올리면 로그가 화면을 채운다(키보드가 떠 있어도 찾기 칸은 들어가게).</summary>
    private void Lay(DockPanel body, bool low)
    {
        DockPanel.SetDock(_status, low ? Dock.Top : Dock.Bottom); // 읽지 못한 까닭이 화면 밖으로 밀리지 않게
        if (low)
        {
            Content = null;
            var page = new ScrollViewer { Content = body };
            page.SizeChanged += (_, _) => _log.Height = Math.Max(TextScale.Of(160), page.Bounds.Height - body.Margin.Top - body.Margin.Bottom);
            Content = page;
        }
        else
        {
            ((ScrollViewer)Content!).Content = null;
            _log.Height = double.NaN;
            Content = body;
        }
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

    public Task ReloadAsync()
    {
        return _busy ? Task.CompletedTask : ReadAsync(restart: !IsLive);
    }

    private Task ReadAsync(bool restart)
    {
        if (restart)
        {
            _stale = true;
            _older = _newer = null;
        }

        _query = _conditions?.Query ?? new LogQuery();
        return RunAsync(_query with { After = _newer }, page =>
        {
            if (_stale || page.Restarted) _lines.Clear();
            _stale = false;
            if (_newer is null && _lines.Count > 0) Merge(page.Lines);
            else _lines.AddRange(page.Lines);

            if (_newer is null || page.Restarted) _older = page.Older; // 이어 받은 답이면 앞쪽 자리는 그대로다
            _newer = page.Newer ?? _newer;
            _conditions?.ShowUnits(page.Units);
        });
    }

    private Task ReadOlderAsync()
    {
        if (_busy || _older is null) return Task.CompletedTask;

        return RunAsync(_query with { Before = _older, WithUnits = false }, page =>
        {
            _older = page.Older;
            _log.KeepPlace(() => _lines.InsertRange(0, page.Lines));
        });
    }

    private async Task RunAsync(LogQuery query, Action<LogPage> show)
    {
        var reading = ++_reading;
        _busy = true;
        if (_lines.Count == 0) _log.Notice = L.T("StorageGraph_Loading"); // 변경 기록처럼 몇십 초 걸리는 글도 있다
        try
        {
            var page = await _source.Read(query);
            if (reading != _reading) return;

            show(page);
            _log.Notice = _lines.Count > 0 ? null
                : L.T(_older is not null ? "StorageGraph_Loading" : IsLive ? "Nh_LogEmpty" : "Nh_LogEmptyPeriod");
            _status.Show(L.T("SyslogTab_Loaded", _lines.Count));
            // 맨 아래로 내려가는 것이 끝난 뒤에 본다. 읽지 못했으면 잇지 않는다 — 실패를 쉬지 않고 되풀이한다
            Dispatcher.UIThread.Post(FillView, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            if (reading != _reading) return;

            _log.Notice = null;
            _status.Show(L.T("MainViewModel_M07", ErrorText.Describe(ex)), StatusLevel.Error);
        }
        finally
        {
            if (reading == _reading) _busy = false;
        }
    }

    /// <summary>읽는 동안 맨 위까지 올렸거나 거르고 남은 줄이 적으면 옛 줄을 이어 읽는다 — 화면을 떠났으면 그만둔다.</summary>
    private void FillView()
    {
        if (_log.IsNearTop && TopLevel.GetTopLevel(this) is not null) _ = ReadOlderAsync();
    }

    /// <summary>이미 보이는 줄은 그대로 두고 새 줄만 뒤에 붙인다 — 읽던 자리가 움직이지 않게.</summary>
    private void Merge(IReadOnlyList<LogText> fresh)
    {
        var tail = _lines.TakeLast(OverlapLines).ToList();
        var known = fresh.Count;
        while (known > 0 && !fresh.Take(known).TakeLast(tail.Count).SequenceEqual(tail)) known--;

        if (known == 0) _lines.Clear();
        _lines.AddRange(fresh.Skip(known));
    }
}
