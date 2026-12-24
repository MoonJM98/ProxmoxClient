using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>
///     탭마다 보이는 단추가 바뀌는 입력 화면의 확인 줄 — 모양과 자리는 <see cref="DialogFooter" /> 와 같고, 휴대폰은 보이는 것 가운데 맨 끝 단추가
///     남은 폭을 채운다(닫기는 뒤로 가기가 한다).
/// </summary>
internal sealed class FormFooter : Border
{
    /// <param name="width">입력 칸이 쓰는 폭 — 넓은 창에서 단추가 칸에서 멀어지지 않게 그 오른쪽 끝에 맞춘다.</param>
    /// <param name="actions">왼쪽부터. 보이는 것 가운데 맨 끝이 주 단추다.</param>
    public FormFooter(TextBlock status, int width, Button close, params Button[] actions)
    {
        Classes.Add("DialogFooter");
        DialogFooter.Track(this);
        if (PlatformInfo.IsDesktop)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var button in (Button[])[close, .. actions])
            {
                button.Margin = default;
                row.Children.Add(DialogFooter.Fit(button));
            }

            DockPanel.SetDock(row, Dock.Right);
            Child = new LeftColumn(new DockPanel { Children = { row, status } }, width);
            return;
        }

        Padding = new Thickness(12);
        var wide = new Grid();
        foreach (var button in actions)
        {
            button.Classes.Add("wide");
            Grid.SetColumn(button, wide.ColumnDefinitions.Count);
            wide.ColumnDefinitions.Add(new ColumnDefinition());
            wide.Children.Add(button);
        }

        Child = new StackPanel { Spacing = 8, Children = { status, wide } };
        foreach (var part in (Control[])[status, .. actions])
            part.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty || e.Property == IsVisibleProperty) Fit();
            };
        Fit();

        void Fit()
        {
            var main = actions.LastOrDefault(button => button.IsVisible);
            foreach (var (button, column) in actions.Zip(wide.ColumnDefinitions))
            {
                column.Width = button == main ? GridLength.Star : GridLength.Auto;
                button.Margin = new Thickness(0, 0, button == main ? 0 : 8, 0);
            }

            status.IsVisible = !string.IsNullOrEmpty(status.Text);
            IsVisible = status.IsVisible || main is not null;
        }
    }

    protected override Type StyleKeyOverride => typeof(Border);
}
