using Avalonia.Threading;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;

namespace ProxmoxClient.UI.Services;

/// <summary>
///     "서버 상태를 바꾸는 요청은 무조건 사용자 확인을 거친다"를 통신 계층에서 보장한다.
///     로그인할 때 <see cref="ProxmoxApiClient.WriteGuard" /> 에 <see cref="GuardAsync" /> 를 건다 —
///     GET 이 아닌 모든 요청은 보내기 직전에 여기를 지나고, 확인을 받지 않았으면 대화상자로 묻는다.
///     화면이 먼저 물어본 작업은 <see cref="Begin" />(confirmed: true) 안에서 실행해 두 번 묻지 않게 한다.
///     한 작업 흐름(Begin 범위) 안에서 한 번 확인하면 이어지는 요청은 다시 묻지 않는다.
/// </summary>
public static class WriteConfirmation
{
    private const int MaxChanges = 12;

    private static readonly AsyncLocal<Flow?> CurrentFlow = new();

    /// <summary>
    ///     서버 상태를 바꾸지 않는 POST — 콘솔 연결 표 발급만 한다(확인 없이 보낸다). rdpproxy 는 RDP 콘솔.
    /// </summary>
    private static readonly string[] NonChangingSuffixes = ["/vncproxy", "/termproxy", "/spiceproxy", "/rdpproxy"];

    /// <summary>작업 흐름을 시작한다. 반환값을 Dispose 하면 이전 흐름으로 돌아간다.</summary>
    /// <param name="description">확인 창에 보일 작업 이름(예: "사용자 추가").</param>
    /// <param name="confirmed">화면이 이미 확인을 받았으면 true.</param>
    /// <param name="changes">무엇이 바뀌는지 — 요청 방식(POST·PUT·DELETE)을 받아 보일 줄을 돌려준다.</param>
    public static IDisposable Begin(string? description, bool confirmed = false,
        Func<string, IReadOnlyList<string>>? changes = null)
    {
        var previous = CurrentFlow.Value;
        CurrentFlow.Value = new Flow(description, changes) { Confirmed = confirmed };
        return new Restore(previous);
    }

    public static async Task<bool> GuardAsync(WriteRequest request, CancellationToken ct)
    {
        var path = request.Path.Split('?')[0].TrimEnd('/');
        if (request.Method == "POST" && NonChangingSuffixes.Any(s => path.EndsWith(s, StringComparison.Ordinal)))
            return true;

        var flow = CurrentFlow.Value;
        if (flow is { Confirmed: true }) return true;

        var message = Describe(flow, request.Method);
        var destructive = request.Method == "DELETE";

        Task<bool> Ask()
        {
            return AppServices.Dialogs.ConfirmAsync(L.T("Write_ConfirmTitle"), message, L.T("Write_Apply"),
                destructive, $"{request.Method} /{path.TrimStart('/')}");
        }

        var ok = Dispatcher.UIThread.CheckAccess()
            ? await Ask()
            : await Dispatcher.UIThread.InvokeAsync(Ask);
        if (ok && flow is not null) flow.Confirmed = true;
        return ok;
    }

    /// <summary>작업 이름과 바뀌는 것 — 많으면 앞의 것만.</summary>
    private static string Describe(Flow? flow, string method)
    {
        var text = flow?.Description is { Length: > 0 } description
            ? L.T("Write_ConfirmTextNamed", description)
            : L.T("Write_ConfirmText");
        var changes = flow?.Changes?.Invoke(method) ?? [];
        if (changes.Count == 0) return text;

        var lines = string.Join('\n', changes.Take(MaxChanges));
        return changes.Count > MaxChanges
            ? $"{text}\n\n{lines}\n{L.T("Write_MoreChanges", changes.Count - MaxChanges)}"
            : $"{text}\n\n{lines}";
    }

    private sealed class Flow(string? description, Func<string, IReadOnlyList<string>>? changes)
    {
        public string? Description { get; } = description;

        public Func<string, IReadOnlyList<string>>? Changes { get; } = changes;

        public bool Confirmed { get; set; }
    }

    private sealed class Restore(Flow? previous) : IDisposable
    {
        public void Dispose()
        {
            CurrentFlow.Value = previous;
        }
    }
}
