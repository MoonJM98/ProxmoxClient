using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>느리거나 잠깐 답하지 못하는 서버 — 읽는 중·읽지 못함·저장 중이 보이고, 서버가 돌아오면 멈춘 채 남는 것이 없다.</summary>
public static class StatesChecks
{
    private const string Refusal = "got timeout";
    private const string Storages = @"GET /cluster/resources\?type=storage";
    private const string Defaults = "GET /nodes/pve1/vzdump/defaults.*";
    private const string Config = "GET /nodes/pve1/qemu/100/(config|pending)";
    private const string Snapshots = "GET /nodes/pve1/qemu/100/snapshot";
    private const string Usage = @"GET /nodes/.*/rrddata\?.*";

    public static async Task RunAsync(CheckContext c)
    {
        c.WaitFor(() => c.Cluster.Guests.Any());
        await BackupNowAsync(c);
        await GuestAsync(c);
        await NodeTimeAsync(c);
        await LostAsync(c);
        await CopyableAsync(c);
        await SlowAsync(c);
        await GraphsAsync(c);
        await SavingAsync(c);
    }

    /// <summary>서버가 그 요청을 거절한다 — 비우면 다시 답한다.</summary>
    private static void Fail(CheckContext c, params string[] asked) => c.Fake("down=" + Uri.EscapeDataString(string.Join('|', asked)));

    /// <summary>서버가 그 요청에 답하지 않고 붙들고 있다 — 비우면 답한다.</summary>
    private static void Stall(CheckContext c, params string[] asked) => c.Fake("hold=" + Uri.EscapeDataString(string.Join('|', asked)));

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

        // [다시 시도]가 도는 사이 다른 탭에 다녀옴 — 한 번 더 읽으면 그사이 고른 것을 되돌린다
        Fail(c, Storages);
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Now");
        c.WaitFor(() => Shows(c, Refusal));
        Fail(c);
        Stall(c, Defaults);
        var asked = Asked("/vzdump/defaults ");
        ClickAt(c, Retry(c)!);
        ClickAt(c, SubTabs(c).First());
        Click(c, "BackupList_Now");
        c.Pump(500);
        Stall(c);
        c.WaitFor(() => Start().IsEffectivelyEnabled, 3000);
        c.Pump(500);
        asked = Asked("/vzdump/defaults ") - asked;
        c.Check("[다시 시도]가 도는 사이 다른 탭에 다녀옴", "한 번만 읽음", $"{asked}번 · 시작 {Start().IsEffectivelyEnabled}", asked == 1 && Start().IsEffectivelyEnabled);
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

