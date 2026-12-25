using System.Diagnostics;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Storage;

/// <summary>보내거나 받은 양과 최근 몇 초의 속도를 한 줄로 적는다.</summary>
/// <param name="total">전체 크기 — 서버가 묶으면서 보내는 폴더처럼 모르면 null.</param>
internal sealed class TransferMeter(long? total)
{
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TextInterval = TimeSpan.FromMilliseconds(500);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<(TimeSpan At, long Done)> _recent = new();
    private TimeSpan _shownAt;

    /// <summary>비율 · 양 · 속도 · 남은 시간. 적은 지 얼마 안 됐으면(글자가 떨리지 않게) null.</summary>
    public string? Describe(long done)
    {
        var at = _clock.Elapsed;
        if (_recent.Count > 0 && at - _shownAt < TextInterval) return null;

        _shownAt = at;
        _recent.Enqueue((at, done));
        while (at - _recent.Peek().At > SpeedWindow) _recent.Dequeue();
        var (since, before) = _recent.Peek();
        var speed = at > since ? (done - before) / (at - since).TotalSeconds : 0;
        var text = total is { } all ? $"{Format.Percent(100.0 * done / all)} · {Format.UsedOf(done, all)}" : Format.Bytes(done);
        if (speed <= 0) return text;

        text += $" · {L.T("St_PerSecond", Format.Bytes((long)speed))}";
        return total is { } size ? $"{text} · {L.T("St_TimeLeft", TimeLeft((size - done) / speed))}" : text;
    }

    /// <summary>5초·1분 단위로 올린다 — 속도가 조금 흔들려도 글자가 따라 흔들리지 않게.</summary>
    private static string TimeLeft(double seconds)
    {
        var rounded = (long)Math.Ceiling(seconds / 5) * 5;
        return rounded < 60 ? Format.Duration(TimeSpan.FromSeconds(rounded)) : Format.Uptime(rounded + 59);
    }
}
