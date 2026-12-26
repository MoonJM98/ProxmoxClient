using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>서버가 알려 준 웹 주소를 브라우저로 연다 — 다른 앱을 띄우는 주소는 열지 않는다.</summary>
internal static class WebLink
{
    /// <summary>웹 주소가 아니면 null.</summary>
    public static Uri? Parse(string text)
    {
        return Uri.TryCreate(text, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" ? address : null;
    }

    /// <summary>누르면 여는 단추로 만든다.</summary>
    public static Button Opens(this Button button, Uri address)
    {
        button.Click += async (_, _) => await OpenAsync(address);
        return button;
    }

    /// <summary>어디로 가는지 보이고 묻는다 — 남이 적은 글은 보이는 글과 주소가 다를 수 있다.</summary>
    public static async Task AskAsync(Uri address)
    {
        var text = address.AbsoluteUri;
        if (await AppServices.Dialogs.ShowAsync(new DialogRequest(L.T("Mb_OpenLinkTitle"), text)
            {
                ConfirmText = L.T("Mb_OpenLink"), ActionText = L.T("Term_CopyLink"), Action = () => ClipboardHelper.SetTextAsync(text)
            }))
            await OpenAsync(address);
    }

    /// <summary>브라우저로 연다. 열지 못하면 주소를 복사해 직접 열게 한다.</summary>
    public static async Task OpenAsync(Uri address)
    {
        if (await ClipboardHelper.TopLevel!.Launcher.LaunchUriAsync(address)) return;

        var text = address.AbsoluteUri;
        if (await AppServices.Dialogs.ShowAsync(new DialogRequest(L.T("Mb_OpenLinkTitle"), L.T("Mb_OpenLinkFailed", text))
            {
                ConfirmText = L.T("Term_CopyLink"), CancelText = L.T("Common_Close")
            }))
            await ClipboardHelper.SetTextAsync(text);
    }
}
