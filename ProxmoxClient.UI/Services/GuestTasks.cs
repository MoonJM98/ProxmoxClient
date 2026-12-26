using Avalonia.Controls;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Guest.Tabs;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Services;

/// <summary>서버 작업 전 묻는 확인 대화상자 내용.</summary>
public sealed record Confirmation(string Title, string Message, string ConfirmText, bool Destructive = false);

/// <summary>
///     휴대폰 목록·상세가 함께 쓰는 게스트 작업 — 늘 먼저 묻고, 도는 동안 그 게스트에만 진행 표시
///     (<see cref="PveResource.RunningTask" />)를 붙인다. 끝난 결과는 <see cref="TaskTracker" /> 가 알린다.
/// </summary>
public static class GuestTasks
{
    private static readonly GuestPowerAction[] CommonPower =
    [
        GuestPowerAction.Start, GuestPowerAction.Resume, GuestPowerAction.Shutdown, GuestPowerAction.Reboot,
        GuestPowerAction.Stop
    ];

    private static readonly GuestPowerAction[] RarePower =
        [GuestPowerAction.Suspend, GuestPowerAction.Hibernate, GuestPowerAction.Reset];

    /// <summary>지금 상태에서 자주 쓰는 전원 작업 — 많아야 셋.</summary>
    public static IReadOnlyList<GuestPowerAction> Common(ServerSession session, PveResource guest)
    {
        return Available(session, guest, CommonPower);
    }

    /// <summary>가끔 쓰는 전원 작업 — '더 보기' 에 넣는다.</summary>
    public static IReadOnlyList<GuestPowerAction> Rare(ServerSession session, PveResource guest)
    {
        return Available(session, guest, RarePower);
    }

    private static List<GuestPowerAction> Available(ServerSession session, PveResource guest, GuestPowerAction[] actions)
    {
        return [.. actions.Where(action => GuestPower.IsAllowed(session, guest, action))];
    }

    public static string Title(PveResource guest)
    {
        return $"{guest.VmId} · {guest.Name}";
    }

    /// <summary>"종료 중…" — 줄에서 VM·CT 를 이미 보이므로 작업 이름만.</summary>
    public static string Doing(PveTask task)
    {
        if (GuestPower.ActionOf(task.Type) is var power and not GuestPowerAction.None) return GuestPower.Doing(power);

        var name = TaskTypes.Name(task.Type);
        if (name.StartsWith("VM ", StringComparison.Ordinal) || name.StartsWith("CT ", StringComparison.Ordinal))
            name = name[3..];
        return L.T("Phone_Doing", char.ToUpper(name[0]) + name[1..]);
    }

    /// <summary>운영체제가 답할 때까지 기다리는 작업인가 — 답이 없으면 강제 정지로 끊는다.</summary>
    public static bool CanForceStop(PveTask? task)
    {
        return task is { Upid.Length: > 0, Type: "qmshutdown" or "vzshutdown" or "qmreboot" or "vzreboot" };
    }

    public static Task RunPowerAsync(ServerSession session, PveResource guest, GuestPowerAction action)
    {
        var running = GuestPower.ActionOf(guest.RunningTask?.Type);
        return RunAsync(session, guest, TaskType(guest, action), GuestPowerRules.Label(action),
            () => GuestPower.ConfirmAsync(session, guest, action, running), () => GuestPower.RequestAsync(session.Api, guest, action),
            action == GuestPowerAction.Stop);
    }

    /// <summary>
    ///     확인을 받고 작업을 시작해 끝날 때까지 기다린다. 이 게스트에 다른 작업이 진행 중이면 시작하지 않는다
    ///     (다른 게스트의 작업은 막지 않는다).
    /// </summary>
    /// <param name="type">서버가 답하기 전에 보일 작업 종류(qmshutdown 등).</param>
    public static Task RunAsync(ServerSession session, PveResource guest, string type, Confirmation confirmation,
        Func<Task<string>> start)
    {
        return RunAsync(session, guest, type, confirmation.Title, () => AppServices.Dialogs.ConfirmAsync(confirmation.Title,
            confirmation.Message, confirmation.ConfirmText, confirmation.Destructive), start, false);
    }

    /// <param name="overWaiting">끝나지 않는 종료·재부팅은 멈추고 시작한다(강제 정지).</param>
    private static async Task RunAsync(ServerSession session, PveResource guest, string type, string title,
        Func<Task<bool>> confirm, Func<Task<string>> start, bool overWaiting)
    {
        bool IsBlocked()
        {
            if (guest.RunningTask is not { } task || (overWaiting && CanForceStop(task))) return false;

            AppServices.Dialogs.Toast(L.T("Phone_Busy", TaskTypes.Describe(task)));
            return true;
        }

        if (IsBlocked()) return;
        if (!await confirm()) return;
        if (IsBlocked()) return; // 확인을 기다리는 사이 다른 작업이 시작됨

        var pending = new PveTask { Type = type, Node = guest.Node, Id = guest.VmId.ToString(), Status = "running", StartTimeUtc = DateTime.UtcNow };
        guest.RunningTask = pending;
        using var flow = WriteConfirmation.Begin(title, confirmed: true);
        try
        {
            var upid = await start();
            if (upid.StartsWith("UPID:", StringComparison.Ordinal)) await session.Tasks.WaitAsync(upid);
            else AppServices.Dialogs.Toast(L.T("Task_Done", title));
        }
        catch (OperationCanceledException)
        {
            // 연결이 닫혔다
        }
        catch (Exception ex)
        {
            await AppServices.Dialogs.AlertAsync(L.T("Task_FailedTitle"), ErrorText.Describe(ex));
        }
        finally
        {
            // 강제 정지를 시작하지 못했으면 돌던 종료를 다시 보인다
            if (ReferenceEquals(guest.RunningTask, pending)) guest.RunningTask = session.Tasks.RunningFor(guest.VmId);
        }
    }

