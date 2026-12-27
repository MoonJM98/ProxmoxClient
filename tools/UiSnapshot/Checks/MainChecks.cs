using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Shared;

namespace UiSnapshot.Checks;

/// <summary>PC·태블릿 메인 화면 — 요약, 검색, 여러 대 선택, 게스트별 잠금, 작업 탭, 단축키, 연결 끊김. ONLY=sizes 면 창 크기만.</summary>
public static class MainChecks
{
    private static CheckContext _c = null!;
    private static MainViewModel _main = null!;

    private static DialogService Dialogs => AppServices.Dialogs;

    public static async Task RunAsync(CheckContext c)
    {
        _c = c;
        if (c.Main is null)
        {
            PhoneSearch();
            return;
        }

        _main = c.Main;
        var store = new AppSettingsStore();
        var saved = Result(store.LoadAsync());
        try
        {
            c.WaitFor(() => _main.VisibleGuestCount > 0);
            c.Pump(500);
            if (saved.GuestSortColumn.Length > 0) Click(Header("VMID")); // 이 컴퓨터에 저장된 정렬 대신 번호 순으로 시작한다
            if (Environment.GetEnvironmentVariable("ONLY") == "sizes")
            {
                Sizes();
                return;
            }

            Overview();
            RefreshAgain();
            CertificateChanged();
            Tabs();
            Steady();
            Search();
            NameTip();
            Detail(store);
            await LimitedAsync();
            Menus();
            Power();
            LostResult();
            Halted();
            Bulk();
            Sort(store);
            if (PlatformInfo.IsTouch) Touch();
            TaskList();
            Copying();
            NodesAndStorages();
            DatacenterSearch();
            Sizes();
            Connection();
            DeleteFailed();
            Leave();
        }
        finally
        {
            await c.Wait(store.SaveAsync(saved));
        }
    }

    // ---- 요약

    private static void Overview()
    {
        var node = Find<TextBlock>("NodeFigure").Text;
        var guest = Find<TextBlock>("GuestFigure").Text;
        var summary = _c.Window.GetVisualDescendants().OfType<ClusterSummary>().Single();
        _c.Shot("main-overview");
        _c.Check("첫 화면 요약", "노드·게스트 수가 보이고 200px 보다 낮음", $"{node} · {guest} · {summary.Bounds.Height:F0}px",
            node == L.T("Main2_NodesOnline", 2, 2) && guest!.StartsWith(L.T("Main2_GuestSummary", 3, 1))
            && summary.Bounds.Height < 200);

        Click(Find<ItemsControl>("ProblemList").GetVisualDescendants().OfType<Button>().First());
        _c.Check("문제 누르기", "작업 탭의 실패한 작업만", $"탭 {_main.NavIndex} · {_main.TaskFilter} · {_main.VisibleTasks.Count}줄",
            _main is { NavIndex: 3, TaskFilter: TaskFilter.Failed, VisibleTasks.Count: 1 });
        Press(Key.Escape);
    }

