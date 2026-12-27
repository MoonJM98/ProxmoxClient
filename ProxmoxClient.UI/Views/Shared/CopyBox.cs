using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>고칠 수 없는 값과 [복사]. 웹 주소면 [열기]도 있다.</summary>
internal static class CopyBox
{
    /// <summary>짧은 값과 작은 [복사] 단추.</summary>
    public static Control Inline(string value, Control owner)
    {
        return new DockPanel
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { Button(value, owner), new TextBlock { Text = value, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap } }
        };
    }

    /// <summary>값의 오른쪽에 두는 작은 [복사] — DockPanel 에 값보다 먼저 넣는다(좁으면 단추가 잘리지 않고 값이 줄을 바꾼다).</summary>
    public static Button Button(string value, Control owner)
    {
        var copy = ActionBar.IconButton(L.T("Common_Copy"), "IconCopy", owner, iconOnly: true);
        copy.Classes.Add("icon");
        copy.Margin = new Thickness(0, -10); // 누르는 넓이는 두고 줄 높이만 글자에 맞춘다
        copy.Click += async (_, _) => await ClipboardHelper.SetTextAsync(value);
        DockPanel.SetDock(copy, Dock.Right);
        return copy;
    }

    /// <param name="copied">복사한 뒤 할 일.</param>
    /// <param name="secret">토큰·키처럼 클립보드 기록에 남으면 안 되는 값.</param>
    public static Control Create(string labelKey, string value, Action? copied = null, bool secret = false)
    {
        var copy = new Button { Content = L.T("Common_Copy") };
        copy.Click += async (_, _) =>
        {
            await (secret ? ClipboardHelper.SetSecretAsync(value) : ClipboardHelper.SetTextAsync(value));
            copied?.Invoke();
        };
        var box = new TextBox { Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = AppFonts.MonoText };
        box.CopyingToClipboard += (_, e) =>
        {
            if (box.SelectedText == value) copied?.Invoke(); // Ctrl+C 로 전부 복사한 것도 같다
            if (!secret || box.SelectedText.Length == 0) return;

            e.Handled = true;
            _ = ClipboardHelper.SetSecretAsync(box.SelectedText);
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 0, 0, 0),
            Children = { copy }
        };
        if (WebLink.Parse(value) is { } address) buttons.Children.Insert(0, new Button { Content = L.T("TableTab_Open") }.Opens(address));
        Grid.SetColumn(buttons, 1);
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
                        box, buttons
                    }
                }
            }
        };
    }
}
