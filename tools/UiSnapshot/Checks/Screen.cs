using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Shared;

namespace UiSnapshot.Checks;

/// <summary>검사들이 함께 쓰는 화면 다루기 — <c>using static UiSnapshot.Checks.Screen;</c></summary>
public static class Screen
{
    /// <summary>창에 그려진 것을 파일로. 그림을 붙들고 저장한다 — 안 그러면 저장 도중 GC 가 치워 검사가 죽는다.</summary>
    public static void SaveFrame(this TopLevel window, string path)
    {
        using var frame = window.CaptureRenderedFrame()!;
        frame.Save(path, PngBitmapEncoderOptions.Default);
    }

    public static PveResource Guest(CheckContext c, int vmid) => c.Cluster.Guests.First(g => g.VmId == vmid);

    /// <summary>게스트 화면 — PC 는 관리 창을 그 탭으로, 휴대폰은 그 탭 화면만.</summary>
    public static async Task OpenAsync(CheckContext c, int vmid, string tab)
    {
        var guest = Guest(c, vmid);
        Control view = c.Desktop ? GuestNavigator.Create(c.Session, guest, tab) : GuestNavigator.Page(c.Session, guest, tab)!;
        await c.Wait(AppServices.Navigator.PushViewAsync($"{guest.VmId} · {guest.Name}", view));
        c.Pump(800);
    }

    /// <summary>데이터센터 창을 열고 그 탭으로 간다.</summary>
    public static async Task OpenDatacenterAsync(CheckContext c, string tabKey)
    {
        await OpenWindowAsync(c, DatacenterNavigator.Create(c.Session), tabKey);
    }

    public static async Task OpenNodeAsync(CheckContext c, string node, string tabKey)
    {
        await OpenWindowAsync(c, NodeNavigator.Create(c.Session, node), tabKey);
    }

    public static async Task OpenStorageAsync(CheckContext c, string storage, string tabKey)
    {
        await OpenWindowAsync(c, FeatureRegistry.Storage!(c.Session, c.Cluster.Storages.First(s => s.Storage == storage)), tabKey);
    }

    public static async Task OpenWindowAsync(CheckContext c, Control window, string tabKey)
    {
        await c.Wait(AppServices.Navigator.PushViewAsync((window as NavWindow)?.Title ?? "창", window));
        c.Pump(500);
        OpenTab(c, tabKey);
    }

    /// <summary>탐색 창의 메뉴를 이름으로 누른다 — PC 는 오른쪽에, 휴대폰은 새 화면으로 열린다. 좁은 태블릿은 접어 둔 메뉴부터 연다.</summary>
    public static void OpenTab(CheckContext c, string tabKey)
    {
        if (FoldedMenu(c) is { } folded) ClickAt(c, folded);
        var menu = Visible<ListBox>(c).First(list => list.Classes.Contains("nav"));
        var item = menu.Items.OfType<ListBoxItem>().First(i => i.Tag is NavTab tab && tab.LabelKey == tabKey);
        menu.ScrollIntoView(item); // 화면 밖 항목은 아직 만들어지지 않았다
        c.Pump(100);
        ClickAt(c, item);
        c.Pump(500);
    }

    /// <summary>좁은 태블릿에서 접어 둔 메뉴를 여는 단추.</summary>
    public static Button? FoldedMenu(CheckContext c) => Visible<Button>(c).FirstOrDefault(b => b.Name == "MenuButton");

    /// <summary>보이는 밑줄 하위 탭들 — 왼쪽부터.</summary>
    public static IEnumerable<ListBoxItem> SubTabs(CheckContext c) => Visible<ListBoxItem>(c).Where(tab => tab.Parent is ListBox bar && bar.Classes.Contains("SubTabs"));

    public static ListBoxItem SubTab(CheckContext c, string key) => SubTabs(c).First(tab => LabelOf(tab) == L.T(key));

    /// <summary>뒤로 — 화면이 넘어가는 동안 누르면 무시되므로 앞뒤로 기다린다.</summary>
    public static async Task BackAsync(CheckContext c)
    {
        c.Pump(500);
        await c.Wait(AppServices.Navigator.PopAsync());
        c.Pump(500);
    }

