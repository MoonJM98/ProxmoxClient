using System.Text.RegularExpressions;
using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>웹 주소를 글에서 찾고 브라우저로 연다 — 다른 앱을 띄우는 주소는 다루지 않는다.</summary>
internal static partial class WebLink
{
    /// <summary>웹 주소가 아니면 null. 뒤에 다른 말이 붙은 글도 Uri 는 주소로 읽는다.</summary>
    public static Uri? Parse(string text)
    {
        return !text.Any(char.IsWhiteSpace) && Uri.TryCreate(text, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" ? address : null;
    }

    /// <summary>글 속의 주소들.</summary>
    public static IEnumerable<(int Start, int Length)> Find(string text)
    {
        foreach (Match match in AddressPattern().Matches(text))
        {
            var length = AddressLength(match.Value);
            if (Parse(match.Value[..length]) is not null) yield return (match.Index, length);
        }
    }

    /// <summary>끝의 문장 부호와 짝이 없는 닫는 괄호(주소를 감싼 것)를 뺀 길이.</summary>
    private static int AddressLength(string address)
    {
        var round = address.Count(c => c == '(') - address.Count(c => c == ')');
        var square = address.Count(c => c == '[') - address.Count(c => c == ']');
        for (var length = address.Length; length > 0; length--)
        {
            var last = address[length - 1];
            if (last == ')' && round < 0) round++;
            else if (last == ']' && square < 0) square++;
            else if (!".,;:!?*".Contains(last)) return length;
        }

        return 0;
    }

    // 주소에 쓰는 영문 글자만 — "https://…에서" 처럼 조사가 바로 붙는다
    [GeneratedRegex(@"[Hh][Tt][Tt][Pp][Ss]?://[A-Za-z0-9\-._~:/?#\[\]@!$&()*+,;=%]+")]
    private static partial Regex AddressPattern();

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
