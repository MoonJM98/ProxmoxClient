using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ProxmoxClient.Core.Settings;

namespace ProxmoxClient.UI.Platform;

/// <summary>PC 의 창을 지난번에 닫은 크기와 자리로 연다.</summary>
public static class WindowPlaces
{
    /// <summary>제목 줄의 높이 — 창의 크기에는 들어 있지 않다.</summary>
    private const double TitleBar = 32;

    /// <summary>창을 <paramref name="last" /> 자리에 놓고, 닫을 때의 자리를 <paramref name="keep" /> 로 설정에 적는다.</summary>
    public static void Remember(Window window, WindowPlace? last, Func<AppSettings, WindowPlace, AppSettings> keep)
    {
        if (last is not null) Restore(window, last);

        IDisposable? wait = null;
        window.PositionChanged += (_, _) => ReadSoon();
        window.Resized += (_, _) => ReadSoon();
        window.Closing += (_, _) =>
        {
            Read();
            if (last is not null) Save(settings => keep(settings, last));
        };

        // 최대화하면 상태보다 크기가 먼저 바뀐다 — 잠깐 기다려 상태를 보고 읽는다
        void ReadSoon()
        {
            wait?.Dispose();
            wait = DispatcherTimer.RunOnce(Read, TimeSpan.FromMilliseconds(300));
        }

        // 최소화·전체 화면은 다음에 그대로 열 상태가 아니다
        void Read()
        {
            if (window.WindowState == WindowState.Normal)
                last = new WindowPlace(window.ClientSize.Width, window.ClientSize.Height, window.Position.X, window.Position.Y, false);
            else if (window.WindowState == WindowState.Maximized)
                last = last is null ? null : last with { IsMaximized = true };
        }
    }

    /// <summary>모니터 하나에 다 들어오게 놓는다.</summary>
    public static void Put(Window window, Screen screen, PixelPoint at)
    {
        var (area, scaling) = (screen.WorkingArea, screen.Scaling);
        window.Width = Math.Min(window.Width, area.Width / scaling);
        window.Height = Math.Min(window.Height, area.Height / scaling - TitleBar);
        window.Position = new PixelPoint(
            Math.Clamp(at.X, area.X, area.Right - (int)(window.Width * scaling)),
            Math.Clamp(at.Y, area.Y, area.Bottom - (int)((window.Height + TitleBar) * scaling)));
    }

    /// <summary>모니터를 뗐거나 해상도가 줄었을 수 있다 — 가장 많이 걸친 모니터(없으면 주 모니터)의 보이는 곳에 놓는다.</summary>
    private static void Restore(Window window, WindowPlace place)
    {
        (window.Width, window.Height) = (place.Width, place.Height);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        if (window.Screens.All.OrderByDescending(screen => screen.IsPrimary).MaxBy(Shared) is { } best)
            Put(window, best, new PixelPoint(place.X, place.Y));
        if (place.IsMaximized) window.WindowState = WindowState.Maximized;

        double Shared(Screen screen)
        {
            var size = PixelSize.FromSize(new Size(place.Width, place.Height), screen.Scaling);
            var both = screen.WorkingArea.Intersect(new PixelRect(new PixelPoint(place.X, place.Y), size));
            return (double)both.Width * both.Height;
        }
    }

    private static void Save(Func<AppSettings, AppSettings> change)
    {
        try
        {
            new AppSettingsStore().UpdateAsync(change).GetAwaiter().GetResult(); // 기다리지 않으면 적기 전에 앱이 끝난다
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"window place not saved: {ex.Message}");
        }
    }
}