    /// <summary>제목 줄의 뒤로 단추를 누른다 — 버릴지 물을 수 있다.</summary>
    public static void PressBack(CheckContext c)
    {
        c.Pump(500);
        ClickAt(c, c.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PART_BackButton" && b.IsEffectivelyVisible));
        c.Pump(500);
    }

    /// <summary>입력 화면의 [취소] — 휴대폰은 뒤로 가기가 그 일을 한다. 버릴지 물을 수 있어 닫힐 때까지 기다리지 않는다.</summary>
    public static void CancelPage(CheckContext c)
    {
        if (c.Desktop) Click(c, "AppSettingsWindow_13");
        else _ = AppServices.Navigator.PopAsync();
        c.Pump(600);
    }

    /// <summary>처음 화면이 나올 때까지 뒤로 — 휴대폰은 탭도 화면 하나다.</summary>
    public static async Task HomeAsync(CheckContext c, object? home)
    {
        for (var i = 0; c.Nav.CurrentPage != home; i++)
        {
            if (i == 20) throw new InvalidOperationException("처음 화면으로 돌아가지 못함");
            await BackAsync(c);
        }
    }

    public static void FakeNode(CheckContext c, string query)
    {
        var set = c.Session.Api.GetTableAsync("__fake/node?" + query);
        c.WaitFor(() => set.IsCompleted);
    }

    /// <summary>지금 화면에서 보이는 것만(뒤에 깔린 페이지·닫힌 창은 빼고). 창이 떠 있으면 그 안에서만 찾는다.</summary>
    public static IEnumerable<T> Visible<T>(CheckContext c) where T : Control
    {
        Visual root = AppServices.Dialogs.Sheet is { } sheet ? sheet : c.Nav.CurrentPage!;
        return root.GetVisualDescendants().OfType<T>().Where(x => x.IsEffectivelyVisible);
    }

    public static IEnumerable<TextBlock> TextBlocks(CheckContext c) => Visible<TextBlock>(c);

    /// <summary>그 글이 어딘가에 들어 있는지 — 안내 상자는 제목과 본문이 한 글이다.</summary>
    public static bool Shows(CheckContext c, string text) => TextBlocks(c).Any(t => t.Text?.Contains(text) == true);

    public static string LabelOf(Control control) => control switch
    {
        ContentControl { Content: string text } => text,
        _ => string.Join(" ", control.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text))
    };

    /// <summary>창·스크롤 영역에 잘리지 않고 다 보이는가.</summary>
    public static bool IsWhole(Control control) =>
        control.GetTransformedBounds() is { } shown && shown.Clip.Contains(shown.Bounds.TransformToAABB(shown.Transform).Deflate(1));

    /// <summary>글자(문구 키)로 단추를 찾아 실제 마우스로 누른다.</summary>
    public static void Click(CheckContext c, string labelKey)
    {
        var label = L.T(labelKey);
        var target = Visible<Control>(c).FirstOrDefault(x => x is Button or ListBoxItem or CheckBox or RadioButton
                                                              && (LabelOf(x) == label || ToolTip.GetTip(x) as string == label))
                     ?? throw new InvalidOperationException($"화면에 '{label}' 이(가) 없습니다");
        ClickAt(c, target);
    }

    /// <summary>열린 입력 창의 기본 단추 — 이름을 적어 확인하는 창은 [확인] 대신 하는 일이 적혀 있다.</summary>
    public static Button SubmitButton() => AppServices.Dialogs.Sheet!.GetVisualDescendants().OfType<Button>().Last(b => b.Classes.Contains("accent"));

    public static void Submit(CheckContext c) => ClickAt(c, SubmitButton());

    public static void ClickAt(CheckContext c, Control target, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        target.BringIntoView();
        c.Window.MouseMove(default); // 열려 있던 툴팁이 누르기를 가로챈다(헤드리스는 툴팁을 같은 창에 그린다)
        c.Pump(100);
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;
        c.Window.MouseMove(at);
        c.Window.MouseDown(at, MouseButton.Left, modifiers);
        c.Window.MouseUp(at, MouseButton.Left, modifiers);
        c.Pump(400);
    }

    /// <summary>손가락으로 눌렀다 뗀다.</summary>
    public static void Tap(CheckContext c, Control target)
    {
        var at = CenterOf(c, target);
        var finger = c.Window.TouchBegin(at, RawInputModifiers.None);
        c.Pump(50);
        c.Window.TouchEnd(finger, at, RawInputModifiers.None);
        c.Pump(400);
    }

