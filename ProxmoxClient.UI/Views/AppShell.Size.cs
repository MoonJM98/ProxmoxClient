using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;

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
    }

    private void UnfollowSize(TopLevel top)
    {
        top.PropertyChanged -= OnTopLevelChanged;
        if (top is WindowBase window) window.PositionChanged -= OnWindowMoved;
        AppServices.Dialogs.PropertyChanged -= OnDialogsChanged;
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
}
