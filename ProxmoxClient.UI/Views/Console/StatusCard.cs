using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;

namespace ProxmoxClient.UI.Views.Console;

/// <summary>콘솔·터미널 가운데 안내 — 연결 중·끊김·꺼짐 글과 그때 할 수 있는 일([시작]·[다시 연결]·[그만]).</summary>
public sealed class StatusCard : Border
{
    public StatusCard()
    {
        Background = new SolidColorBrush(Color.Parse("#E6202020"));
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(18, 14);
        Margin = new Thickness(16);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Bind(IsVisibleProperty, new Binding(nameof(ConsoleViewModelBase.HasStatus)));

        var text = new TextBlock
        {
            Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center
        };
        text.Scaled(t => t.MaxWidth = TextScale.Of(360));
        text.Bind(TextBlock.TextProperty, new Binding(nameof(ConsoleViewModelBase.Status)));
        Child = new StackPanel
        {
            Children =
            {
                text,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        Action("GuestPower_Start", nameof(ConsoleViewModelBase.CanStart),
                            vm => vm.RunPowerAsync(GuestPowerAction.Start), true),
                        Action("Console_Reconnect", nameof(ConsoleViewModelBase.CanReconnect), vm => vm.ReconnectAsync(), true),
                        Action("Con_StopRetry", nameof(ConsoleViewModelBase.IsRetrying), vm =>
                        {
                            vm.CancelRetry();
                            return Task.CompletedTask;
                        })
                    }
                }
            }
        };
    }

    private Button Action(string labelKey, string visible, Func<ConsoleViewModelBase, Task> run, bool accent = false)
    {
        var button = new Button
        {
            Content = L.T(labelKey), Margin = new Thickness(4, 12, 4, 0), Focusable = false
        };
        button.Scaled(b => b.MinWidth = TextScale.Of(100));
        if (accent) button.Classes.Add("AccentButton");
        button.Bind(IsVisibleProperty, new Binding(visible));
        button.Click += async (_, _) =>
        {
            if (DataContext is ConsoleViewModelBase vm) await run(vm);
        };
        return button;
    }
}