    /// <summary>실패한 까닭은 찾아보거나 남에게 보내게 된다 — 어느 화면에 보이든 고르고 복사할 수 있는 글이다.</summary>
    private static async Task CopyableAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        (string Name, string Asked, Func<Task> Open)[] screens =
        [
            ("첫 화면", "GET /cluster/resources.*", ReloadAsync),
            ("작업 목록", "GET /cluster/tasks.*", async () =>
            {
                ShowSection(3);
                await ReloadAsync();
            }),
            ("데이터센터 요약", "GET /cluster/resources.*", () => OpenDatacenterAsync(c, "GuestTab_Summary")),
            ("데이터센터 Ceph", "GET /cluster/ceph/status", () => OpenDatacenterAsync(c, "DcTab_Ceph")),
            ("시스템 로그", "GET /nodes/pve1/(syslog|journal).*", () => OpenNodeAsync(c, "pve1", "NodeTab_Syslog")),
            ("hosts", "GET /nodes/pve1/hosts", () => OpenNodeAsync(c, "pve1", "NodeTab_Hosts")),
            ("노드 요약", "GET /nodes/pve1/status", () => OpenNodeAsync(c, "pve1", "GuestTab_Summary")),
            ("저장소 요약", "GET /nodes/pve1/storage/local/status", () => OpenStorageAsync(c, "local", "GuestTab_Summary")),
            ("하드웨어", Config, () => OpenAsync(c, 100, "hardware")),
            ("방화벽", "GET /nodes/pve1/qemu/100/firewall/options", () => OpenAsync(c, 100, "firewall")),
            ("파일", "(GET|POST) /nodes/pve1/qemu/100/agent.*", async () =>
            {
                await OpenAsync(c, 100, "files");
                Confirm(c); // 에이전트에 명령을 보내도 되는지
            }),
            ("복제", "GET /cluster/nextid.*", () => c.Wait(AppServices.Navigator.PushViewAsync("복제", new CloneWindow(c.Session.Api, Guest(c, 100))))),
            ("만들기 마법사", "POST /nodes/[^/]+/qemu", async () =>
            {
                await GuestChecks.OpenWizardAsync(c, "create-vm");
                GuestChecks.NextTo(c, "Wz_Os");
                c.WaitFor(() => AllOf(c, "DeviceTable_Iso").Count > 0);
                PickFrom(c, "DeviceTable_Iso", AllOf(c, "DeviceTable_Iso")[0]);
                GuestChecks.NextTo(c, "Wz_Confirm");
                Click(c, "Wizard_Finish");
            }),
            ("게스트 상세", string.Join('|', Config, Snapshots, "GET /nodes/pve1/qemu/100/agent/.*"), () => c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100)))))
        ];
        foreach (var (name, asked, open) in screens.Take(c.Desktop ? 13 : 14)) // 게스트 상세는 휴대폰에만 있다
        {
            Fail(c, asked);
            await open();
            c.WaitFor(() => Shows(c, Refusal), 5000);
            c.Pump(200);
            c.Shot("copy-" + name);
            var plain = TextBlocks(c).Count(t => t is not SelectableTextBlock && t.Text?.Contains("HTTP 500") == true);
            c.Check($"{name}의 읽지 못한 까닭", "모두 고르고 복사할 수 있음", $"고를 수 없는 글 {plain}개 · {Errors(c)}", Shows(c, Refusal) && plain == 0);
            Fail(c);
            ShowSection(0);
            if (c.Nav.CurrentPage != home)
            {
                _ = AppServices.Navigator.PopAsync();
                c.Pump(500);
                if (AppServices.Dialogs.IsDialogOpen) Confirm(c); // 마법사는 적은 것을 버릴지 묻는다
                c.Pump(500);
            }

            await HomeAsync(c, home);
        }

        await ReloadAsync();

        Task ReloadAsync() => c.Main is { } main ? c.Wait(main.RefreshDataAsync()) : c.Wait(c.Cluster.RefreshAsync(false));

        void ShowSection(int index)
        {
            if (c.Main is { } main) main.NavIndex = index;
            else c.Cluster.SectionIndex = index;
        }
    }

    // ------------------------------------------------------------ 읽는 중 · 저장 중

    /// <summary>느린 서버 — 읽는 동안 진행 막대가 보이고, 읽고 나면 없고, 저절로 다시 읽을 때는 나오지 않는다.</summary>
    private static async Task SlowAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        (string Name, string Asked, Func<Task> Open)[] screens =
        [
            ("데이터센터 메모", "GET /cluster/options", () => OpenDatacenterAsync(c, "NodeTab_Notes")),
            ("데이터센터 Ceph", "GET /cluster/ceph/status", () => OpenDatacenterAsync(c, "DcTab_Ceph")),
            ("노드 요약", "GET /nodes/pve1/status", () => OpenNodeAsync(c, "pve1", "GuestTab_Summary")),
            ("노드 메모", "GET /nodes/pve1/config.*", () => OpenNodeAsync(c, "pve1", "NodeTab_Notes")),
            ("노드 시간", "GET /nodes/pve1/time", () => OpenNodeAsync(c, "pve1", "NodeTab_Time")),
            ("hosts", "GET /nodes/pve1/hosts", () => OpenNodeAsync(c, "pve1", "NodeTab_Hosts")),
            ("노드 Ceph", "GET /nodes/pve1/ceph/status", () => OpenNodeAsync(c, "pve1", "DcTab_Ceph")),
            ("저장소 요약", "GET /nodes/pve1/storage/local/status", () => OpenStorageAsync(c, "local", "GuestTab_Summary")),
            ("게스트 요약", Config, () => c.Desktop ? OpenAsync(c, 100, "summary") : c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))))),
            ("노드 상세", "GET /nodes/pve1/status", () => c.Wait(AppServices.Navigator.PushAsync(new NodeDetailViewModel(c.Session, c.Cluster.Nodes.First(n => n.Node == "pve1"), []))))
        ];
        foreach (var (name, asked, open) in screens.Take(c.Desktop ? 9 : 10)) // 노드 상세는 휴대폰에만 있다
        {
            Stall(c, asked);
            await open();
            c.Pump(300);
            var reading = Reads(c);
            c.Shot("slow-" + name);
            Stall(c);
            c.WaitFor(() => !Reads(c), 3000);
            var read = Reads(c);
            c.Pump(300);
            Stall(c, asked);
            var again = false;
            for (var i = 0; i < 12; i++)
            {
                TablesChecks.RunTimers(c, 1000);
                again |= Reads(c);
            }

            Stall(c);
            c.Check($"느린 {name}", "읽는 동안만 진행 막대 — 저절로 다시 읽을 때는 없음", $"읽는 중 {reading} · 읽은 뒤 {read} · 다시 읽는 중 {again}", reading && !read && !again);
            await HomeAsync(c, home);
        }
    }

    /// <summary>그래프 — 기간이나 대상을 바꾸면 읽는 동안에도, 읽지 못해도 앞의 그래프가 남지 않는다. 같은 것을 다시 읽다 실패한 때만 남는다.</summary>
    private static async Task GraphsAsync(CheckContext c)
    {
        if (c.Main is { } main)
        {
            main.SelectedGuest = main.Guests.First(g => g.VmId == 100);
            Try("메인의 게스트", () =>
            {
                main.GuestTimeframe = "week";
                main.GuestTimeframe = "month";
            }, () => main.SelectedGuest = main.Guests.First(g => g.VmId == 101), () => _ = main.RefreshDataAsync(), () =>
            {
                main.NavIndex = 1;
                main.NavIndex = 0;
            });
            main.SelectedGuest = null;
            main.NavIndex = 1;
            Try("메인의 노드", () =>
            {
                main.NodeTimeframe = "week";
                main.NodeTimeframe = "month";
            }, () => main.NodeTimeframe = "year", () => _ = main.RefreshDataAsync(), () =>
            {
                main.NavIndex = 0;
                main.NavIndex = 1;
            });
            main.NavIndex = 0;
            await OpenAsync(c, 100, "summary");
        }
        else
        {
            await c.Wait(AppServices.Navigator.PushViewAsync("그래프", FeatureRegistry.GuestFeatures.First(f => f.Id == "summary").Create(c.Session, Guest(c, 100))));
        }

        Try("사용량 그래프", () =>
        {
            Click(c, "MainWindow_26");
            Click(c, "MainWindow_27");
        }, () => Click(c, "MainWindow_28"), () =>
        {
            if (Retry(c) is { } retry) ClickAt(c, retry);
        }, () => TablesChecks.RunTimers(c, 31000));
        await BackAsync(c);

        void Try(string name, Action change, Action other, Action retry, Action again)
        {
            c.WaitFor(() => Drawn() > 0);
            Stall(c, Usage);
            change();
            c.Pump(300);
            var (left, reading) = (Drawn(), Reads(c));
            c.Shot("graph-reading-" + name);
            Stall(c);
            c.WaitFor(() => Drawn() > 0 && !Reads(c), 3000);
            c.Check($"{name} — 기간을 바꿈", "읽는 동안 앞의 그래프 대신 진행 막대, 읽으면 새 그래프", $"읽는 중 {left}장, 막대 {reading} → {Drawn()}장, 막대 {Reads(c)}",
                left == 0 && reading && Drawn() > 0 && !Reads(c));

            Fail(c, Usage);
            other();
            c.WaitFor(() => Shows(c, Refusal), 3000);
            c.Pump(100);
            c.Shot("graph-failed-" + name);
            c.Check($"{name} — 읽지 못함", "앞의 그래프 대신 까닭", $"{Drawn()}장 · {Errors(c)}", Drawn() == 0 && Shows(c, Refusal) && !Reads(c));

            Fail(c);
            retry();
            c.WaitFor(() => Drawn() > 0, 3000);
            c.Pump(100);
            var back = $"{Drawn()}장 · {Errors(c)}";
            var recovered = Drawn() > 0 && !Shows(c, Refusal);
            Fail(c, Usage);
            again();
            c.Pump(500);
            c.Shot("graph-kept-" + name);
            c.Check($"{name} — 서버가 돌아왔다가 다시 끊김", "그래프가 나오고, 같은 것을 다시 읽다 실패하면 그대로 둠", $"{back} → {Drawn()}장", recovered && Drawn() > 0 && !Reads(c));
            Fail(c);
        }

        int Drawn() => Visible<GraphLine>(c).Count();
    }

    /// <summary>느린 서버에 저장하거나 지운다 — 물음에 답한 뒤부터 끝날 때까지 하는 중임이 보인다.</summary>
    private static async Task SavingAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenNodeAsync(c, "pve1", "NodeTab_Hosts");
        c.WaitFor(() => Hosts().Text?.Length > 0);
        Hosts().Text += "\n10.0.0.9 nas";
        c.Pump(100);
        Stall(c, "POST /nodes/pve1/hosts");
        Click(c, "Common_Save");
        c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
        c.Pump(300);
        var early = Reads(c) || HasText(c, "Common_Saving");
        Confirm(c);
        c.Shot("hosts-saving");
        var saving = Reads(c) && HasText(c, "Common_Saving");
        Stall(c);
        c.WaitFor(() => HasText(c, "TextEditTab_Saved"), 3000);
        c.Check("hosts 를 저장하는 동안", "저장하는 중이라는 말과 진행 막대 — 묻는 동안에는 없고, 끝나면 저장했다는 말", $"묻는 중 {early} · 저장 중 {saving} · 끝 {HasText(c, "TextEditTab_Saved")} · 막대 {Reads(c)}",
            !early && saving && HasText(c, "TextEditTab_Saved") && !Reads(c));
        await HomeAsync(c, home);

        await OpenNodeAsync(c, "pve1", "NodeTab_Notes");
        c.WaitFor(() => !Reads(c), 3000);
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "NodeTab_Notes") is not null);
        Type(c, Field(c, "NodeTab_Notes"), "느린 서버의 메모");
        Stall(c, "PUT /nodes/pve1/config");
        Submit(c);
        Confirm(c);
        c.Shot("memo-saving");
        saving = Reads(c) && HasText(c, "Common_Saving");
        Stall(c);
        c.WaitFor(() => !AppServices.Dialogs.IsSheetOpen, 3000);
        c.Check("메모를 저장하는 동안", "저장하는 중이라는 말과 진행 막대", $"{saving}", saving);
        await HomeAsync(c, home);

        await OpenAsync(c, 100, "snapshots");
        c.WaitFor(() => Shows(c, "before-upgrade"));
        Stall(c, "DELETE /nodes/pve1/qemu/100/snapshot/before-upgrade");
        SelectRow(c, "before-upgrade");
        Click(c, "Action_Delete");
        c.WaitFor(() => AppServices.Dialogs.IsDialogOpen);
        c.Pump(300);
        early = Reads(c);
        Confirm(c);
        c.Shot("row-deleting");
        var (deleting, where) = (Bar(c), $"{Bar(c)} · 줄 {Row()}");
        saving = deleting is { } bar && Row() is { } row && bar.Bottom <= row.Bottom + 1 && bar.Top > row.Center.Y;
        Stall(c);
        c.WaitFor(() => !Shows(c, "before-upgrade"), 15000);
        c.Pump(500);
        c.Check("줄을 지우는 동안", "그 줄에 진행 막대 — 묻는 동안에는 없고, 끝나면 사라짐", $"묻는 중 {early} · 지우는 중 {where} · 끝 {Reads(c)}", !early && saving && !Reads(c));
        await HomeAsync(c, home);

        TextBox Hosts() => Visible<TextEditTab>(c).Single().GetVisualDescendants().OfType<TextBox>().Single();

        Rect? Row() => TextBlocks(c).Where(t => t.Text?.Contains("before-upgrade") == true)
            .Select(t => (Control?)t.FindAncestorOfType<DataGridRow>() ?? t.FindAncestorOfType<ListBoxItem>()).OfType<Control>().Select(line => (Rect?)BoxOf(c, line)).FirstOrDefault();
    }

    // ------------------------------------------------------------ 도우미

    /// <summary>끝을 모르는 진행 막대가 보이는지.</summary>
    private static bool Reads(CheckContext c) => Bar(c) is not null;

    private static Rect? Bar(CheckContext c) => Visible<ProgressBar>(c).Where(bar => bar.IsIndeterminate).Select(bar => (Rect?)BoxOf(c, bar)).FirstOrDefault();

    private static Rect BoxOf(CheckContext c, Control control) => new(control.TranslatePoint(default, c.Window)!.Value, control.Bounds.Size);

    private static Button? Retry(CheckContext c) => Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T("Tables_Retry"));

    /// <summary>지금 화면에서 서버가 거절했다는 글들.</summary>
    private static string Errors(CheckContext c) => string.Join(" / ", TextBlocks(c).Where(t => t.Text?.Contains(Refusal) == true).Select(t => t.Text));
}
