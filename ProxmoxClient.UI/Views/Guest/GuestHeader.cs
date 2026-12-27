using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;
using Path = Avalonia.Controls.Shapes.Path;

namespace ProxmoxClient.UI.Views.Guest;

/// <summary>관리 창 머리글 — 게스트 상태, 상태에 맞는 전원 단추와 콘솔. 창이 보이는 동안 상태를 새로 읽는다.</summary>
public sealed class GuestHeader : UserControl
{
    /// <summary>단추로 바로 두는 동작 — 나머지는 [전원 ▾] 에.</summary>
    private static readonly GuestPowerAction[] Main =
        [GuestPowerAction.Start, GuestPowerAction.Resume, GuestPowerAction.Shutdown, GuestPowerAction.Reboot];

    private static readonly GuestPowerAction[] More =
        [GuestPowerAction.Suspend, GuestPowerAction.Hibernate, GuestPowerAction.Stop, GuestPowerAction.Reset];

    private readonly ServerSession _session;
    private readonly PveResource _guest;
    private readonly Ellipse _dot = new() { Classes = { "dot" } };
    private readonly Path _lock = new() { Classes = { "icon" }, [!WidthProperty] = TextScale.Size(13), [!HeightProperty] = TextScale.Size(13) };
    private readonly TextBlock _state = new() { FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _where = new() { Classes = { "subtle" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _ha = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _line;
    private readonly UniformGrid _buttons = new() { ColumnSpacing = 8, RowSpacing = 8, [TextBlock.TextWrappingProperty] = TextWrapping.Wrap };
    private PeriodicRefresher? _refresher;
    private string? _shown;

    public GuestHeader(ServerSession session, PveResource guest)
    {
        _session = session;
        _guest = guest;
        _lock.Data = RowDetailSheet.Icon("IconLock");
        // 잠긴 까닭·HA 까지 붙어 좁은 메뉴 폭을 넘으면 다음 줄로
        _line = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Background = Brushes.Transparent, Children = { _dot, _lock, _state, _where, _ha } };
        Content = new StackPanel
        {
            Margin = new Thickness(16, 0, 16, 8), Spacing = 10,
            Children =
            {
                _line,
                new FitPanel { Child = _buttons }
            }
        };
        Update();

        GuestTasks.Watch(this, session.Tasks, guest, task =>
        {
            Update();
            if (!task.IsRunning && _refresher is not null) _ = RefreshAsync(now: true); // 전원 작업이 끝나면 바로 반영한다
        });
        AttachedToVisualTree += (_, _) =>
        {
            _guest.PropertyChanged += OnGuestChanged;
            Update();
            _refresher = new PeriodicRefresher(GuestNavigator.RefreshEvery, () => RefreshAsync());
            _refresher.Start();
            _ = _refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _guest.PropertyChanged -= OnGuestChanged;
            _refresher?.Dispose();
            _refresher = null;
        };
    }

    private void OnGuestChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PveResource.Status) or nameof(PveResource.Node) or nameof(PveResource.IsTemplate)
            or nameof(PveResource.Lock) or nameof(PveResource.HaState)) Update();
    }

    private async Task RefreshAsync(bool now = false)
    {
        try
        {
            if (await GuestStatus.RefreshAsync(_session.Api, _guest, now)) return;

            _state.Text = L.T("Guest2_Gone"); // 다른 곳에서 지웠거나, 작업 로그를 보는 사이 지워졌다
            _buttons.IsVisible = false;
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[게스트] {_guest.VmId} 상태 조회 실패: {ex.Message}"); // 다음 주기에 다시 읽는다
        }
    }

    private void Update()
    {
        _lock.IsVisible = _guest.Lock is not null;
        _state.Text = _guest.IsTemplate && _guest.Lock is null ? L.T("Guest2_Template") : StatusNames.Guest(_guest.Status, _guest.Lock);
        _where.Text = $"{_guest.Kind.Label()} · {_guest.Node}";
        _ha.Text = StatusNames.Ha(_guest.HaState);
        _ha.IsVisible = _guest.HaState is not null;
        _ha.Foreground = StatusChip.BrushOf(StatusNames.HaLevel(_guest.HaState));
        ToolTip.SetTip(_line, StatusNames.Hint(_guest.Status, _guest.Lock, _guest.HaState));
        _dot.Fill = MainConv.StatusBrush.Convert(_guest.Status, typeof(IBrush), null, CultureInfo.CurrentCulture) as IBrush;

        // 상태가 그대로면 단추를 다시 만들지 않는다 — 열어 둔 메뉴가 닫힌다
        var running = GuestPower.ActionOf(_session.Tasks.RunningFor(_guest.VmId)?.Type);
        var shown = $"{_guest.Status} {_guest.IsTemplate} {_guest.IsHibernated} {running}";
        if (_shown == shown) return;

        _shown = shown;
        _buttons.Children.Clear();
        foreach (var action in Main.Where(a => GuestPower.CanRun(_session, _guest, a, running)))
            _buttons.Children.Add(PowerButton(action));
        if (GuestTasks.CanOpenConsole(_session, _guest)) _buttons.Children.Add(ConsoleButton());
        var more = More.Where(a => GuestPower.CanRun(_session, _guest, a, running)).ToList();
        if (more.Count == 1) _buttons.Children.Add(PowerButton(more[0]));
        else if (more.Count > 1) _buttons.Children.Add(MoreButton(more));
        // 켜고 끌 때 단추는 둘과 넷을 오간다 — 늘 두 줄이라 아래의 메뉴가 밀리지 않는다
        _buttons.Columns = _buttons.Children.Count > 2 ? 2 : 1;
        _buttons.IsVisible = _buttons.Children.Count > 0;
    }

    private Button PowerButton(GuestPowerAction action)
    {
        var button = HeaderButton(GuestPower.Label(_guest, action), GuestPower.IconKey(action));
        button.Click += async (_, _) => await GuestPower.RunAsync(_session, _guest, action);
        return button;
    }

    private Button ConsoleButton()
    {
        var button = HeaderButton(L.T("GuestTab_Console"), "IconMonitor");
        button.Click += async (_, _) => await ConsoleLauncher.OpenGuestAsync(_session, _guest);
        return button;
    }

    private Button MoreButton(IReadOnlyList<GuestPowerAction> actions)
    {
        var button = HeaderButton(L.T("Guest_Power"), string.Empty);
        IconAssist.SetDropdown(button, true);
        var menu = new MenuFlyout();
        foreach (var action in actions)
        {
            var item = new MenuItem { Header = GuestPowerRules.Label(action) };
            item.Click += async (_, _) => await GuestPower.RunAsync(_session, _guest, action);
            menu.Items.Add(item);
        }

        button.Flyout = menu;
        return button;
    }

    private Button HeaderButton(string label, string iconKey)
    {
        var button = ActionBar.IconButton(label, iconKey, this);
        button.Margin = new Thickness(0);
        button.Padding = new Thickness(6);
        button[!FontSizeProperty] = TextScale.Font(12); // 좁은 칸에 영어 "Shut down" 까지 들어가게
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        return button;
    }
}
