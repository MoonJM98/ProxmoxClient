using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>고칠 수 없는 값과 [복사].</summary>
internal static class CopyBox
{
    /// <param name="copied">복사한 뒤 할 일.</param>
    public static Control Create(string labelKey, string value, Action? copied = null)
    {
        var copy = new Button { Content = L.T("Common_Copy"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 0, 0, 0) };
        copy.Click += async (_, _) =>
        {
            await ClipboardHelper.SetTextAsync(value);
            copied?.Invoke();
        };
        Grid.SetColumn(copy, 1);
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = L.T(labelKey), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap },
                new Grid
                {
                    ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"),
                    Children =
                    {
                        new TextBox { Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = AppFonts.MonoText },
                        copy
                    }
                }
            }
        };
    }
}
