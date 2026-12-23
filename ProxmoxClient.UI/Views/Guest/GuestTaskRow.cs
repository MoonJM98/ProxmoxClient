using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Guest;

/// <summary>이 앱이 게스트에 건 작업(백업·복제·이전 등)을 화면이 보이는 동안 지켜본다.</summary>
internal static class GuestTasks
{
    /// <summary>작업이 시작되거나 끝날 때마다 부른다.</summary>
    public static void Watch(Control view, TaskTracker tasks, PveResource guest, Action<PveTask> changed)
    {
        void OnChanged(PveTask task)
        {
            if (task.Id == guest.VmId.ToString(CultureInfo.InvariantCulture)) changed(task);
        }

        view.AttachedToVisualTree += (_, _) => tasks.Changed += OnChanged;
        view.DetachedFromVisualTree += (_, _) => tasks.Changed -= OnChanged;
    }
}

/// <summary>게스트에 걸린 작업 한 줄 — 진행 중이면 막대와 함께, 끝나면 결과(실패면 까닭)를 보인다. 걸린 작업이 없으면 자리를 차지하지 않는다.</summary>
internal sealed class GuestTaskRow : UserControl
{
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Height = 3, MinWidth = 0 };
    private readonly Ellipse _dot = new() { Classes = { "dot" }, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _text = new()
    {
        TextWrapping = TextWrapping.Wrap, MaxLines = 5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };
    private PveTask? _task;

    public GuestTaskRow(ProxmoxApiClient api)
    {
        IsVisible = false;
        var log = ActionBar.IconButton(L.T("Guest2_TaskLog"), "IconList", this, iconOnly: true);
        log.Margin = new Thickness(8, 0, 0, 0);
        log.Click += (_, _) => TaskLogViewer.Show(api, _task!, this);

        var line = new DockPanel { Children = { _dot, log, _text } };
        DockPanel.SetDock(_dot, Dock.Left);
        DockPanel.SetDock(log, Dock.Right);
        Content = new Border { Classes = { "card" }, Padding = new Thickness(10, 8), Child = new StackPanel { Spacing = 6, Children = { line, _bar } } };
    }

    /// <summary>이 앱이 게스트에 거는 작업을 스스로 보인다.</summary>
    public GuestTaskRow(ServerSession session, PveResource guest) : this(session.Api)
    {
        GuestTasks.Watch(this, session.Tasks, guest, Show);
        AttachedToVisualTree += (_, _) =>
        {
            if (session.Tasks.RunningFor(guest.VmId) is { } running) Show(running);
            else if (_task is not null) Show(_task); // 화면을 떠난 사이 끝났다
        };
    }

    public void Show(PveTask task)
    {
        _task = task;
        var name = TaskTypes.Name(task.Type);
        _text.Text = task.IsRunning
            ? L.T("Guest2_TaskRunning", name)
            : $"{name} · {StatusNames.Task(task.Status)} · {Format.LocalTime(task.EndTimeUtc ?? DateTime.UtcNow)}";
        if (StatusNames.TaskLevel(task.Status) == StatusLevel.Error) _text.Text += "\n" + task.Status;
        _dot.Fill = MainConv.TaskBrush.Convert(task.Status, typeof(IBrush), null, CultureInfo.CurrentCulture) as IBrush;
        _bar.IsVisible = task.IsRunning;
        IsVisible = true;
    }
}
