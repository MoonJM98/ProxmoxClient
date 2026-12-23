using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest;

/// <summary>관리 창 머리글 — 게스트 상태, 상태에 맞는 전원 단추와 콘솔, 걸린 작업. 창이 보이는 동안 상태를 새로 읽는다.</summary>
public sealed class GuestHeader : UserControl
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    /// <summary>단추로 바로 두는 동작 — 나머지는 [전원 ▾] 에.</summary>
    private static readonly GuestPowerAction[] Main =
        [GuestPowerAction.Start, GuestPowerAction.Resume, GuestPowerAction.Shutdown, GuestPowerAction.Reboot];

    private static readonly GuestPowerAction[] More =
        [GuestPowerAction.Suspend, GuestPowerAction.Hibernate, GuestPowerAction.Stop, GuestPowerAction.Reset];

    private readonly ServerSession _session;
    private readonly PveResource _guest;
    private readonly Ellipse _dot = new() { Classes = { "dot" } };
    private readonly TextBlock _state = new() { FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _where = new() { Classes = { "subtle" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly UniformGrid _buttons = new() { Columns = 2, ColumnSpacing = 8, RowSpacing = 8 };
    private PeriodicRefresher? _refresher;
    private string? _shown;

    public GuestHeader(ServerSession session, PveResource guest)
    {
        _session = session;
        _guest = guest;
        Content = new StackPanel
        {
            Margin = new Thickness(16, 0, 16, 8), Spacing = 10,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _dot, _state, _where } },
                _buttons,
                new GuestTaskRow(session, guest)
            }
        };
        Update();

        GuestTasks.Watch(this, session.Tasks, guest, task =>
        {
            if (!task.IsRunning) _ = _refresher?.RefreshNowAsync(); // 전원 작업이 끝나면 바로 반영한다
        });
        AttachedToVisualTree += (_, _) =>
        {
            _guest.PropertyChanged += OnGuestChanged;
            Update();
            _refresher = new PeriodicRefresher(RefreshInterval, RefreshAsync);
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
        if (e.PropertyName is nameof(PveResource.Status) or nameof(PveResource.Node) or nameof(PveResource.IsTemplate)) Update();
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (await GuestStatus.RefreshAsync(_session.Api, _guest)) return;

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
        _state.Text = _guest.IsTemplate ? L.T("Guest2_Template") : StatusNames.Resource(_guest.Status);
        _where.Text = $"{_guest.Kind.Label()} · {_guest.Node}";
        _dot.Fill = MainConv.StatusBrush.Convert(_guest.Status, typeof(IBrush), null, CultureInfo.CurrentCulture) as IBrush;

        // 상태가 그대로면 단추를 다시 만들지 않는다 — 열어 둔 메뉴가 닫힌다
        var shown = $"{_guest.Status} {_guest.IsTemplate}";
        if (_shown == shown) return;

        _shown = shown;
        _buttons.Children.Clear();
        if (_session.Permissions.CanPowerMgmt)
            foreach (var action in Main.Where(a => GuestPowerRules.IsAvailable(a, _guest)))
                _buttons.Children.Add(PowerButton(action));
        if (_session.Permissions.CanConsole && !_guest.IsTemplate) _buttons.Children.Add(ConsoleButton());
        var more = More.Where(a => _session.Permissions.CanPowerMgmt && GuestPowerRules.IsAvailable(a, _guest)).ToList();
        if (more.Count == 1) _buttons.Children.Add(PowerButton(more[0]));
        else if (more.Count > 1) _buttons.Children.Add(MoreButton(more));
        _buttons.IsVisible = _buttons.Children.Count > 0;
    }

    private Button PowerButton(GuestPowerAction action)
    {
        var button = HeaderButton(GuestPowerRules.Label(action), GuestPower.IconKey(action));
        button.Click += async (_, _) => await RunAsync(action);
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
            item.Click += async (_, _) => await RunAsync(action);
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
        button.FontSize = 12; // 좁은 칸에 영어 "Shut down" 까지 들어가게
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        return button;
    }

    private async Task RunAsync(GuestPowerAction action)
    {
        try
        {
            await GuestPower.RunAsync(_session.Api, _guest, action);
        }
        catch (Exception ex)
        {
            await Ask.ErrorAsync(ErrorText.Describe(ex));
        }
    }
}

/// <summary>게스트의 최신 값 읽기.</summary>
internal static class GuestStatus
{
    /// <summary>클러스터 목록의 상태는 몇 초 늦으므로 상태만 게스트에 직접 묻는다. 지워진 게스트면 false.</summary>
    public static async Task<bool> RefreshAsync(ProxmoxApiClient api, PveResource guest, CancellationToken ct = default)
    {
        var resources = await api.GetClusterResourcesAsync(ct);
        if (resources.FirstOrDefault(r => r.Id == guest.Id) is not { } fresh) return false;

        if (await api.GetGuestCurrentStatusAsync(fresh.Node, fresh.Kind, fresh.VmId, ct) is { Length: > 0 } status)
            fresh.UpdateStatus(status);
        guest.CopyFrom(fresh);
        return true;
    }
}
