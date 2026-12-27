using ProxmoxClient.UI.Platform;

namespace UiSnapshot.Checks;

/// <summary>적던 것·보내던 것을 잃지 않는지 — 창을 닫을 때 잃는 것을 한 번에 묻는다(PC).</summary>
public static partial class DraftChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        if (!PlatformInfo.IsTouch) await ClosingAsync(c); // 마지막에 메인 창이 닫힌다
    }
}
