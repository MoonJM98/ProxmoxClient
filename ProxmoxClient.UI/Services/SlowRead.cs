namespace ProxmoxClient.UI.Services;

/// <summary>답이 늦는 서버 — 읽기가 1초를 넘긴 동안만 기다리는 중임을 알린다. 빨리 끝나면 아무것도 깜빡이지 않는다.</summary>
public static class SlowRead
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MinShown = TimeSpan.FromSeconds(0.5); // 1초를 갓 넘겨 끝나도 번쩍이지 않게

    /// <param name="read">지켜볼 읽기 — 실패는 부른 쪽이 받는다.</param>
    /// <param name="show">표시를 켜고 끈다.</param>
    public static async Task WatchAsync(Task read, Action<bool> show)
    {
        var late = Task.Delay(Patience);
        if (await Task.WhenAny(read, late) == late)
        {
            show(true);
            await Task.Delay(MinShown);
        }

        await read.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        show(false);
    }
}