    /// <summary>이름의 풍선은 잘렸을 때만 — 다 보이는 이름에 띄우면 아랫줄을 가린다.</summary>
    private static void NameTip()
    {
        var column = Grid.Columns[2];
        var (width, min) = (column.Width, column.MinWidth);
        var whole = TipOf("win11-test");
        column.MinWidth = 60;
        column.Width = new DataGridLength(60);
        _c.Pump(200);
        var cut = TipOf("win11-test");
        _c.Shot("main-name-tip");
        _c.Window.MouseMove(default);
        column.MinWidth = min;
        column.Width = width;
        _c.Pump(200);
        _c.Check("이름의 풍선", "다 보이면 없고, 잘리면 전체 이름", $"{whole ?? "없음"} → {cut ?? "없음"}", whole is null && cut == "win11-test");

        static string? TipOf(string guest)
        {
            var name = Grid.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == guest);
            _c.Window.MouseMove(default);
            _c.Window.MouseMove(Center(name));
            _c.Window.MouseMove(Center(name) + new Vector(2, 0));
            TablesChecks.RunTimers(_c, 900);
            return ToolTip.GetIsOpen(name) ? ToolTip.GetTip(name) as string : null;
        }
    }

    /// <summary>읽는 사이에 서버가 바뀌고 또 새로 고친다 — 읽던 것은 바뀌기 전 값이다.</summary>
    private static void RefreshAgain()
    {
        var auto = _main.AutoRefresh;
        _main.AutoRefresh = false;
        Reload();
        _ = _main.RefreshDataAsync();
        Thread.Sleep(500); // 답이 와 있지만 화면은 아직 받지 않았다
        _c.Fake("vmid=200&node=pve1", "main2");
        Finish(_main.RefreshDataAsync());
        var node = _main.Guests.First(g => g.VmId == 200).Node;
        _c.Check("읽는 중에 새로 고침", "끝난 뒤 한 번 더 읽어 방금 옮긴 노드가 보임", node, node == "pve1");

        // 읽기가 막 끝나고 기다리던 것은 아직 깨어나지 않은 순간
        var last = Task.CompletedTask;
        _ = _main.RefreshDataAsync().ContinueWith(_ =>
        {
            _main.RefreshDataAsync();
            Thread.Sleep(500);
            _c.Fake("vmid=200&node=pve2", "main2");
            last = _main.RefreshDataAsync();
        }, TaskContinuationOptions.ExecuteSynchronously);
        Finish(_main.RefreshDataAsync());
        Finish(last);
        node = _main.Guests.First(g => g.VmId == 200).Node;
        _c.Check("읽기가 막 끝난 순간에 새로 고침", "그 뒤에 다시 읽어 방금 옮긴 노드가 보임", node, node == "pve2");
        _main.AutoRefresh = auto;
        Reload();
    }

    /// <summary>인증서가 바뀌어 멈췄으면 저절로는 다시 잇지 않는다 — 원래 인증서가 돌아와도 경고가 남는다.</summary>
    private static void CertificateChanged()
    {
        var auto = _main.AutoRefresh;
        _main.AutoRefresh = true;
        var profile = _c.Session.Profile;
        var trusted = profile.CertificateThumbprint;
        profile.CertificateThumbprint = "00";
        _ = _main.RefreshDataAsync();
        var waiting = _main.RefreshDataAsync();
        Thread.Sleep(1000); // 연결은 거부됐지만 화면은 아직 모른다
        profile.CertificateThumbprint = trusted;
        Finish(waiting);
        Finish(_main.RefreshDataAsync()); // 작업이 끝나면 저절로 부르는 것
        TablesChecks.RunTimers(_c, 2500);
        _c.Shot("main-certificate");
        _c.Check("인증서가 바뀜", "저절로 다시 잇지 않아 경고가 남는다", $"끊김 {_main.IsConnectionLost} · {_main.StatusMessage}",
            _main.IsConnectionLost && _main.StatusMessage.EndsWith(L.T("MainViewModel_M06", "")));

        _c.Fake("vmid=200&node=pve1", "main2");
        Press(Key.F5);
        _c.WaitFor(() => !_main.IsConnectionLost);
        _c.Fake("vmid=200&node=pve2", "main2");
        TablesChecks.RunTimers(_c, 2500);
        var node = _main.Guests.First(g => g.VmId == 200).Node;
        _c.Check("인증서가 바뀐 뒤 F5", "다시 잇고, 자동 새로고침도 다시 돈다", $"끊김 {_main.IsConnectionLost} · {node}",
            !_main.IsConnectionLost && node == "pve2");
        _main.AutoRefresh = auto;
    }

    private static void Tabs()
    {
        var seen = new List<int>();
        foreach (var key in new[] { Key.D4, Key.D3, Key.D2, Key.D1 })
        {
            Press(key, RawInputModifiers.Control);
            seen.Add(_main.NavIndex);
        }

        _c.Check("Ctrl+1~4", "작업·스토리지·노드·게스트 탭", string.Join(",", seen), seen.SequenceEqual([3, 2, 1, 0]));
    }

    // ---- 검색·필터

    private static void Search()
    {
        ClickRow(100);
        Press(Key.F, RawInputModifiers.Control);
        _c.Window.KeyTextInput("db");
        _c.Pump(200);
        _c.Shot("main-search");
        _c.Check("Ctrl+F 검색", "db-01 한 줄 · 1 / 5 · 보던 상세(web-01)는 그대로",
            $"{Names()} · {Find<TextBlock>("CountText").Text} · {_main.SelectedGuest?.Name}",
            Names() == "db-01" && Find<TextBlock>("CountText").Text == "1 / 5" && _main.SelectedGuest?.VmId == 100);

        _c.Window.KeyTextInput("zzz");
        _c.Pump(200);
        _c.Shot("main-search-empty");
        var note = Find<EmptyNote>("NoMatchesNote");
        Click(note.GetVisualDescendants().OfType<Button>().Single());
        _c.Check("검색 결과 없음", "안내의 [검색 지우기]로 모두 보이고 고른 줄이 되살아남",
            $"{note.Text} · {_main.VisibleGuestCount}줄 · 고른 줄 {string.Join(",", Grid.SelectedItems.Cast<PveResource>().Select(g => g.VmId))}",
            _main.VisibleGuestCount == 5 && Grid.SelectedItems.Count == 1 && Grid.SelectedItem is PveResource { VmId: 100 });

        Click(Chip("Cluster_FilterStopped"));
        _c.Check("중지됨 칩", "win11-test(템플릿은 빼고)", Names(), Names() == "win11-test");

        Press(Key.Escape);
        var afterFirst = $"{_main.GuestFilter} · 상세 {_main.HasSelectedGuest}";
        Press(Key.Escape);
        _c.Check("Esc", "검색 지우기 → 상세 닫기", $"{afterFirst} → 상세 {_main.HasSelectedGuest}",
            afterFirst == "All · 상세 True" && !_main.HasSelectedGuest);
    }

    // ---- 상세

    /// <summary>게스트를 골라 상세가 열려도 누른 줄은 그 자리에 있다.</summary>
    private static void Steady()
    {
        double Top(int vmid) => Row(vmid).TranslatePoint(default, _c.Window)!.Value.Y;

        _c.Shot("main-before-pick");
        var before = Top(200);
        ClickRow(200);
        _c.Pump(300);
        _c.Shot("main-after-pick");
        _c.Check("처음 고르기", "목록이 밀리지 않음", $"dns 줄 {before:F0} → {Top(200):F0}", _main.IsDetailOpen && Top(200) == before);
        Press(Key.Escape);

        _c.Fake("extra_guests=60");
        Reload();
        _c.Pump(300);
        _c.Shot("main-many-before-pick");
        var low = Grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsEffectivelyVisible && Screen.IsWhole(r)).MaxBy(r => r.Index)!;
        var vmid = ((PveResource)low.DataContext!).VmId;
        before = Top(vmid);
        ClickRow(vmid);
        _c.Pump(300);
        _c.Shot("main-many-after-pick");
        var picked = Top(vmid);
        Press(Key.Escape);
        _c.Pump(300);
        _c.Check("게스트가 많을 때", "아래쪽 줄은 누른 자리에 남고, 상세를 닫으면 처음 모양으로", $"{vmid} 줄 {before:F0} → {picked:F0} → {Top(vmid):F0} · 맨 윗줄 {FirstRow()}",
            Math.Abs(picked - before) < 1 && Math.Abs(Top(vmid) - before) < 1 && FirstRow() == "web-01");
        ClickRow(100);
        _c.Pump(300);
        _c.Check("게스트가 많을 때 맨 위의 줄", "상세에 가리지 않고 보임", $"맨 윗줄 {FirstRow()}", FirstRow() == "web-01" && Screen.IsWhole(Row(100)));
        Press(Key.Escape);

        _c.Window.MouseWheel(Screen.CenterOf(_c, Grid), new Vector(0, -12));
        _c.Pump(300);
        vmid = ((PveResource)Grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsEffectivelyVisible && Screen.IsWhole(r)).MaxBy(r => r.Index)!.DataContext!).VmId;
        ClickRow(vmid);
        _c.Pump(300);
        List<double> tops = [Top(vmid)];
        for (var i = 0; i < 2; i++)
        {
            _main.ToggleDetailCommand.Execute(null);
            _c.Pump(300);
            tops.Add(Top(vmid));
        }

        _c.Check("내려 보던 목록에서 상세를 접었다 펴기", "고른 줄은 그 자리에", $"{vmid} 줄 {string.Join(" → ", tops.Select(top => $"{top:F0}"))}", tops.All(top => Math.Abs(top - tops[0]) < 1));
        Press(Key.Escape);
        _c.Window.MouseWheel(Screen.CenterOf(_c, Grid), new Vector(0, 100));
        _c.Pump(300);

        _main.NavIndex = 1;
        _c.Pump(300);
        _main.ShowGuestCommand.Execute(_main.Guests.First(g => g.VmId == 5000));
        _c.Pump(500);
        _c.Shot("main-many-from-node");
        _c.Check("게스트가 많을 때 노드 탭에서 연 게스트", "목록은 맨 위부터", $"맨 윗줄 {FirstRow()} · 5000 보임 {Screen.IsWhole(Row(5000))}", FirstRow() == "web-01" && Screen.IsWhole(Row(5000)));
        Press(Key.Escape);
        _c.Fake("bulk=0", "main2");
        Reload();
        _c.Pump(300);
    }

    private static void Detail(AppSettingsStore store)
    {
        ClickRow(101);
        _c.WaitFor(() => _main is { HasGuestAddress: true, HasGuestNote: true });
        _c.Pump(800);
        _c.Shot("main-detail");
        var disk = Find<UsageMeter>("DiskMeter").Bar;
        _c.Check("상세", "상태 이름 · IP · 메모 첫 줄 · VM 디스크는 크기만",
            $"{Find<TextBlock>("StateText").Text} · {string.Join(", ", _main.ShownAddresses)} · {Find<TextBlock>("NoteText").Text} · {disk.Text} ({disk.Percent?.ToString() ?? "막대 없음"})",
            Find<TextBlock>("StateText").Text == L.T("Status_Running") && _main.ShownAddresses is ["192.168.10.21", "2001:db8::21"]
            && Find<TextBlock>("NoteText").Text == "운영 DB — 밤 2시에 백업" && disk is { Text: "100 GiB", Percent: null });

        _main.SelectedGuest = _main.Guests.First(g => g.VmId == 100);
        _c.Check("다른 게스트로 바꾸면", "읽을 때까지 앞 게스트의 IP·메모·그래프가 남지 않음",
            $"{_main.GuestAddressText} · 메모 '{_main.GuestNoteLine}' · 그래프 {_main.GuestUsage is not null}",
            _main is { HasGuestAddress: false, HasGuestNote: false, GuestUsage: null });
        ClickRow(102);
        _c.WaitFor(() => _main.GuestUsage is not null);
        _c.Pump(300);
        _c.Shot("main-detail-no-graph");
        var empty = Visible("NoGraphText");
        ClickRow(101);
        _c.WaitFor(() => _main is { HasGuestAddress: true, HasGuestNote: true, GuestUsage: not null });
        _c.Pump(300);
        _c.Check("꺼진 게스트의 그래프 자리", "빈칸 대신 기록된 값이 없다고 적음(켜진 게스트에는 없음)", $"{empty} → {Visible("NoGraphText")}", empty && !Visible("NoGraphText"));

        var copied = Find<ItemsControl>("AddressList").GetVisualDescendants().OfType<Button>().Select(copy =>
        {
            Click(copy);
            return Result(_c.Window.Clipboard!.TryGetTextAsync());
        }).ToList();
        _c.Check("IP 복사", "주소마다 하나씩", string.Join(" · ", copied), copied is ["192.168.10.21", "2001:db8::21"]);

        var before = Grid.Bounds.Height;
        Click(Find<Button>("CollapseButton"));
        _c.Pump(300);
        _c.Shot("main-detail-collapsed");
        var after = Grid.Bounds.Height;
        Click(Find<Button>("CollapseButton"));
        _c.Pump(300);
        _c.Check("상세 접기", "목록이 넓어지고 다시 펼치면 돌아옴", $"{before:F0} → {after:F0} → {Grid.Bounds.Height:F0}",
            after > before + 150 && Math.Abs(Grid.Bounds.Height - before) < 2);

        // 끄는 중에 새로 고쳐져 고른 게스트의 값이 바뀌어도 손잡이는 끌던 자리에 있다
        var pane = _c.Window.GetVisualDescendants().OfType<GuestDetailPane>().Single();
        var height = pane.Bounds.Height;
        var dragged = 0.0;
        _c.Fake("guest_cpu=101:0.77");
        DragSplitter(new Vector(0, 60), () =>
        {
            Reload();
            dragged = pane.Bounds.Height;
        });
        var stored = Result(store.LoadAsync()).GuestDetailHeight;
        _c.Check("높이 끌기", "60px 늘어난 채로 있고, 놓으면 저장", $"{height:F0} → {dragged:F0} · 저장 {stored:F0}",
            Math.Abs(dragged - height - 60) < 2 && Math.Abs(stored - dragged) < 2);
        _c.Fake("guest_cpu=");

        Click(Find<Button>("CloseButton"));
        _c.Check("상세 닫기", "요약으로 돌아감", $"상세 {_main.HasSelectedGuest}",
            !_main.HasSelectedGuest && Find<TextBlock>("NodeFigure").IsEffectivelyVisible);

        // 첫 클릭에 상세가 열리며 줄이 밀린다 — 그래도 처음 누른 게스트의 콘솔이 열려야 한다
        DoubleClick(Center(Row(200)));
        _c.WaitFor(() => _c.Nav.CurrentPage?.DataContext is ConsoleViewModel or TerminalViewModel);
        var opened = _c.Nav.CurrentPage?.DataContext?.GetType().Name;
        Back();
        _c.Check("더블클릭", "처음 누른 게스트(CT 200)의 콘솔", $"{opened} · {_main.SelectedGuest?.VmId}",
            opened == nameof(TerminalViewModel) && _main.SelectedGuest?.VmId == 200);

        ClickRow(100);
        Press(Key.Enter);
        _c.WaitFor(() => _c.Nav.CurrentPage?.DataContext is ConsoleViewModel);
        opened = _c.Nav.CurrentPage?.DataContext?.GetType().Name;
        Back();
        _c.Check("Enter", "더블클릭처럼 콘솔이 열리고 고른 줄은 그대로", $"{opened} · {_main.SelectedGuest?.VmId}",
            opened == nameof(ConsoleViewModel) && _main.SelectedGuest?.VmId == 100);
    }

    /// <summary>보기 권한만 있는 사용자(이름에 밑줄) — Enter 는 콘솔을 여는 대신 모자란 권한을 알린다.</summary>
    private static async Task LimitedAsync()
    {
        _c.Fake("login_as=svc_admin@pve&privs=VM.Audit");
        await _c.Wait(_c.Session.Api.LoginAsync());
        await SecurityChecks.UsePermissionsAsync(_c);
        ClickRow(100);
        Dialogs.Toast("-");
        Press(Key.Enter);
        _c.WaitFor(() => Dialogs.ToastText != "-" || _c.Nav.CurrentPage?.DataContext != _main, 3000);
        var opened = _c.Nav.CurrentPage?.DataContext != _main;
        _c.Check("콘솔 권한이 없으면", "Enter 로도 열리지 않고 모자란 권한을 알림", $"열림 {opened} · {Dialogs.ToastText}",
            !opened && Dialogs.ToastText == L.T("Rs_NeedsPrivilege", "VM.Console"));
        if (opened) Back();

        var account = _c.Window.GetVisualDescendants().OfType<AccountButton>().Single();
        (account.DataContext, account.DataContext) = (null, _main); // 다시 로그인한 것처럼 새로 그린다
        account.ClearValue(StyledElement.DataContextProperty);
        Click(account);
        _c.Shot("main-account-menu");
        var name = Shown(_c.Window.GetVisualDescendants().OfType<MenuItem>().First(m => m.IsEffectivelyVisible));
        Press(Key.Escape);
        _c.Check("계정 메뉴의 이름", "밑줄까지 그대로", name, name == "svc_admin@pve");

        _c.Fake("login_as=root@pam&privs=0");
        await _c.Wait(_c.Session.Api.LoginAsync());
        await SecurityChecks.UsePermissionsAsync(_c);
        (account.DataContext, account.DataContext) = (null, _main);
        account.ClearValue(StyledElement.DataContextProperty);
    }

    /// <summary>화면에 그려진 글자 — 단축 글자 표시로 먹힌 밑줄은 빠진다.</summary>
    internal static string Shown(Control control)
    {
        return string.Concat(control.GetVisualDescendants().OfType<TextBlock>().SelectMany(t => t.TextLayout.TextLines)
            .SelectMany(line => line.TextRuns).Select(run => run.Text.ToString())).Trim();
    }

    // ---- 메뉴

    private static void Menus()
    {
        ClickRow(102, button: MouseButton.Right);
        _c.Pump(400);
        _c.Shot("main-context-menu");
        var items = MenuTexts();
        var warned = RedMenus();
        _c.Check("오른쪽 클릭", "그 줄(102)을 고르고 파일·이전·템플릿 변환·삭제가 있음",
            $"{_main.SelectedGuest?.VmId} · {string.Join("/", items)}",
            _main.SelectedGuest?.VmId == 102 && new[] { "GuestFiles_Toggle", "GuestLife_Migrate", "GuestLife_Template", "GuestLife_Delete" }
                .All(key => items.Contains(L.T(key))));

        ClickMenu(L.T("Common_Copy"));
        ClickMenu(L.T("Main2_CopyName"));
        var copied = Result(_c.Window.Clipboard!.TryGetTextAsync());
        _c.Check("이름 복사", "win11-test", copied ?? "없음", copied == "win11-test");

        copied = CopyAddress("2001:db8::21");
        _c.Check("주소가 여럿인 게스트의 [IP 복사]", "하위 메뉴에서 고른 주소", copied, copied == "2001:db8::21");

        ClickRow(100, button: MouseButton.Right);
        var open = MenuTexts().Count;
        Press(Key.Escape);
        _c.Check("메뉴에서 Esc", "메뉴만 닫히고 상세는 그대로", $"{open} → {MenuTexts().Count} · {_main.SelectedGuest?.VmId}",
            open > 0 && MenuTexts().Count == 0 && _main.SelectedGuest?.VmId == 100);
        copied = CopyByKey();
        _c.Check("줄에서 Ctrl+C", "보이는 글자 그대로(종류·이름·상태) · 복사했다고 알림", $"{copied.Replace('\t', '|')} · {Dialogs.ToastText}",
            copied.StartsWith("VM\t100\tweb-01\t") && copied.Contains(L.T("Status_Running")) && Dialogs.ToastText == L.T("Common_Copied"));

        // 디스플레이가 RDP 인 VM — 기본 콘솔은 RDP 지만 메뉴의 VNC 는 VNC 로 열려야 한다
        Post("rdp", "vmid=102");
        ClickSplit("ConsoleSplit");
        _c.WaitFor(() => MenuTexts().Contains(L.T("Console_KindRdp")));
        _c.Pump(200);
        _c.Shot("main-console-menu");
        ClickMenu(L.T("Console_KindVnc"));
        _c.WaitFor(() => _c.Nav.CurrentPage?.DataContext is ConsoleViewModel);
        var protocol = (_c.Nav.CurrentPage?.DataContext as ConsoleViewModel)?.Protocol;
        Back();
        _c.Check("콘솔 메뉴의 VNC", "RDP 디스플레이여도 VNC", $"{protocol}", protocol == ConsoleProtocol.Vnc);

        ClickRow(100);
        ClickSplit("SettingsSplit");
        _c.Shot("main-settings-menu");
        string[] final = [L.T("GuestLife_Template"), L.T("GuestLife_Delete")];
        _c.Check("되돌릴 수 없는 메뉴", "오른쪽 클릭과 설정에서 템플릿 변환·삭제의 그림이 빨강", $"{string.Join("/", warned)} · {string.Join("/", RedMenus())}",
            warned.SequenceEqual(final) && RedMenus().SequenceEqual(final));
        ClickMenu(L.T("GuestFiles_Toggle"));
        Confirm(); // 에이전트로 읽어도 되는지 묻는다
        _c.Pump(1500);
        _c.Shot("main-files");
        var files = _c.Nav.CurrentPage?.GetVisualDescendants().Any(v => v.GetType().Name == "GuestFilesPanel") == true;
        Back();
        _c.Check("설정 메뉴의 파일", "파일 화면이 열림", files ? "열림" : "안 열림", files);

        ClickSplit("SettingsSplit");
        ClickMenu(L.T("GuestLife_Delete"));
        _c.WaitFor(() => Dialogs.IsDialogOpen);
        var asked = Dialogs.Current?.Message;
        Dialogs.TryCancelCurrent();
        _c.Pump(200);
        _c.Check("켜진 게스트 삭제", "끄고 지울지 물음", asked ?? "없음", asked == L.T("Guest2_StopAndDelete", 100, "web-01"));

        ClickRow(102);
        ClickSplit("SettingsSplit");
        ClickMenu(L.T("GuestLife_Migrate"));
        _c.WaitFor(() => Dialogs.IsSheetOpen);
        _c.Pump(300);
        _c.Shot("main-migrate");
        var form = Dialogs.IsSheetOpen;
        Press(Key.Escape); // 창이 떠 있는 동안 뒤 화면의 단축키는 쉰다
        var kept = _main.SelectedGuest?.VmId;
        Dialogs.TryCancelCurrent();
        _c.Pump(200);
        _c.Check("설정 메뉴의 이전", "대상 노드를 고르는 창 · 그동안 Esc 가 뒤의 상세를 닫지 않음", $"{form} · {kept}", form && kept == 102);
    }

    // ---- 전원

    private static void Power()
    {
        _c.Fake("power_ms=60000");
        ClickRow(100);
        Click(Find<SplitButton>("ShutdownSplit").GetVisualDescendants().OfType<Button>().First());
        Confirm();
        _c.WaitFor(() => _main.PowerActivity.ContainsKey(100));
        Reload();
        _c.Pump(300);
        _c.Shot("main-shutting-down");
        var state = Find<TextBlock>("StateText").Text;
        var badge = Find<TextBlock>("TaskBadge").Text;
        _c.Check("종료하는 동안", "종료 중… · [강제 정지]만 · 작업 배지 1", $"{state} · 종료 {Visible("ShutdownSplit")} · 강제 정지 {Visible("StopButton")} · 배지 {badge}",
            state == L.T("Power_DoingShutdown") && !Visible("ShutdownSplit") && Visible("StopButton") && badge == "1");

        ClickRow(101);
        _c.Check("다른 게스트", "그동안에도 종료할 수 있음", $"종료 {Find<SplitButton>("ShutdownSplit").IsEffectivelyEnabled}",
            Find<SplitButton>("ShutdownSplit").IsEffectivelyEnabled);

        ClickRow(100);
        _c.Fake("tasks_late=1"); // 강제 정지가 끝나도 서버의 목록에서는 한동안 종료가 도는 중이다
        _c.Session.Api.TaskStopping += Busy;
        Click(Find<Button>("StopButton"));
        var asked = Dialogs.Current?.Message ?? "";
        Confirm();
        _c.WaitFor(() => _main.SelectedGuest is { Status: "stopped" }, 15000);
        _c.Session.Api.TaskStopping -= Busy;
        _c.Pump(500);
        _c.Shot("main-force-stopped");
        var aborted = _main.Tasks.FirstOrDefault(t => t is { Type: "qmshutdown", Id: "100" })?.Status;
        _c.Check("종료 대신 강제 정지", "종료를 멈춘 뒤 꺼지고, 멈춘 종료는 실패로 알리지 않음",
            $"{_main.SelectedGuest?.Status} · 종료 작업 {aborted} · 남는 알림 {Dialogs.Notices.Count} · {Dialogs.ToastText}",
            asked.Contains(L.T("Power_StopAborts", L.T("GuestPower_Shutdown"))) && _main.SelectedGuest?.Status == "stopped"
            && aborted == "interrupted by signal" && Dialogs.Notices.Count == 0);

        Reload();
        _c.Fake("tasks_late=0");
        Reload();
        _c.Check("서버의 작업 목록이 늦어도", "멈춘 종료가 되살아나지 않고 [시작]을 누를 수 있음",
            $"{Find<TextBlock>("StateText").Text} · 시작 {_main.PowerCommand.CanExecute(GuestPowerAction.Start)} · 도는 작업 {_c.Session.RecentTasks.RunningCount}",
            _main.PowerCommand.CanExecute(GuestPowerAction.Start) && !_c.Session.RecentTasks.HasRunning);

        // 실패 — 새로 고쳐도 알림이 남아 있다
        _c.Fake("power_ms=300&power_fail=101");
        ClickRow(101);
        Click(Find<SplitButton>("ShutdownSplit").GetVisualDescendants().OfType<Button>().First());
        Confirm();
        _c.WaitFor(() => Dialogs.Notices.Count > 0);
        Reload();
        _c.Pump(300);
        _c.Shot("main-power-failed");
        var notice = Dialogs.Notices.FirstOrDefault();
        _c.Check("종료 실패", "새로 고친 뒤에도 까닭이 남고 단추는 다시 풀림", $"{notice?.Title} · {notice?.Message} · 종료 {Visible("ShutdownSplit")}",
            notice?.Message.Contains("timeout") == true && Visible("ShutdownSplit") && _main.PowerActivity.Count == 0);
        notice?.CloseCommand.Execute(null);
        _c.Fake("power_fail=");

        // 멈추기를 보낸 사이 화면이 바쁘다 — 그동안 멈춘 종료의 결과가 온다
        static void Busy(string upid, bool stopping) => Dispatcher.UIThread.Post(() => Thread.Sleep(1200), DispatcherPriority.Send);
    }

    /// <summary>결과를 읽지 못한 작업 — 그 뒤로는 서버의 목록이 아는 대로 보인다.</summary>
    private static void LostResult()
    {
        _c.Fake("task_unreadable=1");
        var dns = _main.Guests.First(g => g.VmId == 200);
        using (WriteConfirmation.Begin("test", confirmed: true))
            Finish(_c.Session.Api.RebootGuestAsync(dns.Node, dns.Kind, dns.VmId));
        _c.WaitFor(() => Dialogs.Notices.Count > 0);
        Reload();
        var running = _main.PowerActivity.GetValueOrDefault(200);
        foreach (var notice in Dialogs.Notices.ToList()) notice.CloseCommand.Execute(null);

        _c.Fake("task_unreadable=0");
        var row = _main.Tasks.First(t => t is { Type: "vzreboot", Id: "200" });
        Finish(_c.Session.Api.GetTaskStatusAsync(row.Upid)); // 가짜 서버는 물어볼 때 작업을 끝낸다
        Reload();
        _c.Check("결과를 읽지 못한 작업", "도는 동안은 재부팅 중, 끝나면 완료", $"{running} → {row.Status} · {_main.PowerActivity.GetValueOrDefault(200)}",
            running == GuestPowerAction.Reboot && row.IsOk && !_main.PowerActivity.ContainsKey(200));
    }

    /// <summary>디스크 오류로 멈춘 VM — 꺼진 것으로 보고 [시작]만 내놓지 않는다.</summary>
    private static void Halted()
    {
        _c.Fake("vmid=101&status=io-error", "guest");
        Press(Key.Escape);
        Reload();
        Click(Problem("101 db-01"));
        _c.WaitFor(() => _main.SelectedGuest is { VmId: 101, Status: "io-error" });
        _c.Pump(300);
        _c.Shot("main-halted");
        _c.Check("디스크 오류로 멈춘 VM", "문제 목록에서 열리고, 강제 정지·재개는 되고 시작은 없음",
            $"{Find<TextBlock>("StateText").Text} · 시작 {Visible("StartButton")} · 강제 정지 {_main.PowerCommand.CanExecute(GuestPowerAction.Stop)} · 재개 {_main.PowerCommand.CanExecute(GuestPowerAction.Resume)}",
            Find<TextBlock>("StateText").Text == L.T("Status_Io-error") && !Visible("StartButton")
            && _main.PowerCommand.CanExecute(GuestPowerAction.Stop) && _main.PowerCommand.CanExecute(GuestPowerAction.Resume)
            && !_main.PowerCommand.CanExecute(GuestPowerAction.Start));
        _c.Fake("vmid=101&status=running", "guest");
        Reload();
    }

    // ---- 여러 대

    private static void Bulk()
    {
        Reload();
        ClickRow(100);
        ClickRow(101, RawInputModifiers.Control);
        ClickRow(102, RawInputModifiers.Control);
        _c.Pump(200);
        _c.Shot("main-bulk");
        _c.Check("Ctrl 로 여러 대", "3개 선택됨 줄", $"{Visible("BulkBar")} · {_main.SelectedCountText}",
            Visible("BulkBar") && _main.SelectedCountText == L.T("Main2_SelectedCount", 3));

        // 100·102 는 꺼져 있고 101 은 켜져 있다 → 시작은 두 대만
        Click(BulkButton("MainWindow_33"));
        var text = Dialogs.Current?.Message ?? "";
        _c.Shot("main-bulk-confirm");
        _c.Check("한 번에 묻기", "대상 이름과 뺀 개수", text.ReplaceLineEndings(" / "),
            text.Contains("100 web-01") && text.Contains("102 win11-test") && !text.Contains("101 db-01")
            && text.Contains(L.T("Main2_BulkSkipped", 1)));
        Confirm();
        _c.WaitFor(() => Dialogs.ToastText == L.T("Main2_BulkDone", L.T("GuestPower_Start"), 2), 15000);
        _c.Pump(200);
        _c.Check("결과 하나로", "시작 완료 · 게스트 2개", $"{Dialogs.ToastText} · 남는 알림 {Dialogs.Notices.Count}",
            Dialogs.ToastText == L.T("Main2_BulkDone", L.T("GuestPower_Start"), 2) && Dialogs.Notices.Count == 0);
        Reload();

        _c.Fake("power_fail=101,102");
        Click(BulkButton("MainWindow_35"));
        Confirm();
        _c.WaitFor(() => Dialogs.Notices.Count > 0, 15000);
        _c.Pump(500);
        _c.Shot("main-bulk-failed");
        var notice = Dialogs.Notices.FirstOrDefault();
        _c.Check("일부 실패", "알림 하나에 실패한 이름 둘", $"{Dialogs.Notices.Count}개 · {notice?.Title} · {notice?.Message.ReplaceLineEndings(" / ")}",
            Dialogs.Notices.Count == 1 && notice!.Message.Contains("101 db-01") && notice.Message.Contains("102 win11-test")
            && !notice.Message.Contains("100 web-01"));
        notice?.CloseCommand.Execute(null);
        _c.Fake("power_fail=");

        Press(Key.Escape);
        _c.Check("선택 해제", "Esc 로 풀림", $"{_main.SelectedGuests.Count}개", _main.SelectedGuests.Count == 0);

        ClickRow(101);
        ClickRow(102, RawInputModifiers.Control);
        SetStatus("stopped");
        var (start, stop) = (BulkButton("MainWindow_33").IsEffectivelyEnabled, BulkButton("MainWindow_35").IsEffectivelyEnabled);
        SetStatus("running");
        _c.Check("고른 채로 게스트가 꺼지면", "단추도 따라감 — 시작만", $"시작 {start} · 강제 정지 {stop}", start && !stop);
        Press(Key.Escape);

        ClickRow(100);
        ClickRow(200, RawInputModifiers.Shift);
        _c.Check("Shift 로 여러 대", "100~200", string.Join(",", _main.SelectedGuests.Select(g => g.VmId)), _main.SelectedGuests.Count == 4);
        Press(Key.Escape);

        void SetStatus(string status)
        {
            foreach (var vmid in new[] { 101, 102 }) _c.Fake($"vmid={vmid}&status={status}", "guest");
            Reload();
        }
    }

    // ---- 정렬

    private static void Sort(AppSettingsStore store)
    {
        Click(Header("MainWindow_40"));
        _c.Pump(200);
        _c.Check("이름 정렬", "db-01 이 맨 위", Rows(), Rows().StartsWith("db-01,debian-12-template,dns"));
        Click(Header("MainWindow_42"));
        var byStatus = Rows();
        Click(Header("CPU"));
        Click(Header("CPU"));
        _c.Pump(200);
        _c.Shot("main-sorted");
        _c.Check("상태·CPU 정렬", "실행 중이 위 · CPU 는 큰 것부터", $"{byStatus} | {Rows()}",
            byStatus.EndsWith("debian-12-template") && Rows().StartsWith("db-01"));
        var settings = Result(store.LoadAsync());
        _c.Check("정렬 저장", "CPU 내림차순", $"{settings.GuestSortColumn} {settings.GuestSortDescending}",
            settings is { GuestSortColumn: "CpuUsagePercent", GuestSortDescending: true });

        // 긴 목록 — 값이 바뀌면 다시 정렬하되 고른 줄과 스크롤은 그대로
        _c.Fake("extra_guests=60");
        Reload();
        Click(Header("VMID"));
        _c.Pump(200);
        Grid.ScrollIntoView(_main.Guests.First(g => g.VmId == 5030), null);
        _c.Pump(300);
        ClickRow(5030);
        _c.Pump(500);
        var top = FirstRow();
        _c.Fake("trouble=1");
        Reload();
        _c.Pump(300);
        _c.Shot("main-long-list");
        _c.Check("새로 고친 뒤", "고른 줄(5030)과 맨 윗줄 그대로", $"{(Grid.SelectedItem as PveResource)?.VmId} · {top} → {FirstRow()}",
            Grid.SelectedItem is PveResource { VmId: 5030 } && FirstRow() == top);

        _c.Window.MouseWheel(Center(Grid), new Vector(0, 200));
        _c.Fake("guest_cpu=5030:0.6");
        Reload();
        _c.Pump(300);
        _c.Check("고른 줄에서 먼 곳을 보는 중", "고른 게스트의 값이 바뀌어도 보던 자리 그대로", $"{_main.SelectedGuest?.CpuUsagePercent:F0}% · 맨 윗줄 {FirstRow()}",
            _main.SelectedGuest is { VmId: 5030, CpuUsagePercent: > 59 } && FirstRow() == "web-01");

        Click(Header("CPU"));
        Click(Header("CPU"));
        _c.Window.MouseWheel(Center(Grid), new Vector(0, 200));
        var first = FirstRow();
        _c.Fake("guest_cpu=200:0.99");
        Reload();
        _c.Pump(200);
        _c.Check("값이 바뀌면", "CPU 가 커진 dns 가 맨 위로", $"{first} → {FirstRow()}", first == "db-01" && FirstRow() == "dns");
        _c.Fake("guest_cpu=&trouble=0");
        Reload();
        Press(Key.Escape);
    }

    // ---- 손가락(태블릿)

    private static void Touch()
    {
        // 손가락이 닿아 있는 사이에 새로 고쳐져도 누른 줄이 골라진다
        Tap(() => Row(101), Reload);
        var tapped = _main.SelectedGuest?.VmId;
        var top = FirstRow();
        var from = Center(Row(102));
        var finger = _c.Window.TouchBegin(from, RawInputModifiers.None);
        for (var i = 1; i <= 10; i++)
        {
            _c.Window.TouchMove(finger, from - new Vector(0, 10 * i), RawInputModifiers.None);
            _c.Pump(16);
        }

        _c.Window.TouchEnd(finger, from - new Vector(0, 100), RawInputModifiers.None);
        _c.Pump(800);
        _c.Check("누르기와 밀기", "누르면 고르고, 밀면 목록만 움직임", $"{tapped} → {_main.SelectedGuest?.VmId} · {top} → {FirstRow()}",
            tapped == 101 && _main.SelectedGuest?.VmId == 101 && top != FirstRow());

        _c.Window.MouseWheel(Center(Grid), new Vector(0, 200));
        _c.Pump(200);
        // 다른 게스트(101)를 보는 중에 길게 누르면 — 메뉴의 동작이 앞의 게스트에 가면 안 된다
        var menu = LongPress(102);
        _c.Check("길게 누르기", "그 줄(102)을 고르고 그 게스트의 메뉴가 열림", $"{_main.SelectedGuest?.VmId} · {string.Join("/", menu)}",
            _main.SelectedGuest?.VmId == 102 && menu.Contains(L.T("GuestLife_Delete")));
        Tap(() => Row(101));

        Tap(() => Find<ToggleButton>("TapSelectButton"));
        Tap(() => Row(102));
        Tap(() => Row(200));
        _c.Shot("main-tap-select");
        var picked = string.Join(",", _main.SelectedGuests.Select(g => g.VmId));
        menu = LongPress(102);
        _c.Check("여러 대를 고른 채 길게 누르기", "고른 것을 그대로 두고 한꺼번에 하는 메뉴", $"{_main.SelectedGuests.Count}개 · 표 {Grid.SelectedItems.Count}개 · {string.Join("/", menu)}",
            _main.SelectedGuests.Count == 3 && Grid.SelectedItems.Count == 3 && menu.Contains(L.T("Main2_ClearSelection")));
        Tap(() => Row(102));
        var left = string.Join(",", _main.SelectedGuests.Select(g => g.VmId));
        _c.Check("[여러 개 선택]", "누를 때마다 더하고, 다시 누르면 뺌", $"{picked} → {left}", picked == "101,102,200" && left == "101,200");
        Tap(() => BulkButton("Main2_ClearSelection"));
        _c.Check("선택 해제", "모두 풀리고 한 개 고르기로 돌아감", $"{_main.SelectedGuests.Count}개 · {Find<ToggleButton>("TapSelectButton").IsChecked}",
            _main.SelectedGuests.Count == 0 && Find<ToggleButton>("TapSelectButton").IsChecked == false);
    }

    /// <param name="target">기다린 뒤에 찾는다 — 그사이 새로 고침이 줄을 옮길 수 있다.</param>
    /// <param name="during">손가락을 떼기 전에 할 일.</param>
    private static void Tap(Func<Visual> target, Action? during = null)
    {
        _c.Pump(600); // 앞의 누르기와 더블탭으로 묶이지 않게
        var at = Center(target());
        var finger = _c.Window.TouchBegin(at, RawInputModifiers.None);
        during?.Invoke();
        _c.Window.TouchEnd(finger, at, RawInputModifiers.None);
        _c.Pump(300);
    }

    /// <returns>길게 눌러 열린 메뉴의 항목(읽고 닫는다).</returns>
    private static List<string> LongPress(int vmid)
    {
        var items = new List<string>();
        Tap(() => Row(vmid), () =>
        {
            WaitForMenu();
            items = MenuTexts();
            _c.Shot("main-long-press");
        });
        Tap(() => Find<TextBlock>("StatusText")); // 바깥을 눌러 닫는다
        return items;
    }

    private static void WaitForMenu()
    {
        _c.WaitFor(() =>
        {
            Dispatcher.UIThread.Post(() => { }); // 헤드리스는 할 일이 있을 때만 타이머(길게 누르기)를 돌린다
            return MenuTexts().Count > 0;
        }, 3000);
    }

    // ---- 작업 탭

    private static void TaskList()
    {
        Press(Key.D4, RawInputModifiers.Control);
        _c.Pump(400);
        _c.Shot("main-tasks");
        var tasks = Find<DataGrid>("TaskGrid");
        var texts = tasks.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToHashSet();
        _c.Check("작업 목록", "종류·대상 이름과 상태가 한국어", $"VM 시작 {texts.Contains("VM 시작")} · 100 web-01 {texts.Contains("100 web-01")} · 완료 {texts.Contains("완료")}",
            texts.Contains(L.T("TaskType_qmstart")) && texts.Contains("100 web-01") && texts.Contains(L.T("TaskStatus_Ok")));

        Click(Chip("TaskStatus_Failed"));
        _c.Pump(200);
        _c.Shot("main-tasks-failed");
        var failed = _main.VisibleTasks.ToList();
        var reason = tasks.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text?.Contains("timeout") == true);
        _c.Check("실패 칩", "실패한 작업만, 까닭이 보임", $"{failed.Count}줄 · {reason?.Text}",
            failed.Count > 0 && failed.All(t => t.Status.Contains("ERROR") || t.Status.Contains("signal")) && reason is not null);

        Press(Key.Escape);
        Press(Key.F, RawInputModifiers.Control);
        _c.Window.KeyTextInput("dns " + L.T("TaskType_vzdump"));
        _c.Pump(200);
        _c.Check("작업 검색", "게스트 이름과 작업 이름으로 한 줄", string.Join(",", _main.VisibleTasks.Select(t => t.Type)),
            _main.VisibleTasks.Count == 1 && _main.VisibleTasks[0].Type == "vzdump");

        Click(tasks.GetVisualDescendants().OfType<DataGridRow>().First(r => r.IsVisible));
        Press(Key.Enter);
        _c.WaitFor(() => _c.Nav.CurrentPage?.DataContext is TaskLogViewModel);
        var log = _c.Nav.CurrentPage?.DataContext is TaskLogViewModel;
        Back();
        _c.Check("작업에서 Enter", "로그가 열림", $"{log}", log);

        // 검색어를 한 번에 바꾸면 남는 줄이 앞으로 옮겨진다 — 표는 옮긴 알림을 듣지 않는다
        var results = new List<string>();
        foreach (var vmid in new[] { "100", "102" })
        {
            Press(Key.F, RawInputModifiers.Control);
            _c.Window.KeyTextInput(vmid);
            var picked = Shown<PveTask>(tasks).First(t => t.Type == "qmstart");
            Click(tasks.GetVisualDescendants().OfType<DataGridRow>().First(r => r.IsVisible && r.DataContext == picked));
            Press(Key.F, RawInputModifiers.Control);
            _c.Window.KeyTextInput(L.T("TaskType_qmstart"));
            var inOrder = Shown<PveTask>(tasks).SequenceEqual(_main.VisibleTasks) && _main.VisibleTasks.Count > 2;
            results.Add($"{vmid}: 순서 {(inOrder ? "맞음" : "어긋남")} · 고른 줄 {(_main.SelectedTask == picked ? "그대로" : "풀림")}");
        }

        _c.Check("검색어 바꾸기", "새 작업부터 차례대로 · 고른 줄은 그대로", string.Join(", ", results),
            results.All(r => r.Contains("맞음") && r.Contains("그대로")));
        Press(Key.Escape);

        // 도는 작업 — 진행 중 칩과 탭 배지. 마지막에 서버를 떠날 때까지 돈다
        _c.Fake("power_ms=600000");
        var guest = _main.Guests.First(g => g.VmId == 101);
        using (WriteConfirmation.Begin("test", confirmed: true))
            Finish(_c.Session.Api.RebootGuestAsync(guest.Node, guest.Kind, guest.VmId));
        _c.Fake("running=100&kind=vncproxy", "main2");
        Reload();
        Click(Chip("TaskStatus_Running"));
        _c.Pump(200);
        _c.Shot("main-tasks-running");
        _c.Check("진행 중 칩", "도는 작업 하나 · 배지 1 — 열어 둔 콘솔은 세지 않음", $"{string.Join(",", _main.VisibleTasks.Select(t => t.Type))} · {Find<TextBlock>("TaskBadge").Text}",
            _main.VisibleTasks.Count == 1 && _main.VisibleTasks[0].Type == "qmreboot" && Find<TextBlock>("TaskBadge").Text == "1");
        _c.Fake("running=", "main2");
        Press(Key.Escape);
    }

    // ---- 복사

    /// <summary>작업·스토리지 표와 최근 작업 — 관리 창의 표처럼 오른쪽 메뉴와 Ctrl+C 로 복사하고, 그려서 보이는 칸도 빠지지 않는다.</summary>
    private static void Copying()
    {
        Press(Key.D4, RawInputModifiers.Control);
        CheckTask("작업 표", Find<DataGrid>("TaskGrid"), "main-task-menu");

        Press(Key.D3, RawInputModifiers.Control);
        var meter = Find<DataGrid>("StorageGrid").GetVisualDescendants().OfType<UsageMeter>().First(m => m is { IsEffectivelyVisible: true, Bar.Percent: > 0 });
        var (value, line, byKey) = Copies(meter, "main-storage-menu");
        _c.Check("스토리지 표의 복사", "값은 사용량 그대로, 줄은 상태와 사용량까지 · Ctrl+C 도 같음", $"{value} | {line.Replace('\t', '|')} | 같음 {byKey == line}",
            value == meter.Bar.Text && line.Contains($"\t{L.T("Status_Available")}\t") && line.Contains($"\t{value}\t") && byKey == line);

        Press(Key.D1, RawInputModifiers.Control);
        Click(Find<TaskChip>("TaskChip"));
        _c.Pump(400);
        CheckTask("최근 작업", Find<RecentTaskList>("TaskDock"), "main-recent-menu");
        Click(Find<TaskChip>("TaskChip"));
    }

    private static void CheckTask(string name, Control list, string shot)
    {
        var reason = list.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text?.Contains("timeout") == true);
        var task = (PveTask)reason.DataContext!;
        var why = ErrorText.Explain(task.Status);
        var (value, line, byKey) = Copies(reason, shot);
        _c.Check($"{name}의 복사", "값은 까닭 그대로, 줄은 상태·걸린 시간·까닭까지 · Ctrl+C 도 같고 알림", $"{value} | {line.Replace('\t', '|')} | 같음 {byKey == line} · {Dialogs.ToastText}",
            value == why && line.StartsWith($"{L.T("TaskStatus_Failed")}\t") && line.Contains($"\t{why.Replace('\n', ' ')}") && line.Split('\t').All(text => text.Length > 0)
            && byKey == line && Dialogs.ToastText == L.T("Common_Copied"));
        var number = Copy(reason, "Mb_CopyTaskNumber");
        _c.Check($"{name}의 작업 번호", "UPID", number, number == task.Upid);
        if (list is not DataGrid grid || !PlatformInfo.IsTouch) return;

        // 손가락으로는 잘린 글을 올려서 볼 수 없다
        Tap(() => reason, WaitForMenu);
        _c.Pump(300);
        ClickMenu(L.T("Dialog_Details"));
        _c.WaitFor(() => Dialogs.IsSheetOpen);
        _c.Pump(400);
        _c.Shot($"{shot}-details");
        var texts = Dialogs.Sheet!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        _c.Check($"{name}의 [자세히]", "모든 열과 까닭 전체", string.Join(" | ", texts),
            grid.Columns.All(column => texts.Contains((string)column.Header)) && texts.Contains(why));
        Dialogs.HandleBack();
        _c.Pump(400);
    }

    /// <summary>오른쪽 클릭(태블릿은 길게 누르기) 메뉴의 [값 복사][줄 복사]와 Ctrl+C 로 얻은 글.</summary>
    private static (string Value, string Line, string ByKey) Copies(Control cell, string shot)
    {
        var value = Copy(cell, "Tables_CopyValue", shot);
        var line = Copy(cell, "Tables_CopyRow"); // 이때 그 줄이 골라져 있다
        ((InputElement?)cell.FindAncestorOfType<ListBoxItem>() ?? cell.FindAncestorOfType<DataGrid>()!).Focus();
        return (value, line, CopyByKey());
    }

    private static string Copy(Control cell, string key, string? shot = null)
    {
        if (PlatformInfo.IsTouch) Tap(() => cell, WaitForMenu);
        else Click(Center(cell), button: MouseButton.Right);
        _c.Pump(300);
        if (shot is not null) _c.Shot(shot);
        ClickMenu(L.T(key));
        return Result(_c.Window.Clipboard!.TryGetTextAsync()) ?? "없음";
    }

    private static string CopyByKey()
    {
        Dialogs.Toast("-");
        Press(Key.C, RawInputModifiers.Control);
        return Result(_c.Window.Clipboard!.TryGetTextAsync()) ?? "없음";
    }

    // ---- 노드 · 스토리지

    private static void NodesAndStorages()
    {
        _c.Fake("trouble=1");
        Reload();
        Press(Key.D1, RawInputModifiers.Control);
        _c.Pump(400);
        _c.Shot("main-trouble");
        Click(Problem("pve3"));
        _c.Pump(300);
        _c.Shot("main-node-offline");
        _c.Check("꺼진 노드 문제", "노드 탭의 pve3 · [깨우기] · 앞 노드의 그래프는 없음",
            $"탭 {_main.NavIndex} · {_main.SelectedNode?.Node} · {string.Join(",", _main.SelectedNodeActions.Select(a => a.LabelKey))} · 그래프 {_main.NodeUsage is not null}",
            _main is { NavIndex: 1, SelectedNode.Node: "pve3", SelectedNodeActions: [{ LabelKey: "NodeWake_Button" }], NodeUsage: null });

        _c.Fake("wake_fail=1");
        Click(TextButton("NodeWake_Button"));
        Confirm(); // 켜진 노드에 보내는 요청이라 통신 계층이 묻는다
        _c.WaitFor(() => Dialogs.Current?.Message.Contains("pve3") == true && Dialogs.Current.Message.Contains("WoL"));
        _c.Shot("main-wake-failed");
        var failure = Dialogs.Current?.Message;
        Dialogs.Current?.ConfirmCommand.Execute(null);
        _c.Pump(200);
        _c.Check("깨우기 실패", "까닭을 창으로 알림", failure ?? "없음", failure?.Contains("WoL") == true);

        _main.SelectedNode = _main.Nodes.First(n => n.Node == "pve2");
        _c.Pump(800);
        _c.Shot("main-node-busy");

        Press(Key.D1, RawInputModifiers.Control);
        Click(Problem("backup"));
        _c.Pump(400);
        _c.Shot("main-storage-full");
        var row = Find<DataGrid>("StorageGrid").GetVisualDescendants().OfType<DataGridRow>()
            .First(r => r.DataContext is PveStorage { Storage: "backup" });
        var bar = row.GetVisualDescendants().OfType<ProgressBar>().Single();
        _c.Check("찬 스토리지 문제", "스토리지 탭의 backup 줄 · 막대 96% 빨강", $"탭 {_main.NavIndex} · {_main.SelectedStorage?.Storage} · {bar.Value:F0}% {bar.Foreground}",
            _main.NavIndex == 2 && _main.SelectedStorage?.Storage == "backup" && bar.Value > 95 && $"{bar.Foreground}" == "#fff48771");

        Press(Key.D3, RawInputModifiers.Control);
        Click(row);
        Press(Key.Enter);
        _c.WaitFor(() => !ReferenceEquals(_c.Nav.CurrentPage?.DataContext, _main));
        var opened = !ReferenceEquals(_c.Nav.CurrentPage?.DataContext, _main);
        Back();
        _c.Check("스토리지에서 Enter", "콘텐츠 화면이 열림", $"{opened}", opened);
        Press(Key.D1, RawInputModifiers.Control);
        _c.Fake("trouble=0");
        Reload();
    }

    private static void DatacenterSearch()
    {
        _main.OpenDatacenterCommand.Execute(null);
        _c.WaitFor(() => _c.Nav.CurrentPage?.GetVisualDescendants().OfType<DataGridRow>().Any(r => r.IsVisible) == true);
        _c.Pump(500);
        // PC 의 첫 탭은 요약이다 — 메뉴에서 검색을 고른다
        Click(_c.Nav.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == L.T("DcTab_Search")));
        _c.WaitFor(() => _c.Nav.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "web-01"));
        _c.Pump(300);
        _c.Shot("main-datacenter-search");
        var before = _c.Nav.CurrentPage;
        var row = before!.GetVisualDescendants().OfType<DataGridRow>().First(r => r.IsVisible
            && r.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "web-01"));
        DoubleClick(Center(row));
        _c.WaitFor(() => !ReferenceEquals(_c.Nav.CurrentPage, before));
        _c.Pump(800);
        _c.Shot("main-datacenter-opened");
        var title = (_c.Nav.CurrentPage as Page)?.Header?.ToString();
        var opened = !ReferenceEquals(_c.Nav.CurrentPage, before);
        Back();
        Back();
        _c.Check("데이터센터 검색에서 열기", "web-01 화면", title ?? "안 열림", opened && title?.Contains("web-01") == true);
    }

    /// <summary>휴대폰 — 검색 카드의 제목은 이름이고, 누르면 그 게스트가 열린다.</summary>
    private static void PhoneSearch()
    {
        Finish(_c.Cluster.OpenDatacenterCommand.ExecuteAsync(null));
        _c.Pump(800);
        Tap(() => Text(_c.Nav.CurrentPage!, L.T("DcTab_Search")));
        _c.WaitFor(() => HasText(_c.Nav.CurrentPage!, "web-01"));
        _c.Pump(800);
        _c.Shot("main-phone-search");
        Tap(() => Text(_c.Nav.CurrentPage!, "web-01"));
        _c.WaitFor(() => _c.Nav.CurrentPage?.DataContext is GuestDetailViewModel);
        _c.Pump(800);
        _c.Shot("main-phone-opened");
        var opened = (_c.Nav.CurrentPage?.DataContext as GuestDetailViewModel)?.Guest.Name;
        _c.Check("휴대폰 데이터센터 검색", "web-01 상세가 열림", opened ?? "안 열림", opened == "web-01");
    }

    private static TextBlock Text(Visual root, string text)
    {
        return root.GetVisualDescendants().OfType<TextBlock>().Last(t => t.IsEffectivelyVisible && t.Text == text);
    }

    // ---- 창 크기

    /// <summary>넓은 창과 가장 작은 창, 다시 처음 크기 — 단추가 겹치거나 창 밖으로 나가지 않고 표를 옆으로 밀 일이 없다.</summary>
    private static void Sizes()
    {
        var (width, height) = (_c.Window.Width, _c.Window.Height);
        var smallest = PlatformInfo.IsTouch ? new Size(800, 1280) : new Size(900, 600);
        foreach (var size in new[] { new Size(1600, 900), smallest, new Size(width, height) })
        {
            (_c.Window.Width, _c.Window.Height) = (size.Width, size.Height);
            _c.Pump(400);
            var name = $"{size.Width:F0}";
            var bad = new List<string>();
            _c.Shot($"main-{name}-overview");
            bad.AddRange(Misplaced());
            bad.AddRange(new[] { "GroupPicker", "TemplateCheck" }.Where(x => !Visible(x)).Select(x => $"{x} 없음"));
            ClickRow(101);
            _c.Pump(600);
            _c.Shot($"main-{name}-detail");
            bad.AddRange(Misplaced());
            ClickRow(102, RawInputModifiers.Control);
            _c.Shot($"main-{name}-bulk");
            bad.AddRange(Misplaced());
            if (!Visible("BulkBar")) bad.Add("두 대를 고르지 못함");
            Press(Key.Escape);
            foreach (var (key, tab) in new[] { (Key.D2, "nodes"), (Key.D3, "storages"), (Key.D4, "tasks") })
            {
                Press(key, RawInputModifiers.Control);
                _c.Pump(300);
                _c.Shot($"main-{name}-{tab}");
                bad.AddRange(Misplaced());
                if (tab == "nodes" && size.Width > width) DragSplitter(new Vector(400, 0)); // 넓혀 둔 노드 목록이 작은 창에서 오른쪽을 밀어내지 않게
            }

            Press(Key.D1, RawInputModifiers.Control);
            _c.Check($"창 {size.Width:F0}x{size.Height:F0}", "겹치거나 밖으로 나가거나 빠진 단추 · 가로 스크롤 막대 없음",
                bad.Count == 0 ? "없음" : string.Join(" / ", bad.Distinct()), bad.Count == 0);
        }
    }

    /// <summary>창 밖으로 나갔거나 다른 단추와 겹친 단추, 옆으로 밀어야 다 보이거나 아래가 잘린 표.</summary>
    private static List<string> Misplaced()
    {
        var spots = _c.Window.GetVisualDescendants().OfType<Control>()
            .Where(x => x is TextBox or Button or ToggleButton && x.IsEffectivelyVisible && x.Bounds.Width > 0
                        && !x.GetVisualDescendants().OfType<Button>().Any()
                        && !x.GetVisualAncestors().Any(a => a is DataGrid or ScrollBar))
            .Select(x => (Name: x.Name ?? x.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text ?? x.GetType().Name,
                Area: x.GetVisualAncestors().OfType<ScrollContentPresenter>().Aggregate(AreaOf(x), (area, view) => area.Intersect(AreaOf(view)))))
            .Where(x => x.Area is { Width: > 0, Height: > 0 }).ToList(); // 굴려서 보는 곳의 아래쪽은 보이는 만큼만
        var width = _c.Window.Bounds.Width;
        var grids = _c.Window.GetVisualDescendants().OfType<DataGrid>().Where(g => g.IsEffectivelyVisible).ToList();
        var bottom = Find<TextBlock>("StatusText").TranslatePoint(default, _c.Window)!.Value.Y;
        return spots.Where(a => a.Area.X < 0 || a.Area.Right > width + 1).Select(a => $"{a.Name} 창 밖")
            .Concat(spots.SelectMany((a, i) => spots.Skip(i + 1)
                .Where(b => a.Area.Intersect(b.Area) is { Width: > 1, Height: > 4 }) // 손가락으로 누르는 곳은 보이는 것보다 조금 크다
                    .Select(b => $"{a.Name}+{b.Name}")))
            .Concat(grids.Where(g => g.GetVisualDescendants().OfType<ScrollBar>()
                .Any(b => b is { Orientation: Orientation.Horizontal, IsVisible: true })).Select(g => $"{g.Name} 가로 스크롤"))
            .Concat(grids.Where(g => g.TranslatePoint(new Point(0, g.Bounds.Height), _c.Window)!.Value.Y > bottom)
                .Select(g => $"{g.Name} 아래 잘림"))
            .ToList();
    }

    private static Rect AreaOf(Control control) => new(control.TranslatePoint(default, _c.Window)!.Value, control.Bounds.Size);

    // ---- 연결

    private static void Connection()
    {
        _c.Fake("resources_fail=1");
        Reload();
        _c.Pump(300);
        _c.Shot("main-lost");
        var lost = Find<TextBlock>("ConnectionText").Text;
        _c.Fake("resources_fail=0");
        Press(Key.F5);
        _c.WaitFor(() => !_main.IsConnectionLost);
        _c.Pump(200);
        var back = Find<TextBlock>("ConnectionText").Text;
        _c.Check("연결 끊김", "마지막 갱신 시각이 보이고 F5 로 회복되면 돌아옴", $"{lost} → {back}",
            lost!.StartsWith(L.T("Main2_LostSince", "")) && lost.Length > 20 && back == L.T("Main_ConnectedTo", "fake"));

        _main.StatusMessage = "다른 문구";
        Reload();
        _c.Check("상태 줄", "새로 고침이 문구를 덮지 않음", _main.StatusMessage, _main.StatusMessage == "다른 문구");

        _c.Fake("tasks_forbidden=1");
        Reload();
        Press(Key.D4, RawInputModifiers.Control);
        _c.Pump(200);
        _c.Shot("main-tasks-forbidden");
        _c.Check("작업 권한 없음", "작업 탭에만 까닭이 보이고 연결은 그대로", $"{Find<TextBlock>("ErrorText").Text} · 끊김 {_main.IsConnectionLost}",
            Visible("ErrorText") && Find<TextBlock>("ErrorText").Text!.Length > 10 && !_main.IsConnectionLost);
        Press(Key.D1, RawInputModifiers.Control);
        _c.Fake("tasks_forbidden=0");

        _c.Fake("resources_empty=1");
        Reload();
        _c.Pump(300);
        _c.Shot("main-no-guests");
        var note = Find<EmptyNote>("NoGuestsNote");
        Click(note.GetVisualDescendants().OfType<Button>().Single());
        _c.Pump(300);
        _c.Shot("main-no-guests-create");
        _c.Check("게스트 없음", "안내와 [새 게스트] 메뉴", $"{note.Text} · {string.Join("/", MenuTexts())}", MenuTexts().Count > 0);
        Press(Key.Escape);
        _c.Fake("resources_empty=0");
        Reload();
    }

    /// <summary>작업이 실패하면 알림 하나 — 같은 까닭을 창으로 또 보이지 않는다.</summary>
    private static void DeleteFailed()
    {
        _c.Fake("vmid=102&status=stopped", "guest");
        _c.Fake("guest_task_ms=300&guest_task_fail=qmdestroy");
        Reload();
        ClickRow(102);
        _main.RunLifecycleCommand.Execute("GuestLife_Delete");
        _c.WaitFor(() => Dialogs.IsSheetOpen);
        _c.Pump(300);
        Screen.Type(_c, Dialogs.Sheet!.GetVisualDescendants().OfType<TextBox>().Last(b => b.IsEffectivelyVisible), "win11-test");
        Screen.Submit(_c);
        _c.WaitFor(() => Dialogs.Notices.Count > 0, 15000);
        _c.Pump(800);
        _c.Shot("main-delete-failed");
        _c.Check("삭제 작업 실패", "남는 알림 하나, 창은 없음", $"알림 {Dialogs.Notices.Count} · 창 '{Dialogs.Current?.Message}'",
            Dialogs.Notices.Count == 1 && Dialogs.Current is null && _main.Guests.Any(g => g.VmId == 102));
        Dialogs.Notices.FirstOrDefault()?.CloseCommand.Execute(null);
        _c.Fake("guest_task_ms=600&guest_task_fail=0");
        Press(Key.Escape);
    }

    private static void Leave()
    {
        // 앞에서 건 재부팅이 아직 돈다
        Click(TextButton("MainWindow_01"));
        _c.WaitFor(() => Dialogs.IsDialogOpen);
        var text = Dialogs.Current?.Message;
        _c.Shot("main-leave");
        Dialogs.Current?.CancelCommand.Execute(null);
        _c.Pump(300);
        _c.Check("서버 전환", "도는 작업이 있으면 묻고, 취소하면 그대로", $"{text} · 떠남 {_main.IsRemoved}",
            text == L.T("Main2_LeaveRunning", 1) && !_main.IsRemoved);

        // 첫 목록을 읽기 전 모습 — 같은 연결로 메인 화면을 하나 더 연다
        _c.Fake("resources_delay_ms=2500");
        Finish(AppServices.Navigator.PushAsync(new ClusterViewModel(_c.Session)));
        var second = (MainViewModel)_c.Nav.CurrentPage!.DataContext!;
        _c.Pump(500);
        _c.Shot("main-loading");
        _c.Check("읽는 중", "빈 목록 안내 대신 진행 표시", $"읽는 중 {second.IsLoading} · 게스트 없음 {second.HasNoGuests}",
            second is { IsLoading: true, HasNoGuests: false });
        _c.Fake("resources_delay_ms=0");
        _c.WaitFor(() => second.IsLoaded);
        var usages = Shown<PveResource>(Grid).Select(g => g.CpuUsagePercent).ToList();
        _c.Check("저장한 정렬", "새로 연 화면도 CPU 큰 것부터", string.Join(" ", usages.Take(4).Select(u => $"{u:F0}%")),
            usages[0] > usages[^1] && usages.SequenceEqual(usages.OrderDescending()));
        Press(Key.D3, RawInputModifiers.Control);
        var empty = _c.Window.GetVisualDescendants().OfType<EmptyNote>().Any(n => n.IsEffectivelyVisible);
        _c.Check("처음 읽은 뒤", "스토리지 목록이 있고 '없음' 안내는 없음", $"{second.Storages.Count}개 · 안내 {empty}",
            second.Storages.Count > 0 && !empty);

        // 전원 요청의 답을 기다리는 동안 떠난다 — 아직 작업은 아니지만 묻고, 끊긴 요청으로 앱이 죽지 않는다
        Press(Key.D1, RawInputModifiers.Control);
        _c.Fake("stop_answer_ms=2000");
        ClickRow(second.Guests.First(g => g.IsPoweredOn && g.VmId != 101).VmId); // 101 을 끄면 돌던 재부팅이 중단되어 세는 수가 바뀐다
        second.PowerCommand.Execute(GuestPowerAction.Stop);
        Confirm();
        _c.Pump(300);
        var tasks = _c.Session.Tasks.RunningCount;
        Click(TextButton("MainWindow_01"));
        _c.WaitFor(() => Dialogs.IsDialogOpen);
        text = Dialogs.Current?.Message;
        Confirm();
        _c.WaitFor(() => _main.IsRemoved);
        _c.Pump(2500);
        _c.Check("서버 전환 확인", "보내는 중인 요청도 세어 묻고, 서버 목록으로 돌아가 화면이 정리됨", $"작업 {tasks} · {text} · {_main.IsRemoved}/{second.IsRemoved} · 창 '{Dialogs.Current?.Message}'",
            tasks == 1 && text == L.T("Main2_LeaveRunning", 2) && _main.IsRemoved && second.IsRemoved && Dialogs.Current is null);
    }

    // ---- 화면에서 찾기 · 누르기

    private static DataGrid Grid => Find<DataGrid>("GuestGrid");

    /// <summary>이름으로 찾는다 — 탭마다 같은 이름(검색 칸·개수)이 있어 보이는 것을 먼저 고른다.</summary>
    private static T Find<T>(string name) where T : Control
    {
        return _c.Window.GetVisualDescendants().OfType<T>().Where(x => x.Name == name).OrderBy(x => x.IsEffectivelyVisible).Last();
    }

    private static bool Visible(string name) => Find<Control>(name).IsEffectivelyVisible;

    private static bool HasText(Visual visual, string text)
    {
        return visual.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text);
    }

    private static RadioButton Chip(string key)
    {
        return _c.Window.GetVisualDescendants().OfType<RadioButton>().First(x => x.IsEffectivelyVisible && HasText(x, L.T(key)));
    }

    private static Button TextButton(string key)
    {
        return _c.Window.GetVisualDescendants().OfType<Button>().First(x => x.IsEffectivelyVisible && HasText(x, L.T(key)));
    }

    private static Button BulkButton(string key)
    {
        return Find<WrapPanel>("BulkBar").GetVisualDescendants().OfType<Button>().First(x => HasText(x, L.T(key)));
    }

    private static Button Problem(string name)
    {
        return Find<ItemsControl>("ProblemList").GetVisualDescendants().OfType<Button>()
            .First(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(name) == true));
    }

    private static DataGridColumnHeader Header(string key)
    {
        return Grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => h.Content as string == L.T(key));
    }

    private static DataGridRow Row(int vmid)
    {
        return Grid.GetVisualDescendants().OfType<DataGridRow>()
            .First(r => r.IsVisible && r.DataContext is PveResource guest && guest.VmId == vmid);
    }

    /// <summary>화면에 보이는 순서대로 게스트 이름.</summary>
    private static string Rows() => string.Join(",", Shown<PveResource>(Grid).Select(g => g.Name));

    /// <summary>표에 보이는 줄을 위에서부터.</summary>
    private static List<T> Shown<T>(DataGrid grid)
    {
        _c.Pump(200);
        return grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsVisible)
            .OrderBy(r => r.TranslatePoint(default, grid)!.Value.Y).Select(r => r.DataContext).OfType<T>().ToList();
    }

    private static string FirstRow() => Rows().Split(',')[0];

    private static string Names() => string.Join(",", _main.VisibleGuests.Select(g => g.Name));

    private static Point Center(Visual target)
    {
        return target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), _c.Window)!.Value;
    }

    private static void Click(Visual target) => Click(Center(target));

    private static void Click(Point at, RawInputModifiers mods = RawInputModifiers.None, MouseButton button = MouseButton.Left)
    {
        _c.Window.MouseMove(at, mods);
        _c.Window.MouseDown(at, button, mods);
        _c.Window.MouseUp(at, button, mods);
        _c.Pump(150);
    }

    private static void DoubleClick(Point at)
    {
        _c.Pump(600);
        _c.Window.MouseMove(at);
        for (var i = 0; i < 2; i++)
        {
            _c.Window.MouseDown(at, MouseButton.Left);
            _c.Window.MouseUp(at, MouseButton.Left);
            _c.Pump(20); // 사이에 배치가 바뀐다(상세가 열린다)
        }
    }

    /// <summary>보이는 나눔 손잡이를 끈다 — <paramref name="during" /> 은 놓기 전에 한다.</summary>
    private static void DragSplitter(Vector by, Action? during = null)
    {
        var from = Center(_c.Window.GetVisualDescendants().OfType<GridSplitter>().First(s => s.IsEffectivelyVisible));
        _c.Window.MouseMove(from);
        _c.Window.MouseDown(from, MouseButton.Left);
        _c.Window.MouseMove(from + by);
        _c.Pump(100);
        during?.Invoke();
        _c.Window.MouseUp(from + by, MouseButton.Left);
        _c.Pump(300);
    }

    private static void ClickRow(int vmid, RawInputModifiers mods = RawInputModifiers.None, MouseButton button = MouseButton.Left)
    {
        _c.Pump(600); // 앞 클릭과 더블클릭으로 묶이지 않게
        Grid.ScrollIntoView(_main.Guests.First(g => g.VmId == vmid), null); // 상세가 열려 있으면 화면 밖일 수 있다
        _c.Pump(100);
        var row = Row(vmid);
        Click(row.TranslatePoint(new Point(300, row.Bounds.Height / 2), _c.Window)!.Value, mods, button);
        _c.Pump(200);
    }

    private static void ClickSplit(string name)
    {
        Click(Find<SplitButton>(name).GetVisualDescendants().OfType<Button>().Last());
        _c.Pump(300);
    }

    private static List<string> MenuTexts()
    {
        return _c.Window.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsEffectivelyVisible)
            .Select(m => m.Header as string ?? "").ToList();
    }

    private static List<string> RedMenus()
    {
        return _c.Window.GetVisualDescendants().OfType<MenuItem>()
            .Where(m => m.IsEffectivelyVisible && m.Icon is Avalonia.Controls.Shapes.Path icon && ReferenceEquals(icon.Stroke, Application.Current!.FindResource("BrushErr")))
            .Select(m => m.Header as string ?? "").ToList();
    }

    /// <summary>101 의 메뉴 [복사 ▸ IP 복사 ▸ 주소] — 태블릿은 손가락으로.</summary>
    private static string CopyAddress(string address)
    {
        if (PlatformInfo.IsTouch) Tap(() => Row(101), WaitForMenu);
        else ClickRow(101, button: MouseButton.Right);
        _c.WaitFor(() => _main.HasGuestAddress);
        foreach (var text in new[] { L.T("Common_Copy"), L.T("Main2_CopyIp"), address })
        {
            _c.Pump(200);
            var item = _c.Window.GetVisualDescendants().OfType<MenuItem>().First(m => m.IsEffectivelyVisible && m.Header as string == text);
            if (text == address) _c.Shot("main-copy-ip-menu");
            if (PlatformInfo.IsTouch) Tap(() => item);
            else Click(item);
            TablesChecks.RunTimers(_c, 600); // 하위 메뉴는 늦게 열리고, 벗어나면 늦게 닫힌다
        }

        return Result(_c.Window.Clipboard!.TryGetTextAsync()) ?? "없음";
    }

    private static void ClickMenu(string text)
    {
        Click(_c.Window.GetVisualDescendants().OfType<MenuItem>().First(m => m.IsEffectivelyVisible && m.Header as string == text));
        _c.Pump(300);
    }

    private static void Confirm()
    {
        _c.WaitFor(() => Dialogs.IsDialogOpen);
        _c.Pump(200);
        Click(_c.Window.GetVisualDescendants().OfType<Button>().Last(b => b.Name == "ConfirmButton"));
    }

    private static void Press(Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        _c.Window.KeyPress(key, mods, PhysicalKey.None, null);
        _c.Window.KeyRelease(key, mods, PhysicalKey.None, null);
        _c.Pump(200);
    }

    private static void Back()
    {
        _c.WaitFor(() => !_c.Nav.IsNavigating); // 여는 중에는 뒤로 가기가 무시된다
        while (AppServices.Dialogs.HandleBack()) _c.Pump(100); // 콘솔의 조작 안내처럼 떠 있는 것부터 닫힌다
        Finish(AppServices.Navigator.PopAsync());
        _c.Pump(300);
    }

    /// <summary>바꾼 값을 화면에 옮긴다.</summary>
    private static void Reload()
    {
        Finish(_main.RefreshDataAsync());
        _c.Pump(200);
    }

    /// <summary>화면을 돌리며 기다린다 — 그냥 await 하면 화면이 멈춰 끝나지 않는다.</summary>
    private static void Finish(Task task)
    {
        _c.WaitFor(() => task.IsCompleted, 15000);
        task.GetAwaiter().GetResult();
    }

    private static T Result<T>(Task<T> task)
    {
        Finish(task);
        return task.Result;
    }

    /// <summary>가짜 서버의 POST 창구(/__fake/rdp 등).</summary>
    private static void Post(string path, string form)
    {
        using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });
        using var body = new StringContent(form, null, "application/x-www-form-urlencoded");
        http.PostAsync($"https://127.0.0.1:{_c.Port}/__fake/{path}", body).GetAwaiter().GetResult().EnsureSuccessStatusCode();
    }
}