    /// <summary>손가락으로 길게 누른다 — 누른 채 <paramref name="shake" /> 만큼 흔들렸다 뗀다.</summary>
    public static void Hold(CheckContext c, Control target, Vector shake = default)
    {
        var at = CenterOf(c, target);
        var finger = c.Window.TouchBegin(at, RawInputModifiers.None);
        TablesChecks.RunTimers(c, 900);
        if (shake != default) c.Window.TouchMove(finger, at + shake, RawInputModifiers.None);
        c.Pump(100);
        c.Window.TouchEnd(finger, at + shake, RawInputModifiers.None);
        TablesChecks.RunTimers(c, 400);
    }

    public static Point CenterOf(CheckContext c, Control target) =>
        target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), c.Window)!.Value;

    /// <summary>펼침 단추([더보기 ▾] 등)의 메뉴에서 고른다 — 메뉴는 다른 창이라 누르기 이벤트로 대신한다.</summary>
    public static void ClickMenu(CheckContext c, string menuKey, string itemKey)
    {
        ClickMenuItem(c, Visible<Button>(c).Last(b => b.Flyout is MenuFlyout
            && (LabelOf(b) == L.T(menuKey) || ToolTip.GetTip(b) as string == L.T(menuKey))), L.T(itemKey));
    }

    /// <summary>묶음 단추에서 하나를 고른다 — PC 는 펼침 메뉴, 휴대폰은 시트.</summary>
    public static void ChooseIn(CheckContext c, string menuKey, string itemKey, string? shot = null)
    {
        if (c.Desktop)
        {
            var button = Visible<Button>(c).First(b => b.Flyout is MenuFlyout && LabelOf(b) == L.T(menuKey));
            ClickAt(c, button);
            if (shot is not null) c.Shot(shot);
            button.Flyout!.Hide();
            ClickMenu(c, menuKey, itemKey);
            return;
        }

        Click(c, menuKey);
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        c.Pump(300);
        if (shot is not null) c.Shot(shot);
        Click(c, itemKey);
        c.Pump(300);
    }

    public static void ClickMenuItem(CheckContext c, Button button, string label)
    {
        ClickAt(c, button);
        var menu = (MenuFlyout)button.Flyout!;
        var item = menu.Items.OfType<MenuItem>().First(i => i.Header as string == label);
        menu.Hide();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        c.Pump(300);
    }

    /// <summary>표의 칸을 오른쪽 클릭해 복사 메뉴의 하나를 누른다 — 돌려주는 것은 클립보드의 글.</summary>
    public static async Task<string?> CopyFromMenuAsync(CheckContext c, Control cell, string itemKey, string? shot = null)
    {
        cell.BringIntoView();
        c.Pump(600); // 앞 클릭과 묶이지 않게
        c.Window.MouseDown(CenterOf(c, cell), MouseButton.Right);
        c.Window.MouseUp(CenterOf(c, cell), MouseButton.Right);
        c.Pump(300);
        if (shot is not null) c.Shot(shot);
        ClickAt(c, c.Window.GetVisualDescendants().OfType<MenuItem>().First(m => m.IsEffectivelyVisible && m.Header as string == L.T(itemKey)));
        return await ClipboardAsync(c);
    }

    public static async Task<string?> ClipboardAsync(CheckContext c)
    {
        var text = c.Window.Clipboard!.TryGetTextAsync();
        await c.Wait(text);
        return text.Result;
    }

    /// <summary>
    ///     표의 줄을 고른다 — 휴대폰은 카드를 눌러 상세 시트를 연다(작업 단추가 거기 있다). 위 단추에도 같은 글이 있을 수 있어
    ///     줄부터 찾고, 그 글이 든 줄이 여럿이면 똑같은 것을 고른다.
    /// </summary>
    public static void SelectRow(CheckContext c, string text)
    {
        // 화면 밖의 카드는 아직 만들어지지 않았다 — 나올 때까지 내린다
        for (var i = 0; i < 20 && !Shows(c, text) && Visible<ListBox>(c).FirstOrDefault(l => l.Classes.Contains("cards")) is { } cards; i++)
        {
            c.Window.MouseWheel(cards.TranslatePoint(new Point(cards.Bounds.Width / 2, cards.Bounds.Height / 2), c.Window)!.Value, new Vector(0, -2));
            c.Pump(100);
        }

        ClickAt(c, TextBlocks(c).Where(t => t.Text?.Contains(text) == true)
            .OrderByDescending(t => t.FindAncestorOfType<DataGridRow>() is not null || t.FindAncestorOfType<ListBoxItem>() is not null)
            .ThenByDescending(t => t.Text == text)
            .ThenBy(t => t.TranslatePoint(default, c.Window)?.X).First()); // 이름은 첫 열에 있다 — 다른 줄의 값일 수도 있다
        c.Pump(300);
    }

    public static void Type(CheckContext c, TextBox box, string text)
    {
        box.Focus();
        box.SelectAll();
        c.Window.KeyTextInput(text);
        c.Pump(100);
    }

    /// <summary>입력 폼의 칸 — 이름(문구 키) 바로 아래의 입력 칸.</summary>
    public static TextBox? FieldOrNull(CheckContext c, string labelKey) =>
        TextBlocks(c).Where(t => t.Text == L.T(labelKey)).Select(t => t.GetVisualParent()?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault())
            .FirstOrDefault(box => box is not null); // 화면 제목이 칸 이름과 같을 수 있다

    public static TextBox Field(CheckContext c, string labelKey) =>
        FieldOrNull(c, labelKey) ?? throw new InvalidOperationException($"입력 칸 '{L.T(labelKey)}' 이(가) 없습니다");

    /// <summary>이름을 적어 확인하는 칸 — 적을 이름이 칸의 이름에 보인다.</summary>
    public static string AskName(string name) => L.T("St_TypeToConfirm", name);

    /// <summary>입력 창이 가진 칸 — '고급'에 접혀 있거나 지금은 맞지 않아 숨은 것까지.</summary>
    public static List<FormField> Fields() =>
        [.. AppServices.Dialogs.Sheet!.GetVisualDescendants().Where(v => v.GetType().Name == "FormInput").Select(v => (FormField)v.GetType().GetProperty("Field")!.GetValue(v)!)];

    /// <summary>적거나 고르는 칸의 목록을 펼쳐 한 줄을 누른다 — 돌려주는 것은 목록의 값들.</summary>
    public static string PickFrom(CheckContext c, string labelKey, string value, string? shot = null, string? typed = null)
    {
        if (typed is not null) Type(c, Field(c, labelKey), typed);
        else ClickAt(c, ListButton(c, labelKey));
        c.WaitFor(() => Offered(c).Count > 0);
        var items = Offered(c);
        if (shot is not null) c.Shot(shot);
        ClickAt(c, items.First(i => $"{i.DataContext}" == value));
        return string.Join(" ", items.Select(i => $"{i.DataContext}"));
    }

    /// <summary>적거나 고르는 칸의 목록을 펼치는 단추.</summary>
    public static Button ListButton(CheckContext c, string labelKey) =>
        ((Panel)Field(c, labelKey).FindAncestorOfType<AutoCompleteBox>()!.Parent!).Children.OfType<Button>().Single();

    /// <summary>적거나 고르는 칸의 목록 전체 — 펼친 목록에는 보이는 줄만 만들어진다.</summary>
    public static List<string> AllOf(CheckContext c, string labelKey) =>
        [.. Field(c, labelKey).FindAncestorOfType<AutoCompleteBox>()!.ItemsSource!.Cast<object>().Select(i => $"{i}")];

    /// <summary>펼친 목록의 줄들 — 입력 창 밖(창의 맨 위 층)에 그려진다.</summary>
    public static List<ListBoxItem> Offered(CheckContext c) =>
        [.. c.Window.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible && i.DataContext?.GetType().DeclaringType?.Name == "SuggestBox")];

    public static CheckBox CheckBoxOf(CheckContext c, string labelKey) =>
        Visible<CheckBox>(c).First(b => b.Content as string == L.T(labelKey));

    /// <summary>이 기기의 파일을 끌어온 것 — 이름이 / 로 끝나면 폴더.</summary>
    public static async Task<DataTransfer> DraggedAsync(CheckContext c, params string[] names)
    {
        var storage = c.Window.StorageProvider;
        var data = new DataTransfer();
        foreach (var name in names)
        {
            var path = Path.Combine(AppServices.ProfilesDirectory!, "drag", name); // 검사가 끝나면 함께 지우는 폴더
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (name.EndsWith('/'))
            {
                var folder = storage.TryGetFolderFromPathAsync(new Uri(path));
                await c.Wait(folder);
                data.Add(DataTransferItem.CreateFile(folder.Result!));
                continue;
            }

            File.WriteAllText(path, "내용");
            var file = storage.TryGetFileFromPathAsync(new Uri(path));
            await c.Wait(file);
            data.Add(DataTransferItem.CreateFile(file.Result!));
        }

        return data;
    }

    /// <summary>옮기기도 허락하는 원본(탐색기)에서 끌어다 놓는다. 돌려주는 것은 원본이 받는 답 — '이동'이면 지우는 원본이 있다.</summary>
    public static DragDropEffects Drop(CheckContext c, Control target, IDataTransfer data, Action? over = null)
    {
        const DragDropEffects allowed = DragDropEffects.Copy | DragDropEffects.Move;
        var window = TopLevel.GetTopLevel(target)!;
        var at = target.TranslatePoint(new Point(200, 160), window)!.Value;
        window.DragDrop(at, RawDragEventType.DragEnter, data, allowed);
        window.DragDrop(at, RawDragEventType.DragOver, data, allowed);
        c.Pump(200);
        over?.Invoke();
        var answer = allowed;
        void Read(object? sender, DragEventArgs e) => answer = e.DragEffects;
        window.AddHandler(DragDrop.DropEvent, Read, RoutingStrategies.Bubble, handledEventsToo: true);
        window.DragDrop(at, RawDragEventType.Drop, data, allowed);
        window.RemoveHandler(DragDrop.DropEvent, Read);
        c.Pump(300);
        return answer;
    }

    /// <summary>입력 폼 아래의 오류 문구.</summary>
    public static string SheetError(CheckContext c) => SheetErrors(c).FirstOrDefault() ?? string.Empty;

    /// <summary>입력 창의 붉은 글 — 단추 글자는 빼고.</summary>
    public static List<string> SheetErrors(CheckContext c)
    {
        var red = Application.Current!.FindResource("BrushErr");
        return [.. TextBlocks(c).Where(t => ReferenceEquals(t.Foreground, red) && !string.IsNullOrEmpty(t.Text) &&
                                            t.FindAncestorOfType<Button>() is null).Select(t => t.Text!)];
    }

    /// <summary>쓰기 확인 창에서 진행한다.</summary>
    public static void Confirm(CheckContext c)
    {
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(200);
        AppServices.Dialogs.Current!.ConfirmCommand.Execute(null);
        c.Pump(300);
    }

    public static List<IReadOnlyDictionary<string, string>> Requests(CheckContext c, bool clear = false)
    {
        var read = c.Session.Api.GetTableAsync("__fake/requests" + (clear ? "?clear=1" : string.Empty));
        c.WaitFor(() => read.IsCompleted);
        return read.Result.ToList();
    }

    public static void ClearRequests(CheckContext c) => Requests(c, clear: true);

    /// <summary>가짜 서버의 기록 가운데 그렇게 시작하는 줄.</summary>
    public static List<string> ServerLog(string prefix)
    {
        var args = Environment.GetCommandLineArgs();
        using var file = new FileStream(args[Array.IndexOf(args, "--serverlog") + 1], FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return [.. new StreamReader(file).ReadToEnd().Split('\n').Where(line => line.StartsWith(prefix, StringComparison.Ordinal))];
    }

    /// <summary>서버가 그 경로의 요청을 받은 횟수(읽기도).</summary>
    public static int Asked(string path) => ServerLog("REQ ").Count(line => line.Contains(path));

    /// <summary>게스트 설정을 서버 쪽에서 바꾼다.</summary>
    public static void FakeConfig(CheckContext c, int vmid, string keyValue)
    {
        var set = c.Session.Api.GetTableAsync($"__fake/config?vmid={vmid}&{keyValue.Split('=', 2)[0]}={Uri.EscapeDataString(keyValue.Split('=', 2)[1])}");
        c.WaitFor(() => set.IsCompleted);
    }

    public static string Text(IReadOnlyDictionary<string, string> request) =>
        string.Join(" ", request.Select(p => p.Key is "method" or "path" ? p.Value : $"{p.Key}={p.Value}"));

    public static ComboBox Combo(CheckContext c, string labelKey) =>
        TextBlocks(c).Where(t => t.Text == L.T(labelKey)).SelectMany(t => t.GetVisualParent()!.GetVisualDescendants().OfType<ComboBox>()).First();

    /// <summary>고르는 칸의 목록을 펼쳐, 그 글로 시작하는 줄을 누른다.</summary>
    public static void PickItem(CheckContext c, string labelKey, string start, string? shot = null)
    {
        ClickAt(c, Combo(c, labelKey));
        c.Pump(200);
        if (shot is not null) c.Shot(shot);
        ClickAt(c, c.Window.GetVisualDescendants().OfType<ComboBoxItem>().First(item => item.IsEffectivelyVisible && $"{item.Content}".StartsWith(start)));
        c.Pump(300);
    }

    public static bool HasText(CheckContext c, string key, params object[] args) => TextBlocks(c).Any(t => t.Text == L.T(key, args));
}
