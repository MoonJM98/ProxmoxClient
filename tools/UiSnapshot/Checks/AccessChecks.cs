using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Login;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Terminal;

namespace UiSnapshot.Checks;

/// <summary>로그인·설정·대화상자·접근성 — 키보드는 실제 키 입력으로 확인한다.</summary>
public static class AccessChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        RowNamesCheck(c);
        await AnnounceAsync(c);
        await DialogKeysAsync(c);
        await SheetKeysAsync(c);
        await LeakAsync(c);
        await WindowsAsync(c);
        if (!c.Desktop) await LandscapeAsync(c);
        await IconOnlyAsync(c);
        await SettingsAsync(c);
        LanguageCheck(c);
        await WithKeptSecretsAsync(c, c.Desktop ? SignInAsync : SavedPasswordAsync);
        if (c.Desktop) await RegisterAsync(c);
        c.Check("화면 낭독기 이름", "찍은 화면 모두 이름 없는 단추·입력 칸·줄이 없음", string.Join(" / ", Nameless), Nameless.Count == 0);
    }

    private static readonly List<string> Nameless = [];

    private static void Shot(CheckContext c, string name)
    {
        c.Shot(name);
        Nameless.AddRange(Unnamed(c.Window).Select(unnamed => $"{name}: {unnamed}"));
    }

    /// <summary>
    ///     화면 낭독기가 읽을 이름이 없는(형식 이름만 나오는) 단추·입력 칸·줄 — OS 가 읽는 것과 같은 자동화 정보로 본다.
    ///     <c>AUDIT=1</c> 이면 저장하는 화면마다 적는다.
    /// </summary>
    public static IEnumerable<string> Unnamed(Control root)
    {
        foreach (var peer in Peers(ControlAutomationPeer.CreatePeerForElement(root)))
        {
            if (!SpokenTypes.Contains(peer.GetAutomationControlType()) || peer.IsOffscreen() || !peer.IsControlElement()) continue;

            var name = peer.GetName();
            if (peer is ControlAutomationPeer { Owner: ComboBox { SelectedItem: not null } } &&
                peer.GetProvider<ISelectionProvider>()?.GetSelection() is [var selected, ..] && NotSpoken(selected.GetName()))
                name = selected.GetName();
            if (!NotSpoken(name)) continue;

            var owner = (peer as ControlAutomationPeer)?.Owner;
            yield return $"{peer.GetAutomationControlType()} '{name}' | {owner?.GetType().Name}#{owner?.Name} {owner?.DataContext?.GetType().Name} in " +
                         string.Join("/", (owner?.GetVisualAncestors() ?? []).Take(5).Select(a => a.GetType().Name));
        }
    }

    private static readonly AutomationControlType[] SpokenTypes =
    [
        AutomationControlType.Button, AutomationControlType.CheckBox, AutomationControlType.ComboBox, AutomationControlType.Edit,
        AutomationControlType.Hyperlink, AutomationControlType.ListItem, AutomationControlType.MenuItem,
        AutomationControlType.RadioButton, AutomationControlType.Slider, AutomationControlType.Spinner,
        AutomationControlType.SplitButton, AutomationControlType.TabItem, AutomationControlType.TreeItem,
        AutomationControlType.DataItem
    ];

    private static bool NotSpoken(string? name)
    {
        return string.IsNullOrWhiteSpace(name) || name.Contains("ProxmoxClient.") || name.Contains("Avalonia.") || name.Contains(" { ") ||
               Regex.IsMatch(name, @"^[A-Z]\w+_\w+$") || name == "Go back"; // 언어 파일에 없는 글귀, Avalonia 가 적은 영어
    }

    private static IEnumerable<AutomationPeer> Peers(AutomationPeer peer)
    {
        if (peer is ScrollBarAutomationPeer) yield break; // 스크롤 막대 부품

        yield return peer;
        foreach (var child in peer.GetChildren())
        foreach (var found in Peers(child))
            yield return found;
    }

    /// <summary>목록 줄 — 색 점으로만 보이는 상태도 읽고, 상태가 바뀌면 따라 바뀐다.</summary>
    private static void RowNamesCheck(CheckContext c)
    {
        Shot(c, "main");
        var row = Peers(ControlAutomationPeer.CreatePeerForElement(c.Window)).First(p => p.IsControlElement() && !p.IsOffscreen() &&
            p is ControlAutomationPeer { Owner: (Button or DataGridRow) and { DataContext: PveResource { VmId: 100 } } });
        var guest = (PveResource)((ControlAutomationPeer)row).Owner.DataContext!;
        var running = row.GetName();
        guest.Status = "stopped";
        var stopped = row.GetName();
        guest.Status = "running";
        c.Check("게스트 줄 읽기", "이름·상태·번호·노드, 상태가 바뀌면 바뀜", $"{running} → {stopped}",
            running == $"web-01, {StatusNames.Resource("running")}, 100, pve1" && stopped == $"web-01, {StatusNames.Resource("stopped")}, 100, pve1");
    }

    /// <summary>뜬 것을 읽어 주는지 — 데스크톱은 LiveSetting 칸의 이름이 바뀌는 것을, 휴대폰은 헤드가 OS 알림으로 읽는다.</summary>
    private static async Task AnnounceAsync(CheckContext c)
    {
        var live = ControlAutomationPeer.CreatePeerForElement(Named<TextBlock>(c.Window, "Announcer"));
        List<string> read = [], announced = [];
        live.PropertyChanged += (_, e) =>
        {
            if (e.Property == AutomationElementIdentifiers.NameProperty && live.GetName() is { Length: > 0 } text) read.Add(text);
        };
        ScreenReader.Announce = announced.Add;
        Dialogs.Toast("저장했습니다");
        c.Pump(100);
        var notice = new Notice("작업 실패", "디스크가 가득 찼습니다");
        Dialogs.Notify(notice);
        c.Pump(100);
        notice.Close();
        var asked = Dialogs.ConfirmAsync("종료", "종료할까요?");
        c.Pump(150);
        Press(c, PhysicalKey.Escape);
        await c.Wait(asked);
        ScreenReader.Announce = null;
        c.Check("알림 읽기", "토스트·남는 알림·대화상자를 뜰 때 한 번씩", string.Join(" / ", read),
            read is ["저장했습니다", "작업 실패. 디스크가 가득 찼습니다", "종료. 종료할까요?"] && announced.SequenceEqual(read) &&
            live.GetLiveSetting() == AutomationLiveSetting.Polite);
    }

    private static DialogService Dialogs => AppServices.Dialogs;

    private static Control? Focused(TopLevel window)
    {
        return window.FocusManager?.GetFocusedElement() as Control;
    }

    private static string FocusName(TopLevel window)
    {
        return Focused(window) is { } control ? control.Name ?? control.GetType().Name : "없음";
    }

    private static void Press(CheckContext c, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        c.Window.KeyPressQwerty(key, modifiers);
        c.Window.KeyReleaseQwerty(key, modifiers);
        c.Pump(80);
    }

    private static void Click(CheckContext c, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseDown(at, MouseButton.Left);
        c.Window.MouseUp(at, MouseButton.Left);
        c.Window.MouseMove(new Point(1, 1)); // 그대로 두면 툴팁이 떠서 다음 누르기를 가린다
        c.Pump(150);
    }

    private static T Named<T>(TopLevel window, string name) where T : Control
    {
        return window.GetVisualDescendants().OfType<T>().First(x => x.Name == name);
    }

    /// <summary>휴대폰에서 글자를 감추고 그림만 남은 단추 — 화면이 뜬 뒤에 줄어도 이름이 남는다.</summary>
    private static async Task IconOnlyAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await Screen.OpenNodeAsync(c, "pve1", "NodeTab_Time");
        c.WaitFor(() => Screen.Shows(c, "Asia/Seoul"));
        c.Pump(300);
        Shot(c, "node-time");
        await Screen.HomeAsync(c, home);
    }

    // ---- F72 대화상자 키보드 ----

    private static async Task DialogKeysAsync(CheckContext c)
    {
        // 뒤 화면의 단추 — 누르면 스스로 꺼지고 대화상자를 연다(작업 단추와 같다)
        Task<bool>? asked = null;
        var button = new Button { Content = "뒤 단추", Name = "Back" };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            asked = Dialogs.ConfirmAsync("다시 시작", "VM 100 (web-01) 을 다시 시작할까요?", "다시 시작");
            await asked;
            button.IsEnabled = true;
        };
        var other = new TextBox { Name = "Other", PlaceholderText = "뒤 화면" };
        var item = new MenuItem { Header = "메뉴 항목" };
        item.Click += (_, _) => asked = Dialogs.ConfirmAsync("다시 시작", "메뉴에서 열기");
        var menu = new Button { Content = "메뉴", Name = "Menu", Flyout = new MenuFlyout { Items = { item } } };
        await c.Wait(AppServices.Navigator.PushViewAsync("키보드", new StackPanel { Spacing = 10, Children = { button, other, menu } }));
        c.Pump(300);
        button.Focus();

        // Enter 를 누르고 있으면 반복해서 들어온다 — 연 키로 확인까지 되면 안 된다
        c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Pump(100);
        var opened = Dialogs.Current is not null;
        var focus = FocusName(c.Window);
        c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        c.Pump(100);
        var stillOpen = Dialogs.Current is not null;
        c.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Shot(c, "dialog-confirm");
        c.Check("대화상자 열림", "확인 단추에 포커스, 누르고 있던 Enter 로는 확인되지 않음", $"열림 {opened} · {focus} · 그대로 {stillOpen}",
            opened && focus == "ConfirmButton" && stillOpen);

        var visited = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            Press(c, PhysicalKey.Tab);
            visited.Add(FocusName(c.Window));
        }

        c.Check("대화상자 Tab", "취소·확인만 돈다", string.Join(" → ", visited),
            visited.All(v => v is "CancelButton" or "ConfirmButton") && visited.Distinct().Count() == 2);

        Press(c, PhysicalKey.Escape);
        await c.Wait(asked!);
        c.Pump(200);
        c.Check("대화상자 Esc", "취소되고 누른 단추로 포커스가 돌아감", $"결과 {asked!.Result} · {FocusName(c.Window)}",
            !asked.Result && Dialogs.Current is null && FocusName(c.Window) == "Back");

        Press(c, PhysicalKey.Enter);
        Press(c, PhysicalKey.Enter);
        await c.Wait(asked!);
        c.Pump(200);
        c.Check("대화상자 Enter", "확인되고 포커스가 돌아감", $"결과 {asked!.Result} · {FocusName(c.Window)}",
            asked.Result && FocusName(c.Window) == "Back");

        // 메뉴에서 연 대화상자 — 메뉴 항목은 사라지므로 메뉴 단추로 돌아간다
        menu.Focus();
        Press(c, PhysicalKey.Enter);
        Press(c, PhysicalKey.ArrowDown);
        asked = null;
        Press(c, PhysicalKey.Enter);
        focus = FocusName(c.Window);
        Press(c, PhysicalKey.Escape);
        if (asked is not null) await c.Wait(asked);
        c.Pump(200);
        c.Check("메뉴에서 연 대화상자", "확인 단추에 포커스, 닫으면 메뉴 단추로", $"열림 {asked is not null} · {focus} → {FocusName(c.Window)}",
            asked is not null && focus == "ConfirmButton" && FocusName(c.Window) == "Menu");

        // 마우스로 열면 테두리 없이 강조색만
        Click(c, button);
        Shot(c, "dialog-confirm-mouse");
        Press(c, PhysicalKey.Escape);
        await c.Wait(asked!);

        var stop = Dialogs.ConfirmAsync("강제 정지", "저장하지 않은 데이터를 잃을 수 있습니다. 강제로 정지할까요?", "강제 정지", true);
        c.Pump(150);
        focus = FocusName(c.Window);
        Shot(c, "dialog-destructive");
        Press(c, PhysicalKey.Enter);
        await c.Wait(stop);
        c.Check("위험한 작업", "취소 단추에 포커스 — Enter 를 눌러도 실행되지 않음", $"{focus} · 결과 {stop.Result}",
            focus == "CancelButton" && !stop.Result);

        var prompt = Dialogs.PromptAsync("비밀번호", "root@pam", isPassword: true, checkLabel: "이 비밀번호 저장");
        c.Pump(150);
        focus = FocusName(c.Window);
        c.Window.KeyTextInput("secret");
        c.Pump(100);
        Shot(c, "dialog-prompt");
        Press(c, PhysicalKey.Tab);
        Press(c, PhysicalKey.Space);
        Press(c, PhysicalKey.Enter);
        await c.Wait(prompt);
        c.Check("입력 대화상자", "입력 칸에 포커스, 확인란은 스페이스로 켜고 Enter 로 확인", $"{focus} · {prompt.Result}",
            focus == "DialogInput" && prompt.Result is { Text: "secret", IsChecked: true });

        // 줄 서 있는 대화상자 — 앞의 것을 Enter 로 확인하면 다음 것(위험)은 취소 단추에
        var first = Dialogs.AlertAsync("알림", "첫 번째");
        var second = Dialogs.ConfirmAsync("지우기", "두 번째", "지우기", true);
        c.Pump(150);
        Press(c, PhysicalKey.Enter);
        await c.Wait(first);
        focus = FocusName(c.Window);
        Press(c, PhysicalKey.Escape);
        await c.Wait(second);
        c.Check("이어지는 대화상자", "다음 것도 자기 기본 단추에 포커스", focus, focus == "CancelButton" && !second.Result);

        // 진행 표시 — Esc 는 취소할 수 있을 때만, Enter 는 취소를 누르지 않는다
        other.Focus();
        var cancelled = 0;
        using (Dialogs.ShowBusy("불러오는 중"))
        {
            c.Pump(100);
            Press(c, PhysicalKey.Escape);
            var kept = Dialogs.IsBusyVisible;
            using (Dialogs.ShowBusy("연결하는 중", () => cancelled++))
            {
                c.Pump(100);
                Shot(c, "busy-cancel");
                Press(c, PhysicalKey.Enter);
                var afterEnter = cancelled;
                Press(c, PhysicalKey.Escape);
                c.Check("진행 표시", "취소할 수 없으면 그대로, 있으면 Esc 로만 취소", $"그대로 {kept} · Enter 뒤 {afterEnter} · Esc 뒤 {cancelled}",
                    kept && afterEnter == 0 && cancelled == 1);
            }
        }

        c.Pump(100);
        c.Check("진행 표시가 끝나면", "입력하던 칸으로 포커스가 돌아감", FocusName(c.Window), FocusName(c.Window) == "Other");
        await c.Wait(AppServices.Navigator.PopAsync());
    }

    private static async Task SheetKeysAsync(CheckContext c)
    {
        var fields = new List<FormField>
        {
            new() { Key = "name", LabelKey = "MainWindow_40", Required = true },
            new() { Key = "on", LabelKey = "MainWindow_34", Kind = FormFieldKind.Bool },
            new() { Key = "note", LabelKey = "MainWindow_23", Kind = FormFieldKind.Multiline },
            new() { Key = "extra", LabelKey = "MainWindow_22", Advanced = true }
        };
        var form = FormDialog.ShowAsync("추가", fields);
        c.Pump(300);
        var sheet = Dialogs.Sheet!;
        var boxes = sheet.GetVisualDescendants().OfType<TextBox>().ToList();
        var focused = Focused(c.Window);
        Shot(c, "sheet-form");
        if (PlatformInfo.IsTouch)
            c.Check("입력 시트 열림(손가락)", "키보드가 폼을 가리지 않게 입력 칸에 포커스하지 않음", FocusName(c.Window), focused?.Name == "SheetAnchor");
        else
            c.Check("입력 시트 열림", "첫 입력 칸에 포커스", FocusName(c.Window), ReferenceEquals(focused, boxes[0]));

        boxes[0].Focus();
        c.Window.KeyTextInput("web-01");
        var inside = true;
        for (var i = 0; i < 8; i++)
        {
            Press(c, PhysicalKey.Tab);
            inside &= Focused(c.Window) is { } at && at.GetVisualAncestors().Contains(sheet);
        }

        // 시트 위에 뜬 대화상자는 그것만 닫히고, 쓰던 칸으로 돌아온다
        boxes[1].Focus();
        var alert = Dialogs.AlertAsync("알림", "시트 위");
        c.Pump(150);
        Press(c, PhysicalKey.Escape);
        await c.Wait(alert);
        c.Check("시트 위 대화상자", "Esc 로 그것만 닫히고 쓰던 칸으로", $"Tab 이 안에서만 {inside} · 시트 {Dialogs.IsSheetOpen} · 칸 {ReferenceEquals(Focused(c.Window), boxes[1])}",
            inside && Dialogs.IsSheetOpen && ReferenceEquals(Focused(c.Window), boxes[1]));

        Press(c, PhysicalKey.Enter);
        var multiline = Dialogs.IsSheetOpen;
        boxes[0].Focus();
        Press(c, PhysicalKey.Enter);
        await c.Wait(form);
        c.Check("입력 시트 Enter", "여러 줄 칸에서는 줄바꿈, 한 줄 칸에서는 확인", $"여러 줄에서 열림 {multiline} · {form.Result?.GetValueOrDefault("name")}",
            multiline && form.Result?.GetValueOrDefault("name") == "web-01");

        var cancelled = FormDialog.ShowAsync("추가", fields);
        c.Pump(300);
        Press(c, PhysicalKey.Escape);
        await c.Wait(cancelled);
        c.Check("입력 시트 Esc", "취소", cancelled.Result is null ? "취소됨" : "값 있음", cancelled.Result is null && !Dialogs.IsSheetOpen);

        // 목록에서 고른 Enter 를 더 누르고 있으면 되풀이해 들어온다
        var picking = FormDialog.ShowAsync("추가", [new FormField { Key = "node", LabelKey = "MainWindow_40", Kind = FormFieldKind.Choice, Choices = [("a", "A"), ("b", "B")], Initial = "a" }]);
        c.Pump(300);
        Dialogs.Sheet!.GetVisualDescendants().OfType<ComboBox>().Single().Focus();
        Press(c, PhysicalKey.Space);
        Press(c, PhysicalKey.ArrowDown);
        for (var i = 0; i < 4; i++)
        {
            c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            c.Pump(60);
        }

        c.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        var stays = Dialogs.IsSheetOpen;
        Press(c, PhysicalKey.Enter);
        await c.Wait(picking);
        c.Check("고른 Enter 를 누르고 있기", "고르기만 하고, 떼었다 누르면 확인", $"{(stays ? "남음" : "닫힘")} → {picking.Result?["node"]}", stays && picking.Result?["node"] == "b");
    }

    /// <summary>터미널 위에 뜬 대화상자 — 키가 게스트로 새지 않고, 닫으면 다시 터미널로 간다.</summary>
    private static async Task LeakAsync(CheckContext c)
    {
        var sent = "";
        var terminal = new TerminalView { Input = text => sent += text };
        await c.Wait(AppServices.Navigator.PushViewAsync("터미널", terminal));
        c.Pump(300);
        terminal.GetVisualDescendants().OfType<TextBox>().First().Focus();
        Press(c, PhysicalKey.A);
        c.Window.KeyTextInput("a");
        c.Pump(100);
        var before = sent;

        sent = "";
        var asked = Dialogs.ConfirmAsync("종료", "종료할까요?");
        c.Pump(150);
        Press(c, PhysicalKey.B);
        c.Window.KeyTextInput("b");
        terminal.GetVisualDescendants().OfType<TextBox>().First().Focus(); // 뒤 화면이 스스로 포커스를 잡으려 해도
        Press(c, PhysicalKey.Tab);
        c.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        c.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); // 누른 채 반복
        c.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await c.Wait(asked);
        var leaked = sent;

        c.Window.KeyTextInput("c");
        c.Pump(100);
        c.Check("터미널로 새는 키", "대화상자가 떠 있는 동안 없음, 닫으면 다시 받음", $"전 '{before}' · 동안 '{leaked}' · 뒤 '{sent}'",
            before.EndsWith('a') && leaked.Length == 0 && sent == "c");
        await c.Wait(AppServices.Navigator.PopAsync());
    }

    /// <summary>창이 둘 — 대화상자는 쓰던 창에만 뜨고, 그 창을 닫으면 남은 창이 이어받는다.</summary>
    private static async Task WindowsAsync(CheckContext c)
    {
        bool Shows(Window window, string overlay)
        {
            return Named<Border>(window, overlay).IsVisible;
        }

        var pressed = 0;
        var behind = new Button { IsCancel = true }; // 로그인의 [취소]처럼 창에서 Esc 를 듣는 단추
        behind.Click += (_, _) => pressed++;
        var second = new Window { Width = 500, Height = 400, Content = new Panel { Children = { behind, new TextBox { Name = "Console" }, new DialogLayer() } } };
        second.Show();
        c.Pump(300);
        Named<TextBox>(second, "Console").Focus();
        var asked = Dialogs.ConfirmAsync("정지", "정지할까요?");
        c.Pump(150);
        var where = $"주 창 {Shows(c.Window, "DialogOverlay")} · 둘째 창 {Shows(second, "DialogOverlay")}";
        var right = !Shows(c.Window, "DialogOverlay") && Shows(second, "DialogOverlay") && FocusName(second) == "ConfirmButton";
        second.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        second.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await c.Wait(asked);
        c.Check("창이 둘일 때", "쓰던 창에만 뜨고 그 창에서 답한다", $"{where} · {asked.Result} · {FocusName(second)}",
            right && asked.Result && FocusName(second) == "Console");

        asked = Dialogs.ConfirmAsync("정지", "정지할까요?");
        c.Pump(150);
        second.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        second.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        c.Pump(100);
        c.Check("뒤 화면의 취소 단추", "Esc 는 대화상자만 닫는다", $"닫힘 {asked.IsCompleted} · 뒤 단추 {pressed}번", asked.IsCompleted && pressed == 0);
        Dialogs.Current?.CancelCommand.Execute(null);
        await c.Wait(asked);

        // Linux 는 창이 포커스를 받아도 활성화를 알려 주지 않기도 한다
        typeof(WindowBase).GetProperty(nameof(Window.IsActive))!.SetValue(second, false);
        asked = Dialogs.ConfirmAsync("정지", "정지할까요?");
        c.Pump(150);
        var focused = FocusName(second);
        second.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        second.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        c.Pump(100);
        c.Check("활성화 알림이 없는 창", "그래도 확인 단추에 포커스, Esc 로 닫힘", $"{focused} · 닫힘 {asked.IsCompleted}", focused == "ConfirmButton" && asked.IsCompleted);
        Dialogs.Current?.CancelCommand.Execute(null);
        await c.Wait(asked);

        var form = FormDialog.ShowAsync("추가", [new FormField { Key = "name", LabelKey = "MainWindow_40" }]);
        c.Pump(200);
        var inSecond = Shows(second, "SheetOverlay") && !Shows(c.Window, "SheetOverlay");
        second.Close();
        c.Pump(200);
        var handedOver = Shows(c.Window, "SheetOverlay");
        (Dialogs.Sheet as IDismissible)?.Dismiss();
        await c.Wait(form);
        c.Check("시트가 뜬 창을 닫으면", "남은 창이 이어받는다", $"둘째 창 {inSecond} · 이어받음 {handedOver}", inSecond && handedOver);

        // 확인 줄이 있는 화면을 띄워 둔 창과 다른 창을 함께 쓴다
        var saved = 0;
        var save = new Button { Content = "저장" };
        save.Click += (_, _) => saved++;
        var here = new CheckBox();
        await c.Wait(AppServices.Navigator.PushViewAsync("설정", new StackPanel { Children = { here, new DialogFooter { Primary = save, Cancel = new Button { Content = "취소" } } } }));
        second = new Window { Width = 500, Height = 400, Content = new Panel { Children = { new CheckBox { Name = "Option" }, new DialogLayer() } } };
        second.Show();
        c.Pump(400);
        Named<CheckBox>(second, "Option").Focus();
        second.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        second.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        var elsewhere = saved;
        second.Close();
        here.Focus();
        Press(c, PhysicalKey.Enter);
        c.Check("다른 창의 확인란에서 Enter", "이 창의 주 단추를 누르지 않음 · 이 창에서는 누름(휴대폰은 아님)", $"다른 창에서 {elsewhere}번 · 이 창에서 {saved}번",
            elsewhere == 0 && saved == (c.Desktop ? 1 : 0));
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(300);

        // 누른 Enter 가 새 창을 열면 떼는 것은 그 창이 받는다
        c.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        var opened = new Window { Width = 500, Height = 400, Content = new DialogLayer() };
        opened.Show();
        c.Pump(300);
        opened.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        opened.Close();
        c.Pump(200);
        asked = Dialogs.ConfirmAsync("정지", "정지할까요?");
        c.Pump(150);
        Press(c, PhysicalKey.Enter);
        var heard = asked.IsCompleted;
        Dialogs.Current?.CancelCommand.Execute(null);
        await c.Wait(asked);
        c.Check("새 창을 연 Enter", "돌아와 다시 누른 Enter 를 놓치지 않는다", $"확인됨 {heard}", heard && asked.Result);
    }

    // ---- F62·F79·F81 설정 ----

    private static string[] VisibleTexts(Control root)
    {
        return root.GetVisualDescendants().Where(v => v.IsEffectivelyVisible)
            .Select(v => v is TextBlock t ? t.Text : (v as ContentControl)?.Content as string).OfType<string>().ToArray();
    }

    private static void ClickText(CheckContext c, Control root, string text)
    {
        Click(c, root.GetVisualDescendants().OfType<Control>().First(v => v.IsEffectivelyVisible && v is Button or ListBoxItem
            && (((ContentControl)v).Content as string == text || VisibleTexts(v).Contains(text))));
    }

    /// <summary>효과 없는 설정은 보이지 않고, 파일에 있던 값은 저장해도 그대로다.</summary>
    private static async Task SettingsAsync(CheckContext c)
    {
        var store = new ConsoleSettingsStore();
        var before = new ConsoleSettings
        {
            SmoothScaling = false, RdpSmoothScaling = false, DirectRendering = false, AutoClipboardSync = false,
            LocalCursor = ConsoleSettings.LocalCursorMode.Dot, RdpLocalCursor = ConsoleSettings.LocalCursorMode.Hidden,
            SftpHostKeys = new Dictionary<string, string> { ["pve1:22"] = "ssh-ed25519 AAAA" }
        };
        await c.Wait(store.SaveAsync(before));
        var page = new ConsoleSettingsPage(before);
        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("ConsoleSettingsWindow_01"), page));
        c.Pump(200);
        Shot(c, "settings-vnc");
        var seen = VisibleTexts(page).ToList();
        ClickText(c, page, L.T("ConsoleSettings_TabRdp"));
        Shot(c, "settings-rdp");
        seen.AddRange(VisibleTexts(page));
        var terminal = seen.Contains(L.T("ConsoleSettings_TabTerminal"));
        if (terminal)
        {
            ClickText(c, page, L.T("ConsoleSettings_TabTerminal"));
            Shot(c, "settings-terminal");
            // 글꼴 — 목록에서 고르거나 이름을 직접 넣는다
            var font = page.GetVisualDescendants().OfType<ComboBox>().First(b => b.IsEffectivelyVisible);
            var first = font.Text;
            font.IsDropDownOpen = true;
            c.Pump(200);
            Shot(c, "settings-terminal-fonts");
            Click(c, font.ContainerFromIndex(1)!);
            var picked = font.Text;
            font.Focus();
            c.Window.KeyTextInput("My Mono");
            c.Pump(100);
            c.Check("터미널 글꼴", "실제로 쓰는 글꼴을 보이고, 목록에서 고르거나 직접 입력", $"{first} → {picked} → {font.Text}",
                first == "JetBrains Mono" && picked is { Length: > 0 } && picked != first && font.Text == "My Mono");
            font.Text = first;
        }

        c.Check("콘솔 설정", "터미널 탭은 PC·태블릿만", $"터미널 탭 {terminal}",
            seen.Contains(L.T("ConsoleSettingsWindow_03")) && terminal == c.Desktop);

        ClickText(c, page, L.T("ConsoleSettings_TabVnc"));
        Click(c, page.GetVisualDescendants().OfType<CheckBox>().First(b => b.IsEffectivelyVisible)); // QEMU 확장 키 끄기
        ClickText(c, page, L.T("AppSettingsWindow_12"));
        c.WaitFor(() => !page.IsAttachedToVisualTree());
        var load = store.LoadAsync();
        await c.Wait(load);
        var after = load.Result;
        c.Check("콘솔 설정 저장", "바꾼 것만 바뀌고 숨긴 값·호스트 키는 그대로", $"확장 키 {after.UseQemuExtendedKeys} · 커서 {after.LocalCursor}/{after.RdpLocalCursor} · GPU {after.DirectRendering} · 글꼴 {after.TerminalFontFamily}",
            after is { UseQemuExtendedKeys: false, SmoothScaling: false, RdpSmoothScaling: false, DirectRendering: false, AutoClipboardSync: false,
                LocalCursor: ConsoleSettings.LocalCursorMode.Dot, RdpLocalCursor: ConsoleSettings.LocalCursorMode.Hidden, TerminalFontFamily: ConsoleSettings.DefaultFontFamily }
            && after.SftpHostKeys.Count == 1);

        // Esc 는 저장하지 않고 닫고, Enter 는 저장한다
        async Task<bool> ToggleAndPressAsync(PhysicalKey key)
        {
            var again = new ConsoleSettingsPage(after);
            await c.Wait(AppServices.Navigator.PushViewAsync(L.T("ConsoleSettingsWindow_01"), again));
            c.Pump(200);
            again.GetVisualDescendants().OfType<CheckBox>().First(b => b.IsEffectivelyVisible).Focus();
            Press(c, PhysicalKey.Space);
            again.GetVisualDescendants().OfType<Slider>().First().Focus();
            Press(c, key);
            c.WaitFor(() => !again.IsAttachedToVisualTree());
            var reload = store.LoadAsync();
            await c.Wait(reload);
            return reload.Result.UseQemuExtendedKeys && !again.IsAttachedToVisualTree();
        }

        var (byEscape, byEnter) = (await ToggleAndPressAsync(PhysicalKey.Escape), await ToggleAndPressAsync(PhysicalKey.Enter));
        c.Check("설정의 Esc·Enter", "Esc 는 저장하지 않고 닫고 Enter 는 저장", $"Esc 저장 {byEscape} · Enter 저장 {byEnter}", !byEscape && byEnter);

        // 앱 설정 — 언어를 바꾸면 다시 시작해야 한다고 알린다
        var app = new AppSettingsPage(new AppSettings());
        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), app));
        c.Pump(200);
        Shot(c, "settings-app");
        var autoStart = VisibleTexts(app).Contains(L.T("AppSettingsWindow_03"));
        var language = Screen.Combo(c, "AppSettingsWindow_05");
        language.Focus();
        Press(c, PhysicalKey.Space); // Enter 는 [저장]이다
        Press(c, PhysicalKey.End);
        Press(c, PhysicalKey.Enter);
        ClickText(c, app, L.T("AppSettingsWindow_12"));
        c.WaitFor(() => !app.IsAttachedToVisualTree());
        c.Pump(100);
        Shot(c, "settings-language-saved");
        var saved = new AppSettingsStore().LoadAsync();
        await c.Wait(saved);
        c.Check("앱 설정의 언어", "English 저장, 다시 시작하면 바뀐다고 알림. 자동 새로고침 스위치도 있음", $"{saved.Result.Language} · {Dialogs.ToastText} · 시작 시 {autoStart}",
            saved.Result.Language == "en" && Dialogs.ToastText == L.T("AppSettingsWindow_06") && autoStart);
    }

    /// <summary>시작할 때 설정의 언어를 적용한다 — 문구와 날짜 글자.</summary>
    private static void LanguageCheck(CheckContext c)
    {
        var (ui, format) = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
        string Sample(string system, string language)
        {
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(system);
            L.InitializeCulture(language);
            return $"{L.T("Common_Cancel")} {CultureInfo.CurrentCulture.Name}";
        }

        var samples = new[] { Sample("ko-KR", "auto"), Sample("ko-KR", "en"), Sample("en-US", "ko"), Sample("fr-FR", "auto") };
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = ui;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = format;
        var got = string.Join(" · ", samples);
        c.Check("표시 언어", "시스템·English·한국어(날짜 형식도), 번역이 없는 언어는 영어", got, got == "취소 ko-KR · Cancel en · 취소 ko-KR · Cancel fr-FR");
    }

    // ---- F73·F75·F76·F84·F87 로그인 ----

    /// <summary>앱을 다시 켜도 남는 보안 저장소 흉내 — '이 기기에 안전하게 저장'이 나온다.</summary>
    private sealed class KeptSecrets : ISecretStore
    {
        public Dictionary<string, string> Values { get; } = [];

        public bool IsPersistent => true;

        public string? Get(string key) => Values.GetValueOrDefault(key);

        public void Set(string key, string value) => Values[key] = value;

        public void Remove(string key) => Values.Remove(key);
    }

    private static async Task WithKeptSecretsAsync(CheckContext c, Func<CheckContext, KeptSecrets, Task> check)
    {
        var before = AppServices.SecretStore;
        var secrets = new KeptSecrets();
        Use(secrets);
        await check(c, secrets);
        Use(before);

        static void Use(ISecretStore store)
        {
            AppServices.SecretStore = store;
            typeof(AppServices).GetField("_profiles", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);
        }
    }

    private static bool Refused(string status) => status.Contains("거부") || status.Contains("refused");

    private static async Task<IReadOnlyList<ConnectionProfile>> StoredAsync(CheckContext c)
    {
        var load = AppServices.Profiles.LoadAsync();
        await c.Wait(load);
        return load.Result;
    }

    private static async Task SignInAsync(CheckContext c, KeptSecrets secrets)
    {
        var login = new ProfilesViewModel();
        await c.Wait(AppServices.Navigator.PushAsync(login));
        var page = c.Nav.CurrentPage!;
        c.WaitFor(() => login.Realms.Count > 0);
        c.Pump(200);
        var id = login.SelectedServer!.Profile.Id;
        var password = Named<TextBox>(c.Window, "SecretBox");
        var remember = page.GetVisualDescendants().OfType<CheckBox>().First();
        bool SignedIn() => c.Nav.CurrentPage != page;

        async Task BackAsync()
        {
            var before = login.SelectedServer;
            c.WaitFor(() => !login.IsSigningIn); // 메인 화면이 다 올라온 뒤
            await c.Wait(AppServices.Navigator.PopAsync());
            c.WaitFor(() => login.SelectedServer is { } now && now != before && login.Realms.Count > 0); // 목록을 다시 읽는다
            c.Pump(200);
        }

        // 손가락으로 쓰는 태블릿은 화면 키보드가 저절로 올라오지 않게 포커스하지 않는다 — 칸을 눌러 쓴다
        var focus = PlatformInfo.IsTouch ? "없음" : "SecretBox";
        void Tap()
        {
            if (!PlatformInfo.IsTouch) return;

            password.Focus();
            password.SelectAll();
        }

        Shot(c, "login");
        c.Check("로그인 화면", "비밀번호 칸에 포커스(태블릿은 안 함), 기억하기는 꺼짐", $"{FocusName(c.Window)} · 기억 {login.RememberSecret}",
            FocusName(c.Window) == focus && remember is { IsEffectivelyVisible: true, IsChecked: false });

        Tap();
        c.Window.KeyTextInput("wrong");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(() => !login.IsSigningIn);
        c.Pump(100);
        Shot(c, "login-wrong");
        c.Check("틀린 비밀번호", "까닭을 알리고, 바로 다시 입력하게 비밀번호를 모두 고름", $"{login.Status} · {FocusName(c.Window)} · 고른 글자 {password.SelectedText.Length}",
            login.Status != L.T("LoginWindow_M10", "") && FocusName(c.Window) == "SecretBox" &&
            (PlatformInfo.IsTouch || password.SelectedText.Length == 5));

        Tap();
        c.Window.KeyTextInput("secret");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(SignedIn);
        c.Check("Enter 로 로그인", "메인 화면으로, 비밀번호는 저장되지 않음", $"로그인 {SignedIn()} · 저장된 값 {secrets.Values.Count}개",
            SignedIn() && secrets.Values.Count == 0);

        await BackAsync();
        Click(c, remember);
        var note = login.SecretNote;
        Shot(c, "login-remember");
        password.Focus();
        c.Window.KeyTextInput("secret");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(SignedIn);
        c.Check("기억하기를 켜고 로그인", "성공한 뒤에만 저장", $"저장된 값 {secrets.Values.Count}개 · {note}",
            SignedIn() && secrets.Values.Values.SequenceEqual(["secret"]) && note == L.T("Access_SecretKept"));

        await BackAsync();
        var filled = login.LoginPassword == "secret" && login.RememberSecret;
        Tap();
        Shot(c, "login-saved");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(SignedIn);
        c.Check("다음 로그인", "저장한 비밀번호가 채워져 Enter 한 번에 로그인", $"채움 {filled} · 로그인 {SignedIn()}", filled && SignedIn());

        await BackAsync();
        Click(c, remember);
        c.Check("저장한 비밀번호 지우기", "확인란을 끄면 바로 지움", $"저장된 값 {secrets.Values.Count}개 · {login.Status}",
            secrets.Values.Count == 0 && login.Status == L.T("Access_SecretForgotten"));

        // 로그인 중 취소 — 가짜 서버가 로그인 응답을 1.5초 늦춘다
        c.Fake("ticket_delay_ms=1500");
        password.Focus();
        var started = DateTime.UtcNow;
        Press(c, PhysicalKey.Enter);
        c.Pump(200);
        var locked = login.IsSigningIn && !Named<Button>(c.Window, "SignInButton").IsEffectivelyEnabled;
        Shot(c, "login-busy");
        Press(c, PhysicalKey.Escape);
        c.WaitFor(() => !login.IsSigningIn);
        var seconds = (DateTime.UtcNow - started).TotalSeconds;
        c.Check("로그인 중 취소", "Esc 로 바로 멈추고 로그인 화면에 남음", $"잠금 {locked} · {seconds:F1}초 · {login.Status}",
            locked && seconds < 2 && !SignedIn() && login.Status == L.T("Access_SignInCancelled"));
        c.Fake("ticket_delay_ms=0");

        // API 토큰
        Click(c, page.GetVisualDescendants().OfType<RadioButton>().Last());
        var token = Named<TextBox>(c.Window, "TokenBox");
        token.Focus();
        c.Window.KeyTextInput("root@pam");
        Press(c, PhysicalKey.Enter);
        var badId = login.Status == L.T("Profile_TokenIdInvalid") && FocusName(c.Window) == "TokenBox";
        token.SelectAll();
        c.Window.KeyTextInput("root@pam!pc");
        password.Focus();
        c.Window.KeyTextInput("token-secret");
        Shot(c, "login-token");
        c.Fake("token_reject=1");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(() => !login.IsSigningIn);
        c.Pump(100);
        Shot(c, "login-token-rejected");
        password.Focus();
        c.Check("거부된 토큰", "형식이 틀리면 토큰 칸으로, 거부되면 까닭과 볼 곳을 알림", $"형식 {badId} · {login.Status}",
            badId && login.Status.Contains(L.T("Access_TokenRejected")));
        c.Fake("token_reject=0");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(SignedIn);
        var stored = (await StoredAsync(c)).First(p => p.Id == id);
        c.Check("API 토큰으로 로그인", "메인 화면으로, 다음에도 토큰이 기본", $"로그인 {SignedIn()} · {stored.AuthMode} · {stored.ApiTokenId} · {stored.UserName}",
            SignedIn() && stored is { AuthMode: AuthMode.ApiToken, ApiTokenId: "root@pam!pc", UserName: "root@pam" });

        await BackAsync();
        var kept = login is { IsTokenLogin: true, TokenIdText: "root@pam!pc" };
        var settings = new ProfileEditViewModel(stored);
        await c.Wait(AppServices.Navigator.PushAsync(settings));
        c.Pump(300);
        await c.Wait(settings.SaveSettingsCommand.ExecuteAsync(null));
        c.Pump(200);
        stored = (await StoredAsync(c)).First(p => p.Id == id);
        c.Check("서버 설정을 저장해도", "로그인 방식이 비밀번호로 돌아가지 않음", $"로그인 화면 {kept} · {stored.AuthMode} · {stored.ApiTokenId}",
            kept && stored is { AuthMode: AuthMode.ApiToken, ApiTokenId: "root@pam!pc" });
        stored.AuthMode = AuthMode.Password;
        await c.Wait(AppServices.Profiles.SaveAsync(stored));

        // 꺼진 서버 — 목록에서 고르면 알린다
        var dead = new ConnectionProfile { Name = "off", Host = "127.0.0.1", Port = c.Port + 1, UserName = "me@ldap" };
        await c.Wait(AppServices.Profiles.SaveAsync(dead));
        await c.Wait(login.LoadAsync());
        var servers = Named<ComboBox>(c.Window, "ServerBox");
        servers.Focus();
        Press(c, PhysicalKey.Enter);
        Press(c, login.Profiles.Last().Profile.Id == dead.Id ? PhysicalKey.ArrowDown : PhysicalKey.ArrowUp);
        Press(c, PhysicalKey.Enter);
        c.WaitFor(() => login.Status.Length > 0);
        c.Pump(100);
        Shot(c, "login-dead-server");
        c.Check("꺼진 서버를 고르면", "연결 실패를 알리고 저장된 영역은 고를 수 있음", $"{login.SelectedServer?.DisplayName} · {login.Status} · {login.SelectedRealm?.Realm} · {FocusName(c.Window)}",
            login.SelectedServer?.Profile.Id == dead.Id && Refused(login.Status) && login.SelectedRealm?.Realm == "ldap" &&
            (PlatformInfo.IsTouch || FocusName(c.Window) == "SecretBox"));
        login.ReloadRealmsCommand.Execute(null);
        c.WaitFor(() => !login.IsFetchingRealms);
        c.Check("영역 다시 가져오기", "꺼진 서버에서 '가져왔습니다'라고 하지 않음", login.Status, Refused(login.Status));

        await c.Wait(login.OpenServerManagerCommand.ExecuteAsync(null));
        c.Pump(300);
        Shot(c, "server-manager");
        CheckLastConnected(c);
        await c.Wait(AppServices.Navigator.PopAsync());
        await c.Wait(AppServices.Profiles.DeleteAsync(dead));

        // 처음 켰을 때(서버 없음)와 낮은 창
        foreach (var profile in await StoredAsync(c)) await c.Wait(AppServices.Profiles.DeleteAsync(profile));
        await c.Wait(login.LoadAsync());
        c.Pump(200);
        Shot(c, "login-empty");
        c.Check("등록된 서버가 없으면", "안내와 [새 서버 등록]", $"빈 목록 {login.IsEmpty}",
            login.IsEmpty && page.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == L.T("Profiles_EmptyTitle")));
        await c.Wait(AppServices.Profiles.SaveAsync(stored));
        await c.Wait(login.LoadAsync());
        c.Window.Height = 600;
        c.WaitFor(() => login.Realms.Count > 0);
        c.Pump(300);
        Shot(c, "login-600");
        var bottom = page.GetVisualDescendants().OfType<ScrollViewer>().First();
        c.Check("낮은 창(600)", "넘치면 스크롤", $"내용 {bottom.Extent.Height:F0} / 창 {bottom.Viewport.Height:F0}",
            bottom.Extent.Height <= bottom.Viewport.Height || bottom.ScrollBarMaximum.Y > 0);
        c.Window.Height = 820;
        await c.Wait(AppServices.Navigator.PopAsync());
    }

    /// <summary>휴대폰 — 저장한 비밀번호가 틀리면 바로 다시 묻고, 맞는 값으로 바꿔 둔다.</summary>
    private static async Task SavedPasswordAsync(CheckContext c, KeptSecrets secrets)
    {
        var servers = new ProfilesViewModel();
        await c.Wait(AppServices.Navigator.PushAsync(servers));
        c.WaitFor(() => servers.IsLoaded);
        c.Pump(200);
        var page = c.Nav.CurrentPage!;
        var key = $"profile.{servers.Profiles[0].Profile.Id:N}.password";
        secrets.Set(key, "old-password");
        Click(c, page.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("row")));
        c.WaitFor(() => Dialogs.Current is not null);
        c.Pump(200);
        Shot(c, "saved-password-rejected");
        var message = Dialogs.Current?.Message ?? "(없음)";
        c.Check("저장한 비밀번호가 틀리면", "까닭과 함께 바로 다시 입력", message.Replace("\n", " "),
            Dialogs.Current is { HasInput: true } && message.Contains(L.T("Access_SavedPasswordRejected")));

        c.Window.KeyTextInput("secret");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(() => c.Nav.CurrentPage != page);
        c.Check("다시 입력하면", "연결되고 저장한 값도 바뀜", $"연결 {c.Nav.CurrentPage != page} · 저장된 값 바뀜 {secrets.Get(key) == "secret"}",
            c.Nav.CurrentPage != page && secrets.Get(key) == "secret");
        c.WaitFor(() => !servers.ConnectCommand.IsRunning); // 메인 화면이 다 올라온 뒤
        var before = servers.Profiles[0];
        await c.Wait(AppServices.Navigator.PopAsync());
        Dialogs.Current?.ConfirmCommand.Execute(null); // 메인 화면에서 뒤로 가기는 로그아웃을 묻는다
        c.WaitFor(() => servers.Profiles.FirstOrDefault() is { } now && now != before); // 목록을 다시 읽는다
        c.Pump(200);
        Shot(c, "servers");
        CheckLastConnected(c);
        await c.Wait(AppServices.Navigator.PopAsync());
    }

    private static void CheckLastConnected(CheckContext c)
    {
        var shown = VisibleTexts(c.Nav.CurrentPage!).Where(t => t.StartsWith(L.T("Access_LastConnected", "").Trim())).ToList();
        c.Check("마지막 연결", "연결해 본 서버에만 시각이 보임", string.Join(" / ", shown), shown.Count == 1);
    }

    /// <summary>새 서버 등록 — 꺼진 서버는 확인되지 않고, 확인한 주소만 등록된다.</summary>
    private static async Task RegisterAsync(CheckContext c)
    {
        ConnectionProfile? saved = null;
        var view = new ProfileRegisterView(p => saved = p);
        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("ProfileRegisterWindow_01"), view));
        c.Pump(200);
        var model = (ProfileRegisterViewModel)view.DataContext!;
        var host = view.GetVisualDescendants().OfType<TextBox>().ElementAt(1);
        var focused = FocusName(c.Window);

        void Type(string address)
        {
            host.Focus();
            host.SelectAll();
            c.Window.KeyTextInput(address);
            Press(c, PhysicalKey.Enter);
            c.WaitFor(() => Dialogs.Current is not null || !model.IsVerifying);
            Dialogs.Current?.ConfirmCommand.Execute(null); // 처음 보는 인증서 — 신뢰
            c.WaitFor(() => !model.IsVerifying);
            c.Pump(100);
        }

        Type($"https://127.0.0.1:{c.Port + 1}/");
        Shot(c, "register-dead");
        c.Check("꺼진 서버 확인", "실패를 복사할 수 있는 글로 알리고 등록할 수 없음", $"{model.Status} · 등록 {model.CanRegister}",
            !model.CanRegister && Refused(model.Status) && Screen.TextBlocks(c).Single(t => t.Text == model.Status) is SelectableTextBlock);

        Type($"https://127.0.0.1:{c.Port}/#v1:0:18:4");
        Shot(c, "register-verified");
        c.Check("브라우저 주소를 붙여 넣으면", "호스트와 포트로 나누고 확인됨", $"{model.Host} · {model.Port} · {model.ServerInfo} · 등록 {model.CanRegister}",
            model.CanRegister && model is { Host: "127.0.0.1" } && model.Port == c.Port.ToString());

        host.Focus();
        host.SelectAll();
        c.Window.KeyTextInput("10.9.9.9");
        c.Pump(100);
        c.Check("확인한 뒤 주소를 고치면", "다시 확인해야 등록할 수 있음", $"{model.Host} · 등록 {model.CanRegister}", !model.CanRegister && !model.ServerInfoVisible);

        Type("127.0.0.1");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(() => saved is not null);
        c.Check("등록", "Enter 로 확인하고 한 번 더 누르면 확인한 주소와 신뢰한 지문이 저장됨", $"처음 포커스 {focused} · {saved?.Name} · {saved?.Host}:{saved?.Port} · 지문 {saved?.CertificateThumbprint is not null}",
            focused == (PlatformInfo.IsTouch ? "없음" : "NameBox") &&
            saved is { Name: "127.0.0.1", Host: "127.0.0.1", CertificateThumbprint: not null } && saved.Port == c.Port);
        if (saved is not null) await c.Wait(AppServices.Profiles.DeleteAsync(saved));
    }

    // ---- F82 낮은 화면의 대화상자 단추 ----

    private static async Task LandscapeAsync(CheckContext c)
    {
        var message = string.Join("\n", Enumerable.Range(1, 14).Select(i => $"{i}. 처음 연결하는 서버입니다. 서버에 표시된 지문과 같은지 확인하세요."));
        foreach (var (width, height) in new[] { (412, 860), (860, 412) })
        {
            c.Window.Width = width;
            c.Window.Height = height;
            c.Pump(200);
            var asked = Dialogs.ConfirmAsync("서버 인증서 확인", message, "신뢰하고 연결");
            c.Pump(200);
            Shot(c, $"dialog-{width}x{height}");
            var confirm = Named<Button>(c.Window, "ConfirmButton");
            var bottom = confirm.TranslatePoint(new Point(0, confirm.Bounds.Height), c.Window)!.Value.Y;
            Dialogs.Current?.CancelCommand.Execute(null);
            await c.Wait(asked);
            c.Check($"긴 대화상자 {width}x{height}", "단추가 화면 안에", $"단추 아래 끝 {bottom:F0} / {height}", bottom < height && bottom > 0);
        }

        c.Window.Width = 412;
        c.Window.Height = 860;
        c.Pump(200);
    }
}
