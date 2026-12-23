using Avalonia.Markup.Xaml;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Main;

/// <summary>메뉴 항목의 아이콘 — <c>Icon="{vm:MenuIcon IconCopy}"</c>, 색을 주려면 <c>Brush=BrushErr</c>.</summary>
public sealed class MenuIconExtension(string icon) : MarkupExtension
{
    public string? Brush { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var path = new Avalonia.Controls.Shapes.Path { Classes = { "icon" }, Data = RowDetailSheet.Icon(icon) };
        if (Brush is not null) path.Stroke = RowDetailSheet.Brush(Brush);
        return path;
    }
}