    /// <summary>화면이 보이는 동안 이 앱이 게스트에 건 작업(백업·복제·이전 등)이 시작되거나 끝날 때마다 부른다.</summary>
    public static void Watch(Control view, TaskTracker tasks, PveResource guest, Action<PveTask> changed)
    {
        void OnChanged(PveTask task)
        {
            if (task.Id == guest.VmId.ToString()) changed(task);
        }

        view.AttachedToVisualTree += (_, _) => tasks.Changed += OnChanged;
        view.DetachedFromVisualTree += (_, _) => tasks.Changed -= OnChanged;
    }

    /// <summary>즐겨찾기한 게스트는 목록 맨 위에 온다.</summary>
    public static void ToggleFavorite(ServerSession session, PveResource guest)
    {
        guest.IsFavorite = !guest.IsFavorite;
        GuestListStore.Update(session.Profile.Id, memory => memory with
        {
            Favorites = guest.IsFavorite
                ? [.. memory.Favorites.Union([guest.VmId])]
                : [.. memory.Favorites.Where(id => id != guest.VmId)]
        });
    }

    public static string FavoriteText(PveResource guest)
    {
        return L.T(guest.IsFavorite ? "Phone_Unfavorite" : "Phone_Favorite");
    }

    /// <summary>목록 줄의 ⋯·길게 누르기 — 상세에 들어가지 않고 지금 상태에 맞는 작업을 고른다.</summary>
    public static async Task ShowMenuAsync(ServerSession session, PveResource guest)
    {
        var task = guest.RunningTask;
        var actions = new List<SheetAction>();

        void AddPower(GuestPowerAction action, bool primary = false) => actions.Add(PhoneSheet.Action(GuestPower.Label(guest, action),
            GuestPower.IconKey(action), () => RunPowerAsync(session, guest, action), primary, GuestPower.IsForced(action)));

        if (task is null)
            foreach (var action in Common(session, guest))
                AddPower(action, action is GuestPowerAction.Start or GuestPowerAction.Resume);
        else if (CanForceStop(task)) AddPower(GuestPowerAction.Stop);

        if (CanOpenConsole(session, guest))
            actions.Add(PhoneSheet.Action(L.T("Console_Open"), "IconMonitor",
                () => ConsoleLauncher.OpenGuestAsync(session, guest), true));
        if (task is null && session.Permissions.CanSnapshot && !guest.IsTemplate)
            actions.Add(PhoneSheet.Action(L.T("Shell_TakeSnapshot"), "IconCamera",
                () => SnapshotForm.ShowAsync(session.Api, guest)) with { WhyNot = SnapshotForm.WhyNotAsync(session, guest) });
        if (task is null && session.Permissions.CanBackup)
            actions.Add(PhoneSheet.Action(L.T("Shell_BackupNow"), "IconArchive", () => BackupNow.ShowAsync(session.Api, guest)));
        if (task is { Upid.Length: > 0 })
            actions.Add(PhoneSheet.Action(L.T("TaskNotice_OpenLog"), "IconList",
                () => AppServices.Navigator.PushAsync(new TaskLogViewModel(session.Api, task))));
        actions.Add(PhoneSheet.Action(L.T("Phone_Details"), "IconInfo",
            () => AppServices.Navigator.PushAsync(new GuestDetailViewModel(session, guest))));
        actions.Add(PhoneSheet.Action(FavoriteText(guest), "IconStar", () =>
        {
            ToggleFavorite(session, guest);
            return Task.CompletedTask;
        }));
        actions.Add(PhoneSheet.Action(L.T("Main2_CopyName"), "IconCopy", () => ClipboardHelper.SetTextAsync(guest.Name)));

        await PhoneSheet.ChooseAsync(Title(guest), actions, task is null ? StatusNames.Guest(guest.Status, guest.Lock) : Doing(task),
            task is null ? StatusNames.ResourceLevel(guest.Status) : StatusLevel.Busy);
    }

    /// <summary>꺼져 있어도 열 수 있다 — 콘솔 화면에서 켠다. 템플릿은 켤 수 없다.</summary>
    public static bool CanOpenConsole(ServerSession session, PveResource guest)
    {
        return session.Permissions.CanConsole && !guest.IsTemplate;
    }

    /// <summary>서버가 쓰는 작업 이름 — VM 은 qm…, CT 는 vz….</summary>
    public static string TaskType(PveResource guest, string name)
    {
        return (guest.Kind == ResourceKind.Qemu ? "qm" : "vz") + name;
    }

    private static string TaskType(PveResource guest, GuestPowerAction action)
    {
        return TaskType(guest, action switch
        {
            // PVE 는 일시정지를 qmpause, 최대 절전을 qmsuspend 라고 부른다
            GuestPowerAction.Suspend => "pause",
            GuestPowerAction.Hibernate => "suspend",
            _ => action.ToString().ToLowerInvariant()
        });
    }
}
