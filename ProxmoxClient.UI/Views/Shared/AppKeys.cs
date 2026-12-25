using Avalonia;
using Avalonia.Input;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>앱 전체에서 쓰는 단축키.</summary>
internal static class AppKeys
{
    /// <summary>주 수식 키 — 맥은 ⌘, 나머지는 Ctrl.</summary>
    public static KeyModifiers Command =>
        Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

    /// <summary>바로 찾기 — Ctrl+K, 그리고 웹 UI 와 같은 Ctrl+Shift+F. 웹의 Ctrl+Space 는 한/영 전환과 겹쳐 쓰지 않는다.</summary>
    public static bool IsQuickFind(KeyEventArgs e)
    {
        return (e.Key == Key.K && e.KeyModifiers == Command) || (e.Key == Key.F && e.KeyModifiers == (Command | KeyModifiers.Shift));
    }

    public static string QuickFind => Command == KeyModifiers.Meta ? "⌘K" : "Ctrl+K";
}
