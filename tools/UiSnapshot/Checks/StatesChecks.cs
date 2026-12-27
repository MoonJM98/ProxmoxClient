using Avalonia;
using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Controls;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>느리거나 잠깐 답하지 못하는 서버 — 읽는 중·읽지 못함·저장 중이 보이고, 서버가 돌아오면 멈춘 채 남는 것이 없다.</summary>
public static class StatesChecks
{
    private const string Refusal = "got timeout";
    private const string Storages = @"GET /cluster/resources\?type=storage";
    private const string Config = "GET /nodes/pve1/qemu/100/(config|pending)";
    private const string Snapshots = "GET /nodes/pve1/qemu/100/snapshot";

    public static async Task RunAsync(CheckContext c)
    {
        c.WaitFor(() => c.Cluster.Guests.Any());
        await BackupNowAsync(c);
        await GuestAsync(c);
        await NodeTimeAsync(c);
        await LostAsync(c);
    }

    /// <summary>서버가 그 요청을 거절한다 — 비우면 다시 답한다.</summary>
    private static void Fail(CheckContext c, params string[] asked) => c.Fake("down=" + Uri.EscapeDataString(string.Join('|', asked)));

    // ------------------------------------------------------------ 읽지 못함

    /// <summary>[지금 백업] — 저장소를 읽지 못했으면 그렇게 말하고, 다시 시도하거나 탭을 다시 열면 읽는다.</summary>
    private static async Task BackupNowAsync(CheckContext c)
    {
        var unread = L.T("Bk_StoragesUnread", string.Empty);
        Fail(c, Storages);
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Now");
        c.WaitFor(() => Shows(c, Refusal));
        c.Pump(300);
        c.Shot("backup-unread");
        var retry = Retry(c);
        c.Check("백업할 저장소를 읽지 못함", "무엇을 읽지 못했는지와 [다시 시도] — 누르지 않은 시작이 실패했다고 하지 않음", Errors(c),
            Shows(c, unread) && !Shows(c, L.T("BackupWindow_M04", string.Empty)) && retry is not null && !Start().IsEffectivelyEnabled);

        Fail(c);
        if (retry is not null) ClickAt(c, retry);
        c.WaitFor(() => Start().IsEffectivelyEnabled, 3000);
        c.Shot("backup-retried");
        c.Check("[다시 시도]", "저장소가 채워지고 시작할 수 있음", $"저장소 {Combo(c, "BackupWindow_03").ItemCount}개 · 시작 {Start().IsEffectivelyEnabled} · {Errors(c)}",
            Combo(c, "BackupWindow_03").ItemCount > 0 && Start().IsEffectivelyEnabled && !Shows(c, Refusal));
        await BackAsync(c);

        Fail(c, Storages);
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Now");
        c.WaitFor(() => Shows(c, Refusal));
        Fail(c);
        ClickAt(c, SubTabs(c).First());
        Click(c, "BackupList_Now");
        c.WaitFor(() => Start().IsEffectivelyEnabled, 3000);
        c.Check("읽지 못한 탭을 다시 엶", "다시 읽음", $"시작 {Start().IsEffectivelyEnabled} · {Errors(c)}", Start().IsEffectivelyEnabled && !Shows(c, Refusal));
        await BackAsync(c);

        Button Start() => Visible<Button>(c).First(b => LabelOf(b) == L.T("BackupWindow_12"));
    }

    /// <summary>게스트 요약(휴대폰은 상세) — 열 때 읽지 못한 메모·마지막 백업·스냅숏을 서버가 돌아온 뒤 저절로 다시 읽는다.</summary>
    private static async Task GuestAsync(CheckContext c)
    {
        const string memo = "웹 서버 (프로덕션)";
        FakeConfig(c, 100, "description=" + memo);
        Fail(c, Storages, Config, Snapshots);
        if (c.Desktop) await OpenAsync(c, 100, "summary");
        else await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
        c.WaitFor(() => HasText(c, "Common_Unknown"));
        c.Pump(500);
        c.Shot("guest-unread");
        c.Check("게스트의 메모·마지막 백업을 읽지 못함", "메모 자리에 까닭, 마지막 백업은 모른다는 말", $"{HasText(c, "NodeTab_Notes")} · {Errors(c)}",
            HasText(c, "NodeTab_Notes") && Shows(c, Refusal) && !HasMemo() && (!c.Desktop || Retry(c) is not null));

        Fail(c);
        TablesChecks.RunTimers(c, 7000); // 다음 주기까지
        c.WaitFor(() => !HasText(c, "Common_Unknown") && HasMemo(), 3000);
        c.Shot("guest-recovered");
        c.Check("서버가 돌아오면", "메모와 마지막 백업이 나옴", $"메모 {HasMemo()} · 백업 모름 {HasText(c, "Common_Unknown")} · {Errors(c)}",
            HasMemo() && !HasText(c, "Common_Unknown") && !Shows(c, Refusal));
        await BackAsync(c);

        bool HasMemo() => Visible<MarkdownView>(c).Any(view => view.Text == memo);
    }

