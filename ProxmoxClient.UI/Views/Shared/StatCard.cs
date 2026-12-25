using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>상태를 보이는 카드의 줄들 — 제목, "● 이름 … 값", 사용률 막대.</summary>
internal static class StatCard
{
    public static StackPanel Create(string? titleKey = null)
    {
        var card = new StackPanel { Spacing = 6 };
        if (titleKey is not null) card.Children.Add(new TextBlock { Text = L.T(titleKey), Classes = { "FormSection" } });
        return card;
    }

    /// <summary>값(웹 주소)을 누르면 열린다.</summary>
    public static Grid Link(string name, string value)
    {
        var line = Line(name, value);
        if (WebLink.Parse(value) is not { } address) return line;

        line.Children[0].VerticalAlignment = VerticalAlignment.Center;
        var text = line.Children[1];
        line.Children.Remove(text);
        var link = new Button { Classes = { "link" }, Content = text, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -8, 0) };
        Grid.SetColumn(link, 1);
        line.Children.Add(link.Opens(address));
        return line;
    }

    public static Grid Line(string name, string value, StatusLevel? level = null)
    {
        var label = new TextBlock { Text = name };
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Right };
        Grid.SetColumn(text, 1);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 16, Children = { label, text } };
        if (level is null) return line;

        label.Margin = new Thickness(20, 0, 0, 0);
        line.Children.Add(Dot(level.Value));
        return line;
    }

    /// <param name="color">없으면 사용률 색(80% 노랑, 90% 빨강).</param>
    public static ProgressBar Bar(double percent, IBrush? color = null)
    {
        return new ProgressBar
        {
            Classes = { "usage" }, Value = percent,
            Foreground = color ?? (IBrush)Conv.UsageBrush.Convert(percent, typeof(IBrush), null, CultureInfo.InvariantCulture)!
        };
    }

    public static Ellipse Dot(StatusLevel level)
    {
        return new Ellipse { Classes = { "dot" }, Fill = Conv.LevelBrush(level), HorizontalAlignment = HorizontalAlignment.Left };
    }
}
