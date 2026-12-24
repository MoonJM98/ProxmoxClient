using Avalonia.Controls;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>PC·태블릿의 입력 화면 — 넓은 창에서도 칸이 늘어지지 않게 왼쪽에 붙여 정한 폭까지만 쓴다. 휴대폰은 본문을 가운데로 모은다(Phone.axaml).</summary>
internal sealed class LeftColumn : Grid
{
    public LeftColumn(Control content, int width)
    {
        var column = new ColumnDefinition(GridLength.Star);
        ColumnDefinitions.Add(column);
        Children.Add(content);
        if (PlatformInfo.IsDesktop) TextScale.Watch(this, _ => column.MaxWidth = TextScale.Of(width));
    }
}
