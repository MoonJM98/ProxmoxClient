using Avalonia.Controls;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>켜고 끄면서 순서도 정하는 목록 — 줄마다 체크·위·아래(손가락으로도 바꾼다).</summary>
internal sealed class OrderPicker : StackPanel
{
    public OrderPicker(IEnumerable<(string Value, string Label, string Detail, bool IsPicked)> items)
    {
        Spacing = 4;
        foreach (var (value, label, detail, isPicked) in items)
        {
            var check = new CheckBox
            {
                IsChecked = isPicked, Tag = value,
                // 밑줄 하나는 단축 글자 표시로 읽혀 안 보인다
                Content = detail.Length == 0 ? label.Replace("_", "__") : new StackPanel
                {
                    Children = { new TextBlock { Text = label }, new TextBlock { Text = detail, Classes = { "subtle" } } }
                }
            };
            check.IsCheckedChanged += (_, _) => Changed?.Invoke();

            var row = new DockPanel();
            row.Children.Add(MoveButton("BootOrder_Down", "IconArrowDown", row, 1));
            row.Children.Add(MoveButton("BootOrder_Up", "IconArrowUp", row, -1));
            row.Children.Add(check);
            Children.Add(row);
        }

        ShowEnds();
    }

    /// <summary>켠 것들의 값 — 위에서부터.</summary>
    public IEnumerable<string> Picked =>
        Children.Select(row => (CheckBox)((DockPanel)row).Children[2]).Where(check => check.IsChecked == true).Select(check => (string)check.Tag!);

    public event Action? Changed;

    private Button MoveButton(string labelKey, string iconKey, DockPanel row, int offset)
    {
        var button = ActionBar.IconButton(L.T(labelKey), iconKey, this, iconOnly: true);
        button.Margin = new Avalonia.Thickness(2, 0, 0, 0);
        DockPanel.SetDock(button, Dock.Right);
        button.Click += (_, _) =>
        {
            var index = Children.IndexOf(row);
            Children.Move(index, index + offset);
            ShowEnds();
            Changed?.Invoke();
        };
        return button;
    }

    /// <summary>맨 위는 올릴 수 없고 맨 아래는 내릴 수 없다.</summary>
    private void ShowEnds()
    {
        for (var index = 0; index < Children.Count; index++)
        {
            var row = (DockPanel)Children[index];
            row.Children[0].IsEnabled = index < Children.Count - 1;
            row.Children[1].IsEnabled = index > 0;
        }
    }
}
