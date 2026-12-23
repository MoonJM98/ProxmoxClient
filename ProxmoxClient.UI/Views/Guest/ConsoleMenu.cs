using Avalonia.Controls;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest;

/// <summary>
///     VM 콘솔의 종류를 고르는 메뉴 — 열 때마다 VM 설정을 읽어 쓸 수 있는 것을 정한다.
///     VNC 는 디스플레이가 무엇이든 열리고, 직렬 터미널은 직렬 포트가 있을 때 켜진다.
/// </summary>
public sealed class ConsoleMenu : MenuFlyout
{
    private readonly ServerSession _session;
    private readonly Func<PveResource?> _guest;
    private readonly MenuItem _rdp;
    private readonly MenuItem _spice;
    private readonly MenuItem _serial;

    public ConsoleMenu(ServerSession session, Func<PveResource?> guest)
    {
        _session = session;
        _guest = guest;
        Add("Console_KindVnc", "IconMonitor", vm => ConsoleLauncher.OpenAsync(session, vm, ConsoleProtocol.Vnc));
        _rdp = Add("Console_KindRdp", "IconMonitor", vm => ConsoleLauncher.OpenAsync(session, vm, ConsoleProtocol.Rdp));
        _spice = Add("Console_KindSpice", "IconExternal", vm => ConsoleLauncher.OpenSpiceAsync(session, vm));
        _serial = Add("Console_KindSerial", "IconTerminal", vm => ConsoleLauncher.OpenSerialAsync(session, vm));
        Opened += async (_, _) => await UpdateAsync();
    }

    private async Task UpdateAsync()
    {
        _rdp.IsVisible = _spice.IsVisible = _serial.IsEnabled = false;
        if (_guest() is not { } guest) return;

        var kinds = await GuestConsoleKinds.DetectAsync(_session.Api, guest);
        if (_guest() != guest) return; // 그사이 다른 게스트를 골랐다

        _rdp.IsVisible = kinds.Rdp || !kinds.Known; // 설정을 못 읽었으면 직접 고르게 한다
        _spice.IsVisible = kinds.Spice && SpiceLaunchers.IsSupported;
        _spice.IsEnabled = guest.IsRunning;
        _serial.IsEnabled = kinds.Serial && guest.IsRunning;
    }

    private MenuItem Add(string labelKey, string iconKey, Func<PveResource, Task> open)
    {
        var item = new MenuItem
        {
            Header = L.T(labelKey),
            Icon = new Avalonia.Controls.Shapes.Path { Classes = { "icon" }, Data = RowDetailSheet.Icon(iconKey) }
        };
        item.Click += async (_, _) =>
        {
            if (_guest() is { } guest) await open(guest);
        };
        Items.Add(item);
        return item;
    }
}
