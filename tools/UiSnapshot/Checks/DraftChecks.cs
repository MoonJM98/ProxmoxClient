using ProxmoxClient.UI.Platform;

namespace UiSnapshot.Checks;

/// <summary>적던 것·보내던 것을 잃지 않는지 — 입력 창과 서버 화면에서 실수로 나갈 때, PC 의 창을 닫을 때.</summary>
public static partial class DraftChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        await FormsAsync(c);
        await ServersAsync(c);
        if (!PlatformInfo.IsTouch) await ClosingAsync(c); // 마지막에 메인 창이 닫힌다
    }
}
