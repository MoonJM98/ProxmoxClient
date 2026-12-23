using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Views;

namespace ProxmoxClient.UI.Platform;

/// <summary>브라우저로 하는 로그인(OpenID) — 기기마다 주소를 여는 방법이 다르다.</summary>
public static class BrowserSignIn
{
    /// <summary>iPhone·iPad 는 브라우저로 넘어가면 앱이 멈춰 로그인 응답을 받지 못한다.</summary>
    public static bool IsSupported { get; } = !OperatingSystem.IsIOS();

    /// <summary>주소를 여는 방법 — null 이면 PC 의 기본 방법. 화면 검사가 브라우저 대신 답하려고 바꾼다.</summary>
    public static Func<Uri, Task>? Open { get; set; } = OperatingSystem.IsAndroid() ? LaunchAsync : null;

    private static async Task LaunchAsync(Uri address)
    {
        if (ClipboardHelper.TopLevel is not { } top || !await top.Launcher.LaunchUriAsync(address))
            throw new InvalidOperationException(L.T("OpenId_NoBrowser"));
    }
}
