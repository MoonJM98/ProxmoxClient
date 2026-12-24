using Avalonia;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>화면 가장자리와 본문 사이 — 탭을 오가도 왼쪽 선이 움직이지 않게 함께 쓴다.</summary>
internal static class PageMargin
{
    /// <summary>양옆.</summary>
    public static double Side => PlatformInfo.IsDesktop ? 20 : 12;

    public static Thickness All => new(Side, PlatformInfo.IsDesktop ? 16 : 12);
}
