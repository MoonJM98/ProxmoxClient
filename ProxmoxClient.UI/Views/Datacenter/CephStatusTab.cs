using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Datacenter;

/// <summary>
///     Ceph 상태(데이터센터·노드) — 서버의 긴 JSON 대신 경고·서비스·데이터·입출력을 카드로. 경고는 누르면 자세한 내용과
///     할 수 있는 작업(음소거)이 펼쳐진다. 원본은 단추로 본다.
/// </summary>
public sealed class CephStatusTab : UserControl
{
    private readonly CephStatusSpec _spec;
    private readonly PeriodicRefresher _refresher;
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = Conv.ErrorBrush, IsVisible = false };
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TilePanel _cards = new() { MinTileWidth = PlatformInfo.IsDesktop ? 380 : 340 };
    private readonly Border _health = new() { Classes = { "card" } };
    private readonly Border _services = new() { Classes = { "card" } };
    private readonly Border _data = new() { Classes = { "card" } };
    private readonly Border _speed = new() { Classes = { "card" } };
    private readonly Button _raw;
    private readonly HashSet<string> _opened = [];
    private string _json = string.Empty;
    private CephStatus? _shown;
    private int? _outdatedOsds;

    public CephStatusTab(CephStatusSpec spec)
    {
        _spec = spec;
        _refresher = new PeriodicRefresher(TimeSpan.FromSeconds(10), ReloadAsync);
        AttachedToVisualTree += (_, _) =>
        {
            _refresher.Start();
            _ = _refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) => _refresher.Stop();

        _raw = ActionBar.IconButton(L.T("Tables_CephRaw"), "IconFile", this);
        _raw.HorizontalAlignment = HorizontalAlignment.Left;
        _raw.IsVisible = false;
        _raw.Click += (_, _) => TextViewWindow.ShowModal(this, "Ceph", _json);
        _cards.IsVisible = false;
        _cards.Children.AddRange([_health, _services, _data, _speed]);
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Classes = { "body" }, Margin = PageMargin.All, Spacing = 12,
                Children =
                {
                    new TextBlock { Text = L.T(spec.HintKey), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap },
                    _error, _notice, _cards, _raw
                }
            }
        };
    }

    /// <summary>"OSD 3/4 작동 · 1.2 TB / 6 TB 사용".</summary>
    internal static string Describe(CephStatus ceph)
    {
        return L.T("Tables_CephDetail", ceph.OsdsUp, ceph.Osds, Format.UsedOf(ceph.UsedBytes, ceph.TotalBytes));
    }

    public async Task ReloadAsync()
    {
        try
        {
            _json = await _spec.LoadJson();
            var hasCeph = _json.StartsWith('{');
            _cards.IsVisible = _raw.IsVisible = hasCeph;
            _notice.IsVisible = !hasCeph;
            _error.IsVisible = false;
            if (hasCeph) Show(CephStatus.Parse(_json));
            else _notice.Text = _json; // Ceph 가 없다는 안내
            if (hasCeph && _outdatedOsds is null) _ = CountOutdatedAsync();
        }
        catch (Exception ex)
        {
            _error.Text = ErrorText.Describe(ex); // 앞에서 읽은 값은 남겨 둔다
            _error.IsVisible = true;
        }
    }

    /// <summary>업데이트 뒤 아직 재시작하지 않은 OSD — 응답이 커서 화면을 열 때 한 번만 읽고, 못 읽으면 보이지 않는다.</summary>
    private async Task CountOutdatedAsync()
    {
        _outdatedOsds = 0;
        try
        {
            _outdatedOsds = _spec.LoadVersions is { } load ? CephVersions.Osds(await load()).Count(osd => osd.IsOutdated == true) : 0;
            if (_shown is not null) _services.Child = Services(_shown);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Ceph] 버전 읽기 실패: {ex.Message}");
        }
    }

    private void Show(CephStatus ceph)
    {
        // 펼쳐 둔 경고를 읽는 중일 수 있다 — 달라졌을 때만 새로 그린다
        if (_shown is null || _shown.Health != ceph.Health || !_shown.Checks.SequenceEqual(ceph.Checks)) _health.Child = Health(ceph);
        _services.Child = Services(ceph);
        _data.Child = Data(ceph);
        _speed.Child = Speed(ceph);
        _shown = ceph;
    }

    // ------------------------------------------------------------ 경고

    private StackPanel Health(CephStatus ceph)
    {
        var card = new StackPanel { Spacing = 4 };
        card.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 6),
            Children =
            {
                StatCard.Dot(StatusChip.LevelOf(ceph.Health)), new TextBlock { Text = StatusChip.NameOf(ceph.Health), Classes = { "headline" } }
            }
        });
        if (ceph.Warnings.Count == 0) card.Children.Add(new TextBlock { Text = L.T("Tables_CephNoWarnings") });
        foreach (var check in ceph.Checks.Where(check => !check.Muted))
            card.Children.Add(Foldable(check.Code, CheckTitle(check), Details(check)));

        var muted = ceph.Checks.Where(check => check.Muted).ToList();
        if (muted.Count > 0)
        {
            var list = new StackPanel();
            foreach (var check in muted) list.Children.Add(Foldable(check.Code, CheckTitle(check), Details(check)));
            card.Children.Add(Foldable("muted", new TextBlock { Text = L.T("St_CephMuted", muted.Count), Classes = { "subtle" } }, list));
        }

        return card;
    }

    private static Grid CheckTitle(CephCheck check)
    {
        var text = new WrapPanel
        {
            ItemSpacing = 8,
            Children =
            {
                new TextBlock { Text = check.Message, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = check.Code, Classes = { "subtle" }, [!TextBlock.FontSizeProperty] = TextScale.Font(12), VerticalAlignment = VerticalAlignment.Center }
            }
        };
        Grid.SetColumn(text, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10,
            Children = { StatCard.Dot(StatusChip.LevelOf(check.Severity)), text }
        };
    }

    private StackPanel Details(CephCheck check)
    {
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        string? lacking = null;
        var copy = ActionBar.IconButton(L.T("Common_Copy"), "IconCopy", this);
        copy.Click += async (_, _) => await ClipboardHelper.SetTextAsync($"{check.Code}: {check.Message}\n{check.Details}".TrimEnd());
        buttons.Children.Add(copy);

        var row = new Dictionary<string, string>
        {
            ["code"] = check.Code, ["message"] = check.Message, ["muted"] = check.Muted ? "1" : "0"
        };
        foreach (var action in _spec.CheckActions.Where(a => a.Requires is not { IsAvailable: false } && a.AppliesTo?.Invoke(row) != false))
        {
            var button = ActionBar.IconButton(L.T(action.LabelKey), action.IconKey, this);
            button.Click += async (_, _) => await RunAsync(action, row);
            button.DisableWithout(action.Lacks?.Invoke(row));
            lacking ??= action.Lacks?.Invoke(row);
            buttons.Children.Add(button);
        }

        var details = new StackPanel { Margin = new Thickness(20, 0, 0, 6), Children = { buttons } };
        if (PlatformInfo.IsTouch && lacking is not null) details.Children.Add(PrivilegeTip.Line(lacking));
        if (check.Details.Length > 0)
            details.Children.Insert(0, new SelectableTextBlock { Text = check.Details, Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap });
        return details;
    }

    private async Task RunAsync(TableAction action, IReadOnlyDictionary<string, string> row)
    {
        try
        {
            if (await ActionRunner.RunAsync(action, row, this) is not { } done) return;

            AppServices.Dialogs.Toast(done);
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            await Ask.ErrorAsync(ErrorText.Describe(ex));
        }
    }

    /// <summary>누르면 아래가 펼쳐지는 줄 — 새로 그려도 펼친 것은 그대로다.</summary>
    private StackPanel Foldable(string key, Control title, Control body)
    {
        var arrow = new Avalonia.Controls.Shapes.Path
        {
            Classes = { "icon" }, [!WidthProperty] = TextScale.Size(14), [!HeightProperty] = TextScale.Size(14), Opacity = 0.5,
            Data = RowDetailSheet.Icon("IconChevronRight")
        };
        Grid.SetColumn(arrow, 1);
        var row = new Button
        {
            Classes = { "row" }, Padding = new Thickness(0, PlatformInfo.IsTouch ? 10 : 5), CornerRadius = new CornerRadius(4),
            Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { title, arrow } }
        };
        row.Click += (_, _) =>
        {
            if (!_opened.Remove(key)) _opened.Add(key);
            ShowBody();
        };
        ShowBody();
        return new StackPanel { Children = { row, body } };

        void ShowBody()
        {
            body.IsVisible = _opened.Contains(key);
            arrow.RenderTransform = body.IsVisible ? new RotateTransform(90) : null;
        }
    }

    // ------------------------------------------------------------ 서비스·데이터·입출력

    private StackPanel Services(CephStatus ceph)
    {
        var card = StatCard.Create("St_CephServices");
        card.Children.Add(StatCard.Line(L.T("CephTab_Monitors"), L.T("St_CephQuorum", ceph.MonitorsInQuorum, ceph.Monitors),
            ceph.MonitorsInQuorum < ceph.Monitors ? StatusLevel.Warning : StatusLevel.Good));
        card.Children.Add(StatCard.Line(L.T("CephTab_Managers"), L.T("St_CephDaemons", ceph.Managers.Active, ceph.Managers.Standby),
            ceph.Managers.Active == 0 ? StatusLevel.Error : StatusLevel.Good));
        // CephFS 를 쓰지 않으면 MDS 가 없다
        if (ceph.MetadataServers != default)
            card.Children.Add(StatCard.Line("MDS", L.T("St_CephDaemons", ceph.MetadataServers.Active, ceph.MetadataServers.Standby),
                ceph.MetadataServers.Active == 0 ? StatusLevel.Neutral : StatusLevel.Good));
        var osds = L.T("St_CephOsds", ceph.OsdsUp, ceph.Osds);
        if (ceph.OsdsIn < ceph.Osds) osds += $" · {L.T("St_CephOsdsOut", ceph.Osds - ceph.OsdsIn)}";
        card.Children.Add(StatCard.Line("OSD", osds,
            ceph.OsdsUp < ceph.Osds || ceph.OsdsIn < ceph.Osds ? StatusLevel.Warning : StatusLevel.Good));
        if (_outdatedOsds > 0)
            card.Children.Add(new TextBlock { Text = L.T("St_CephOutdated", _outdatedOsds), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap });
        return card;
    }

    private static StackPanel Data(CephStatus ceph)
    {
        var card = StatCard.Create("St_CephData");
        var used = Format.Ratio(ceph.UsedBytes, ceph.TotalBytes);
        card.Children.Add(StatCard.Line(Format.Percent(used), Format.UsedOf(ceph.UsedBytes, ceph.TotalBytes)));
        card.Children.Add(StatCard.Bar(used));

        var groups = new WrapPanel { ItemSpacing = 14, LineSpacing = 4, Margin = new Thickness(0, 8, 0, 0) };
        groups.Children.Add(new TextBlock { Text = L.T("St_CephPgs", ceph.Pgs) });
        foreach (var (level, count) in ceph.PgLevels)
            groups.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children =
                {
                    StatCard.Dot(level switch
                    {
                        CephPgLevel.Clean => StatusLevel.Good,
                        CephPgLevel.Busy => StatusLevel.Busy,
                        CephPgLevel.Warning => StatusLevel.Warning,
                        CephPgLevel.Critical => StatusLevel.Error,
                        _ => StatusLevel.Neutral
                    }),
                    new TextBlock { Text = $"{L.T("St_CephPg_" + level)} {count}" }
                }
            });
        card.Children.Add(groups);
        return card;
    }

    private static StackPanel Speed(CephStatus ceph)
    {
        var card = StatCard.Create("St_CephSpeed");
        card.Children.Add(StatCard.Line(L.T("St_CephRead"), L.T("St_CephRate", Format.Bytes(ceph.Speed.ReadBytes), ceph.Speed.Reads)));
        card.Children.Add(StatCard.Line(L.T("St_CephWrite"), L.T("St_CephRate", Format.Bytes(ceph.Speed.WriteBytes), ceph.Speed.Writes)));

        var recovery = ceph.Recovery;
        if (!recovery.IsNeeded) return card;

        card.Children.Add(new Border { Height = 4 });
        card.Children.Add(StatCard.Line(L.T("St_CephRecovery"),
            $"{Format.Percent(recovery.Percent)} · {L.T("St_PerSecond", Format.Bytes(recovery.BytesPerSecond))}"));
        card.Children.Add(StatCard.Bar(recovery.Percent, Conv.RunningBrush));
        foreach (var (key, count) in new[]
                 {
                     ("St_CephUnfound", recovery.Unfound), ("St_CephDegraded", recovery.Degraded), ("St_CephMisplaced", recovery.Misplaced)
                 })
            if (count > 0)
                card.Children.Add(new TextBlock { Text = L.T(key, count), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap });
        return card;
    }
}
