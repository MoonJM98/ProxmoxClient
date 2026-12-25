using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Services;

/// <summary>콘솔 화면이 스스로 기억하는 값(글자 크기·안내를 봤는지) — 저장하지 못해도 쓰는 데 지장이 없어 기록만 남긴다.</summary>
internal static class ConsoleMemory
{
    public static async Task SaveAsync(Func<ConsoleSettings, ConsoleSettings> change)
    {
        try
        {
            await new ConsoleSettingsStore().UpdateAsync(change);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"console settings not saved: {ex.Message}");
        }
    }
}
