using Avalonia.Controls;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>입력 창의 '고급' 확인란 — 켠 상태를 앱이 기억해 다음 창에서도 그대로다.</summary>
internal sealed class AdvancedToggle : CheckBox
{
    private static bool? _remembered;

    public AdvancedToggle()
    {
        Content = L.T("FormDialog_Advanced");
        IsChecked = _remembered ??= new AppSettingsStore().LoadAsync().GetAwaiter().GetResult().ShowAdvancedFields;
        Click += (_, _) => _ = RememberAsync(IsChecked == true); // 틀린 칸을 보이려고 켠 것은 기억하지 않는다
    }

    protected override Type StyleKeyOverride => typeof(CheckBox);

    private static async Task RememberAsync(bool show)
    {
        _remembered = show;
        try
        {
            await new AppSettingsStore().UpdateAsync(settings => settings with { ShowAdvancedFields = show });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"advanced fields setting not saved: {ex.Message}");
        }
    }
}
