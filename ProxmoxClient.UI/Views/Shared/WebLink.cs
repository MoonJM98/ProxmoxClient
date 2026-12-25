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
        button.Click += async (_, _) =>
        {
            if (!await TopLevel.GetTopLevel(button)!.Launcher.LaunchUriAsync(address))
                await AppServices.Dialogs.AlertAsync(L.T("Mb_OpenLinkTitle"), L.T("Mb_OpenLinkFailed", address.AbsoluteUri));
        };
        return button;
    }
}