    private static async Task NodeTimeAsync(CheckContext c)
    {
        Fail(c, "GET /nodes/pve1/time");
        await OpenNodeAsync(c, "pve1", "NodeTab_Time");
        c.WaitFor(() => Shows(c, Refusal));
        c.Shot("time-unread");
        var retry = Retry(c);
        c.Check("노드 시간을 읽지 못함", "까닭과 [다시 시도]", Errors(c), Shows(c, Refusal) && retry is not null);

        Fail(c);
        if (retry is not null) ClickAt(c, retry);
        c.WaitFor(() => HasText(c, "Nd_ServerTime"), 3000);
        c.Shot("time-retried");
        c.Check("[다시 시도]", "시간이 나오고 오류 글은 사라짐", $"{HasText(c, "Nd_ServerTime")} · {Errors(c)}", HasText(c, "Nd_ServerTime") && !Shows(c, Refusal));
        await BackAsync(c);
        if (!c.Desktop) await BackAsync(c);
    }

    /// <summary>보던 중에 서버가 끊김 — 첫 화면에서 바로 알 수 있고, 휴대폰 상세는 언제 읽은 값인지도 적는다.</summary>
    private static async Task LostAsync(CheckContext c)
    {
        if (c.Desktop)
        {
            await OpenAsync(c, 100, "summary");
            c.WaitFor(() => HasText(c, "Guest2_LastBackupLabel"));
            c.Pump(500);
            Fail(c, ".*");
            TablesChecks.RunTimers(c, 7000);
            c.WaitFor(() => Shows(c, Refusal));
            c.Shot("guest-lost");
            var (error, state) = (Top(t => t.Text?.Contains(Refusal) == true), Top(t => t.Text == L.T("MainWindow_42")));
            c.Check("게스트 요약을 보던 중 끊김", "내용보다 위에 까닭", $"까닭 {error:0} · 상태 카드 {state:0}", error < state);
        }
        else
        {
            var guest = new GuestDetailViewModel(c.Session, Guest(c, 100));
            await c.Wait(AppServices.Navigator.PushAsync(guest));
            await LostDetailAsync("guest-lost", guest.ReloadCommand.ExecuteAsync);
            await BackAsync(c);
            var node = new NodeDetailViewModel(c.Session, c.Cluster.Nodes.First(n => n.Node == "pve1"), []);
            await c.Wait(AppServices.Navigator.PushAsync(node));
            await LostDetailAsync("node-lost", node.ReloadCommand.ExecuteAsync);
        }

        Fail(c);
        await BackAsync(c);

        async Task LostDetailAsync(string shot, Func<object?, Task> reload)
        {
            c.Pump(500);
            Fail(c, ".*");
            await c.Wait(reload(null));
            c.Pump(300);
            c.Shot(shot);
            var banner = TextBlocks(c).FirstOrDefault(t => t.Text?.Contains(Refusal) == true)?.Text;
            c.Check($"상세를 보던 중 끊김({shot})", "까닭과 몇 시에 읽은 내용인지", $"{banner}", banner?.Contains(L.T("Phone_LoadedAt", string.Empty)) == true);
            Fail(c);
        }

        double Top(Func<TextBlock, bool> match) => TextBlocks(c).Where(match).Select(t => t.TranslatePoint(default, TopLevel.GetTopLevel(t)!)!.Value.Y).FirstOrDefault(double.PositiveInfinity);
    }

    // ------------------------------------------------------------ 도우미

    private static Button? Retry(CheckContext c) => Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T("Tables_Retry"));

    /// <summary>지금 화면에서 서버가 거절했다는 글들.</summary>
    private static string Errors(CheckContext c) => string.Join(" / ", TextBlocks(c).Where(t => t.Text?.Contains(Refusal) == true).Select(t => t.Text));
}
