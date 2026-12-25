using Avalonia.Markup.Xaml;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Localization;

/// <summary>XAML 에서 <c>{l:Tr Key}</c> 로 문구를 넣는다.</summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        return L.T(Key);
    }
}

/// <summary>XAML 에서 <c>{l:Keys Ctrl+1}</c> 로 단축키를 적는다 — 맥에서는 ⌘1.</summary>
public sealed class KeysExtension(string keys) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        return PlatformInfo.Shortcut(keys);
    }
}
