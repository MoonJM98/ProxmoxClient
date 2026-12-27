using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.UI.Services;

/// <summary>메인 화면 공용 부품 — 주기 새로 고침의 겹침 방지, 진행 표시 취소, 세션 만료 문구.</summary>
public static class MainScreensTests
{
    /// <summary>화면 진입·당겨서 새로 고침이 주기 새로 고침과 겹쳐 돌지 않는다(작업 로그 줄 중복의 원인).</summary>
    public static void RefreshNowNeverOverlaps(Checker c)
    {
        var running = 0;
        var maxRunning = 0;
        var calls = 0;
        var gates = new List<TaskCompletionSource>();

        async Task Refresh()
        {
            calls++;
            running++;
            maxRunning = Math.Max(maxRunning, running);
            var gate = new TaskCompletionSource();
            lock (gates) gates.Add(gate);
            await gate.Task;
            running--;
        }

        using var refresher = new PeriodicRefresher(TimeSpan.FromHours(1), Refresh);
        var first = refresher.RefreshNowAsync();
        var second = refresher.RefreshNowAsync(); // 첫 번째가 도는 중 — 기다렸다가 한 번 더
        var third = refresher.RefreshNowAsync(); // 두 번째와 같이 기다린다(세 번 돌지 않음)
        c.Equal(1, calls, "도는 중에는 새로 시작하지 않는다");

        lock (gates) gates[0].SetResult();
        // 화면 스레드가 없는 검사라 이어지는 일이 다른 스레드에서 돌 수 있다 — 잠깐 기다린다
        SpinWait.SpinUntil(() => Volatile.Read(ref calls) == 2, 2000);
        c.Is(first.IsCompleted, "첫 새로 고침 끝");
        c.Equal(2, calls, "기다리던 요청은 끝난 뒤 한 번 더 돈다");
        lock (gates) gates[1].SetResult();
        Task.WhenAll(second, third).GetAwaiter().GetResult();
        c.Equal(2, calls, "기다리던 두 요청이 한 번으로 합쳐진다");
        c.Equal(1, maxRunning, "동시에 둘 이상 돌지 않는다");
    }

    /// <summary>도는 것이 막 끝나고 기다리던 요청은 아직 깨어나지 않은 순간 — 이때 온 요청도 그 뒤에 시작한 새로 고침이 답한다.</summary>
    public static void RefreshNowJustAfter(Checker c)
    {
        var previous = SynchronizationContext.Current;
        var screen = new QueuedContext();
        SynchronizationContext.SetSynchronizationContext(screen);
        try
        {
            var runs = new List<TaskCompletionSource>();
            using var refresher = new PeriodicRefresher(TimeSpan.FromHours(1), () =>
            {
                runs.Add(new TaskCompletionSource());
                return runs[^1].Task;
            });
            _ = refresher.RefreshNowAsync();
            _ = refresher.RefreshNowAsync(); // 기다린다
            runs[0].SetResult();
            _ = refresher.RefreshNowAsync();
            var before = runs.Count;
            var last = refresher.RefreshNowAsync();
            screen.Run();
            runs[^1].SetResult();
            screen.Run();
            c.Is(last.IsCompleted, "끝난다");
            c.Is(runs.Count > before, "요청한 뒤에 시작한 새로 고침이 답한다", $"요청할 때 {before}번째, 답한 것 {runs.Count}번째");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>화면 스레드 흉내 — 이어지는 일을 모아 두었다가 부를 때 돌린다.</summary>
    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Run, object? State)> _jobs = new();

        public override void Post(SendOrPostCallback d, object? state) => _jobs.Enqueue((d, state));

        public void Run()
        {
            while (_jobs.TryDequeue(out var job)) job.Run(job.State);
        }
    }

