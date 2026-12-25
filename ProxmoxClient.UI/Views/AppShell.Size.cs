using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views;

/// <summary>창과 화면의 크기를 따라간다 — 접고 펴는 기기, 창 나누기, 다른 모니터로 옮긴 창.</summary>
public partial class AppShell
{
    private bool _moveSeen;

    private void FollowSize(TopLevel top)
    {
        top.PropertyChanged += OnTopLevelChanged;
        if (top is WindowBase window) window.PositionChanged += OnWindowMoved;
        AppServices.Dialogs.PropertyChanged += OnDialogsChanged;
        TextScale.Follow(ScreenOf(top));
        if (_navigation.CurrentPage is null) StartLayout(top);
        else FitLayout();
        TextScale.Changed += OnTextScaled;
    }

    private void UnfollowSize(TopLevel top)
    {
        top.PropertyChanged -= OnTopLevelChanged;
        if (top is WindowBase window) window.PositionChanged -= OnWindowMoved;
        AppServices.Dialogs.PropertyChanged -= OnDialogsChanged;
        TextScale.Changed -= OnTextScaled;
    }

    private void OnTopLevelChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != TopLevel.ClientSizeProperty) return;

        TextScale.Follow(ScreenOf((TopLevel)sender!));
        FitLayout();
    }

    /// <summary>끄는 동안 자리마다 불리므로 한가할 때 한 번만 본다.</summary>
    private void OnWindowMoved(object? sender, PixelPointEventArgs e)
    {
        if (_moveSeen) return;

        _moveSeen = true;
        Dispatcher.UIThread.Post(() =>
        {
            _moveSeen = false;
            if (_topLevel is not null) TextScale.Follow(ScreenOf(_topLevel));
        }, DispatcherPriority.Background);
    }

    /// <summary>터치 기기는 앱 창의 크기, PC 는 창이 놓인 모니터의 크기(창을 줄인다고 글자가 작아지지 않게).</summary>
    private static Size ScreenOf(TopLevel top)
    {
        if (PlatformInfo.ShortSide is { } side) return new Size(side, side);

        var window = top.ClientSize;
        if (PlatformInfo.IsTouch || top.Screens?.ScreenFromTopLevel(top) is not { } screen) return window;

        var monitor = screen.Bounds.Size.ToSize(screen.Scaling);
        return new Size(Math.Max(monitor.Width, window.Width), Math.Max(monitor.Height, window.Height));
    }

    /// <summary>글자 크기 — Ctrl+= 크게 · Ctrl+- 작게 · Ctrl+0 보통. 설정 화면에서는 그 화면의 칸으로, 콘솔에서는 그 화면이 바꾼다.</summary>
    private async void OnTextSizeKey(object? sender, KeyEventArgs e)
    {
        if ((e.KeyModifiers & ~KeyModifiers.Shift) != AppKeys.Command // "Ctrl++" 는 Shift 와 함께 눌린다
            || _navigation.CurrentPage is IOwnsTouchDrag or ContentPage { Content: AppSettingsPage })
            return;

        var percent = e.Key switch
        {
            Key.OemPlus or Key.Add => TextScale.UserPercent + AppSettings.TextPercentStep,
            Key.OemMinus or Key.Subtract => TextScale.UserPercent - AppSettings.TextPercentStep,
            Key.D0 or Key.NumPad0 => AppSettings.DefaultTextPercent,
            _ => 0
        };
        if (percent == 0) return;

        e.Handled = true;
        percent = Math.Clamp(percent, AppSettings.MinTextPercent, AppSettings.MaxTextPercent);
        TextScale.UserPercent = percent;
        AppServices.Dialogs.Toast(L.T("Disp_TextPercent", percent));
        try
        {
            await new AppSettingsStore().UpdateAsync(settings => settings with { TextPercent = percent });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"text size not saved: {ex.Message}");
        }
    }
}
