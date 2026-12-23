using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest.Tabs;

/// <summary>요약의 IP 줄 — 주소 두 개까지와 네트워크 카드 표, 주소가 없으면 까닭과 할 일. 보이는 동안 다시 읽는다.</summary>
internal sealed class GuestAddressView : UserControl
{
    private const int ShownAddresses = 2;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(15);

    private readonly ProxmoxApiClient _api;
    private readonly PveResource _guest;
    private readonly OptionsTab? _options;
    private readonly PeriodicRefresher _refresher;
    private readonly WrapPanel _row = new() { ItemSpacing = 10 };
    private string? _shown;

    /// <param name="options">꺼진 에이전트를 켤 때 쓴다. 고칠 권한이 없으면 null.</param>
    public GuestAddressView(ProxmoxApiClient api, PveResource guest, OptionsTab? options)
    {
        _api = api;
        _guest = guest;
        _options = options;
        Content = _row;
        _refresher = new PeriodicRefresher(RefreshInterval, LoadAsync);
        AttachedToVisualTree += (_, _) =>
        {
            guest.PropertyChanged += OnGuestChanged;
            _refresher.Start();
            _ = _refresher.RefreshNowAsync();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            guest.PropertyChanged -= OnGuestChanged;
            _refresher.Stop();
        };
    }

    private void OnGuestChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PveResource.IsRunning)) _ = _refresher.RefreshNowAsync();
    }

    private async Task LoadAsync()
    {
        if (!_guest.IsRunning)
        {
            Show("stopped", [Note(Loc.T("Guest_AddressesStopped"))]);
            return;
        }

        if (_shown is null or "stopped") Show("loading", [Note(Loc.T("Phone_AddressesLoading"))]);
        try
        {
            var network = await _api.GetGuestNetworkAsync(_guest.Node, _guest.Kind, _guest.VmId);
            Show($"{string.Join(' ', network.Addresses)} {network.Reason} {network.Error}", Items(network));
        }
        catch (Exception ex)
        {
            PresentationLog.Warn($"[요약] {_guest.VmId} 주소 조회 실패: {ex.Message}"); // 읽은 주소는 두고 다음 차례에 다시 읽는다
        }
    }

    private IEnumerable<Control> Items(GuestNetwork network)
    {
        foreach (var address in network.Addresses.Take(ShownAddresses)) yield return Address(address);
        if (network.Addresses.Count == 0) yield return Note(GuestNetworkView.Hint(network));

        if (network.Reason == NoAddressReason.AgentOff && _options is not null)
            yield return Link(Loc.T("Gs_TurnAgentOn"), async () =>
            {
                if (await _options.EditAsync("agent") is { } result) AppServices.Dialogs.Toast(result);
                await _refresher.RefreshNowAsync();
            });
        else if (network.Interfaces.Count > 0)
            yield return Link(network.Addresses.Count > ShownAddresses
                ? Loc.T("Phone_MoreCount", network.Addresses.Count - ShownAddresses)
                : Loc.T("Gs_NetworkDetails"), () =>
            {
                GuestNetworkView.Show(_api, _guest, this);
                return Task.CompletedTask;
            });
    }

    /// <param name="signature">같은 내용이면 그대로 둔다 — 단추를 다시 만들면 누르던 것이 끊긴다.</param>
    private void Show(string signature, IEnumerable<Control> items)
    {
        if (_shown == signature) return;

        _shown = signature;
        _row.Children.Clear();
        _row.Children.AddRange(items);
    }

    private Control Address(string address)
    {
        var copy = ActionBar.IconButton(Loc.T("Common_Copy"), "IconCopy", this, iconOnly: true);
        copy.Classes.Add("icon");
        copy.Margin = new Thickness(0, -10); // 누르는 넓이는 두고 줄 높이만 글자에 맞춘다
        copy.Click += async (_, _) => await ClipboardHelper.SetTextAsync(address);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = address, VerticalAlignment = VerticalAlignment.Center }, copy }
        };
    }

    private static TextBlock Note(string text) =>
        new() { Text = text, Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };

    private static Button Link(string text, Func<Task> run)
    {
        var link = new Button
        {
            Content = text, Classes = { "link" }, Padding = new Thickness(0, 2), Margin = new Thickness(0, PlatformInfo.IsTouch ? -12 : 0)
        };
        link.Click += async (_, _) =>
        {
            try
            {
                await run();
            }
            catch (Exception ex)
            {
                await Ask.ErrorAsync(ErrorText.Describe(ex));
            }
        };
        return link;
    }
}
