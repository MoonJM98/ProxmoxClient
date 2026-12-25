using Avalonia;
using Avalonia.iOS;
using Foundation;
using ProxmoxClient.UI;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using UIKit;

namespace ProxmoxClient.iOS;

/// <summary>
///     iOS · iPadOS 시작 — Android 헤드(MainApplication)와 같은 일: 화면 형태, 비밀번호 저장소, 프로필 위치, 글꼴, 렌더링.
/// </summary>
[Register("AppDelegate")]
#pragma warning disable CA1711 // 'Delegate' 접미사 — iOS 관례 이름
public partial class AppDelegate : AvaloniaAppDelegate<App>
#pragma warning restore CA1711
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        // iPad 는 PC 와 같은 배치(Android 태블릿과 같다), iPhone 은 휴대폰 배치 — 화면을 나눠 좁아지면 셸이 바꾼다
        PlatformInfo.FormFactor = UIDevice.CurrentDevice.UserInterfaceIdiom == UIUserInterfaceIdiom.Pad
            ? FormFactor.Tablet
            : FormFactor.Mobile;
        FollowTextSize();
        UIApplication.Notifications.ObserveContentSizeCategoryChanged((_, _) => FollowTextSize());
        // 비밀번호·토큰은 iOS 키체인(이 기기에서만, 처음 잠금 해제 뒤 읽기)
        AppServices.SecretStore = new IosKeychainSecretStore();
        // 토스트·대화상자를 VoiceOver 가 읽게
        ScreenReader.Announce = text =>
            UIAccessibility.PostNotification(UIAccessibilityPostNotification.Announcement, new NSString(text));
        AppServices.ProfilesDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "profiles");

        return base.CustomizeAppBuilder(builder)
            .UseAppFonts()
            .With(new iOSPlatformOptions
            {
                // GPU 렌더링: Metal 우선(iOS 의 기본 GPU API — 지연이 가장 적다), 안 되면 OpenGL ES
                RenderingMode = [iOSRenderingMode.Metal, iOSRenderingMode.OpenGl]
            });
    }

    /// <summary>기기 설정의 텍스트 크기 — 보통 크기의 글자가 몇 배로 커지는지로 안다.</summary>
    private static void FollowTextSize()
    {
        TextScale.Device = Math.Min(PlatformInfo.MaxDeviceText, UIFontMetrics.DefaultMetrics.GetScaledValue(100) / 100);
    }
}