    /// <summary>진행 표시의 취소 — 단추·뒤로 가기가 취소를 한 번만 부르고, 겹친 진행 표시는 바깥 것의 취소로 돌아간다.</summary>
    public static void BusyCancel(Checker c)
    {
        var dialogs = new DialogService();
        var cancelled = 0;
        var outer = dialogs.ShowBusy("연결 중", () => cancelled++);
        c.Is(dialogs.IsBusyVisible && dialogs.CanCancelBusy, "취소할 수 있는 진행 표시");

        var inner = dialogs.ShowBusy("다른 작업");
        c.Is(!dialogs.CanCancelBusy, "안쪽(취소 없는) 진행 표시가 보이는 동안 취소 단추 없음");
        c.Is(dialogs.HandleBack(), "진행 중 뒤로 가기는 화면을 넘기지 않는다");
        c.Equal(0, cancelled, "취소 없는 진행 표시에서는 취소하지 않음");
        inner.Dispose();
        c.Equal("연결 중", dialogs.BusyText, "안쪽이 닫히면 바깥 문구로");
        c.Is(dialogs.CanCancelBusy, "바깥 취소 단추가 다시 보인다");

        c.Is(dialogs.HandleBack(), "뒤로 가기 처리");
        c.Equal(1, cancelled, "뒤로 가기가 취소를 부른다");
        c.Is(!dialogs.CanCancelBusy, "취소 뒤 단추 숨김(두 번 부르지 않게)");
        dialogs.CancelBusyCommand.Execute(null);
        c.Equal(1, cancelled, "두 번째 취소는 무시");
        outer.Dispose();
        c.Is(!dialogs.IsBusyVisible && !dialogs.HandleBack(), "진행 표시가 닫히면 뒤로 가기는 화면으로 넘어간다");
    }

    /// <summary>멈춘 작업은 실패가 아니지만, 결과를 못 남기고 죽은 작업은 실패다. 꺼진 노드의 저장소는 문제로 세지 않는다.</summary>
    public static void Problems(Checker c)
    {
        c.Equal(StatusLevel.Neutral, StatusNames.TaskLevel("received interrupt"), "누군가 멈춤");
        c.Equal(StatusLevel.Error, StatusNames.TaskLevel("unexpected status"), "결과 없이 끝남");

        PveNode[] nodes = [new() { Node = "pve1", Status = "online" }, new() { Node = "pve2", Status = "offline" }];
        PveStorage[] storages =
        [
            new() { Id = "a", Storage = "a", Node = "pve1", Status = "unknown" }, new() { Id = "b", Storage = "b", Node = "pve2", Status = "unknown" }
        ];
        var problems = ClusterTotals.From([], nodes, storages, 0).Problems;
        c.Is(problems.Count == 2 && problems.Any(p => p.Target == storages[0]) && problems.All(p => p.Target != storages[1]),
            "꺼진 노드 하나와 켜진 노드의 저장소 하나", string.Join(" / ", problems.Select(p => p.Text)));

        string[] states = ["running", "stopped", "paused", "unknown", "unknown"];
        var totals = ClusterTotals.From([.. states.Select(status => new PveResource { Status = status }), new() { Status = "unknown", IsTemplate = true }], [], [], 0);
        c.Equal((1, 1, 1, 2, 1), (totals.Running, totals.Stopped, totals.Halted, totals.Unknown, totals.Templates), "꺼진 노드의 게스트는 멈춘 것이 아니다");
    }

    /// <summary>노드가 많아 그 뒤에 끝난 작업이 100개를 넘어도, 몇 시간째 도는 백업과 실패가 목록과 배지에 남는다.</summary>
    public static void ManyRecentTasks(Checker c)
    {
        using var session = Session(AuthMode.Password);
        var now = DateTime.UtcNow;
        var tasks = Enumerable.Range(1, 120).Select(i => new PveTask { Upid = $"새것{i}", Type = "qmstart", Status = "OK", StartTimeUtc = now.AddMinutes(-i) }).ToList();
        tasks.Add(new PveTask { Upid = "도는 것", Type = "vzdump", Status = "running", StartTimeUtc = now.AddHours(-5) });
        tasks.Add(new PveTask { Upid = "실패", Type = "vzdump", Status = "job errors", StartTimeUtc = now.AddHours(-6) });
        var recent = session.RecentTasks;
        recent.Apply(tasks);
        c.Equal((1, 1), (recent.RunningCount, recent.FailedCount), "진행 중 1 · 실패 1");
        c.Equal(tasks.Count, recent.Items.Count, "서버가 준 것을 모두 보인다");
    }

    /// <summary>API 토큰 세션이 거부되면 비밀번호 세션과 다른 안내(토큰 확인)를 보인다.</summary>
    public static void ExpiryTextByAuthMode(Checker c)
    {
        using var password = Session(AuthMode.Password);
        using var token = Session(AuthMode.ApiToken);
        c.Is(password.ExpiryText() != token.ExpiryText(), "토큰·비밀번호 문구가 다르다", token.ExpiryText());
        c.Is(token.ExpiryText().Contains("lab"), "서버 이름이 들어간다", token.ExpiryText());
    }

    private static ServerSession Session(AuthMode mode)
    {
        var profile = new ConnectionProfile { Name = "lab", Host = "127.0.0.1", AuthMode = mode, ApiTokenId = "root@pam!t" };
        return new ServerSession(new ProxmoxApiClient(profile), profile, "9.0");
    }
}
