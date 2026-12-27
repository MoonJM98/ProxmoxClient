using Avalonia.Controls;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>올리거나 받는 파일의 취소 — 창을 닫으면 멈추므로, 닫기 전에 무엇이 멈추는지 여기서 본다.</summary>
internal sealed class FileTransfer : CancellationTokenSource
{
    /// <summary>멈추기를 기다리는 시간 — 답하지 않는 서버 때문에 창이 닫히지 않으면 안 된다.</summary>
    private const int StopTimeoutMs = 2000;

    private static readonly List<FileTransfer> Running = [];

    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _name;
    private readonly Window? _window;

    /// <param name="window">진행이 보이는 창(모바일은 null).</param>
    public FileTransfer(IReadOnlyList<string> names, Window? window)
    {
        _name = names.Count > 1 ? $"{names[0]} {L.T("Transfer_More", names.Count - 1)}" : names[0];
        _window = window;
        Running.Add(this);
    }

    /// <summary>이 창들에서 올리거나 받는 것.</summary>
    public static List<string> In(IReadOnlyCollection<Window?> windows)
    {
        return [.. Running.Where(t => windows.Contains(t._window)).Select(t => t._name)];
    }

    /// <summary>이 창들의 것을 멈추고, 받다 만 파일을 지우는 일까지 끝나기를 기다린다.</summary>
    public static Task StopAsync(IReadOnlyCollection<Window?> windows)
    {
        var stopping = Running.FindAll(t => windows.Contains(t._window));
        stopping.ForEach(t => t.Cancel());
        return Task.WhenAny(Task.WhenAll(stopping.Select(t => t._ended.Task)), Task.Delay(StopTimeoutMs));
    }

    protected override void Dispose(bool disposing)
    {
        Running.Remove(this);
        _ended.TrySetResult();
        base.Dispose(disposing);
    }
}
