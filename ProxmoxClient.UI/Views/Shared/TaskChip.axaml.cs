using Avalonia.Controls;
using ProxmoxClient.UI.Services;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>서버의 작업 상태 한 줄(<see cref="RecentTasks" />).</summary>
public partial class TaskChip : Button
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    public TaskChip()
    {
        InitializeComponent();
    }

    protected override Type StyleKeyOverride => typeof(Button);

    /// <summary>
    ///     관리 창에 두는 것 — 누르면 목록을 시트로 연다. 보이는 동안 스스로 읽는다
    ///     (메인 화면은 뒤에 깔리면 새로 고침을 멈추므로 요청이 겹치지 않는다).
    /// </summary>
    public static TaskChip ForWindow(ServerSession session)
    {
        var chip = new TaskChip { DataContext = session.RecentTasks };
        var refresher = new PeriodicRefresher(RefreshInterval, session.RecentTasks.RefreshAsync);
        chip.AttachedToVisualTree += (_, _) =>
        {
            refresher.Start();
            _ = refresher.RefreshNowAsync();
        };
        chip.DetachedFromVisualTree += (_, _) => refresher.Stop();
        chip.Click += async (_, _) =>
        {
            await AppServices.Dialogs.ShowSheetAsync(new RecentTasksSheet(session));
            session.RecentTasks.MarkSeen(session.RecentTasks.Items);
        };
        return chip;
    }
}
