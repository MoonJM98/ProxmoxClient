using Avalonia;
using Avalonia.Input;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>F5(새로 고침)·Ctrl+F(찾기)를 받는 화면 — 탐색 창은 메뉴에 초점이 있어도 보이는 화면에 넘긴다.</summary>
internal interface IShortcutTarget
{
    /// <summary>쓰는 단축키면 처리하고 true.</summary>
    bool OnShortcut(KeyEventArgs e);

    static bool IsFind(KeyEventArgs e)
    {
        return e.Key == Key.F &&
               e.KeyModifiers == Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers;
    }
}
