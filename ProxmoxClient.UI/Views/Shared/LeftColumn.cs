using Avalonia.Controls;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     PC·태블릿의 입력 화면 — 넓은 창에서도 칸이 늘어지지 않게 왼쪽에 붙여 정한 폭까지만 쓴다(바깥 여백은 폭에 넣지 않는다).
///     휴대폰은 본문을 가운데로 모은다(Phone.axaml).
/// </summary>
internal sealed class LeftColumn : Grid
{
    /// <summary>이름이 칸 옆에 있는 화면.</summary>
    public const int Wide = 680;

    /// <summary>이름이 칸 위에 있는 화면 — 칸 하나의 폭이 넓은 화면과 비슷하다.</summary>
    public const int Narrow = 520;

    public LeftColumn(Control content, int width = Wide)
    {
        var column = new ColumnDefinition(GridLength.Star);
        ColumnDefinitions.Add(column);
        Children.Add(content);
        if (PlatformInfo.IsDesktop)
            TextScale.Watch(this, _ => column.MaxWidth = TextScale.Of(width) + content.Margin.Left + content.Margin.Right);
    }
}
