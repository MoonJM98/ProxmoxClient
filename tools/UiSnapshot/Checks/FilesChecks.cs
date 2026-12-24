using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Files;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>게스트 파일 화면 — 실제 누르기·길게 누르기로 하고, 지운 것은 서버가 받은 명령까지 본다.</summary>
public static class FilesChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenFilesAsync(c);
        if (c.Desktop)
        {
            RowMenu(c);
        }
        else
        {
            Toolbar(c);
            Taps(c);
            Holds(c);
            Download(c);
            BackButton(c);
        }

        await HomeAsync(c, home);
    }

    /// <summary>PC·태블릿의 표 — 오른쪽 단추(길게 누르기)로 연 메뉴는 그 줄을 가리킨다.</summary>
    private static void RowMenu(CheckContext c)
    {
        SelectRow(c, "report.pdf");
        var row = TextBlocks(c).First(t => t.Text == "notes.md").FindAncestorOfType<DataGridRow>()!;
        if (PlatformInfo.IsTouch)
        {
            Hold(c, row, new Vector(8, 6));
        }
        else
        {
            c.Window.MouseDown(CenterOf(c, row), MouseButton.Right);
            c.Window.MouseUp(CenterOf(c, row), MouseButton.Right);
            c.Pump(400);
        }

        c.Shot("files-table-menu");
        var keys = string.Join(" · ", Menu(c).Select(item => item.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "PART_InputGestureText").Text).Where(t => !string.IsNullOrEmpty(t)));
        c.Check("파일 메뉴의 단축키", PlatformInfo.IsTouch ? "손가락 화면에는 없음" : "'Return' 이 아니라 'Enter'", keys,
            keys == (PlatformInfo.IsTouch ? "" : "Enter · Ctrl+Shift+C · F2 · Delete · F5"));

        ClearRequests(c);
        ClickAt(c, MenuEntry(c, "GuestFiles_Delete"));
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        var asked = AppServices.Dialogs.Current!.Message.Replace('\n', ' ');
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        c.Check("고르지 않은 줄에서 연 메뉴의 [지우기]", "그 줄만 묻고, 취소하면 보내지 않음", $"{asked} · {Requests(c).Count}건", asked.Contains("notes.md") && !asked.Contains("report.pdf") && Requests(c).Count == 0);

        // 큰 폴더를 읽다 실패하면 묻는 동안에도 앞 폴더로 돌아간다 — 그때처럼 창 아래에서 폴더를 바꾼다
        ClickAt(c, Visible<Button>(c).First(b => (ToolTip.GetTip(b) as string)?.StartsWith(L.T("GuestFiles_Delete")) == true));
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        typeof(GuestFilesPanel).GetMethod("NavigateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Visible<GuestFilesPanel>(c).Single(), ["/var"]);
        c.Pump(500);
        var moved = Folder(c);
        Confirm(c);
        c.WaitFor(() => Removed(c).Count > 0);
        c.Check("지울지 묻는 동안 폴더가 바뀜", "물은 폴더의 것을 지움", $"{moved} · {string.Join(" / ", Removed(c)).ReplaceLineEndings(" ")}", moved == "/var" && Removed(c).Single().EndsWith("\n/\nnotes.md"));
    }

    /// <summary>휴대폰의 도구 줄 — 한 줄이고, 고르면 같은 자리에서 고른 것으로 할 일로 바뀐다.</summary>
    private static void Toolbar(CheckContext c)
    {
        c.Shot("files-phone");
        var plain = ToolNames(c);
        c.Check("도구 줄", "한 줄에 위로·새로고침·올리기·연결 방식·더 보기", plain,
            plain == Join("GuestFiles_Up", "GuestFiles_Refresh", "GuestFiles_Upload", "Guest2_FilesMethod", "Common_More") && OneRow(c));

        TextScale.UserPercent = 140;
        c.Pump(300);
        c.Shot("files-phone-large-text");
        c.Check("큰 글자", "그래도 한 줄", $"{TextScale.Current:0.##}배 · {Tools(c).Max(b => b.Bounds.Right)}", OneRow(c));
        TextScale.UserPercent = 100;
        c.Pump(300);

        Tap(c, Tip(c, "Common_More"));
        c.Shot("files-phone-more");
        var more = MenuNames(c);
        c.Check("⋯", "고른 것이 없으면 내려받기·이름 바꾸기·지우기는 꺼짐", more,
            more == $"{L.T("GuestFiles_NewFolder")} · {L.T("GuestFiles_ShowHidden")} · ({L.T("GuestFiles_Download")}) · ({L.T("GuestFiles_Rename")}) · ({L.T("GuestFiles_Delete")})");
        Tap(c, MenuEntry(c, "GuestFiles_ShowHidden"));
        var hidden = Names(c).Contains(".bashrc");
        Tap(c, Tip(c, "Common_More"));
        Tap(c, MenuEntry(c, "GuestFiles_ShowHidden"));
        c.Check("⋯ 의 숨김 파일", "끄면 숨고 다시 켜면 보임", $"{hidden} → {Names(c).Contains(".bashrc")}", !hidden && Names(c).Contains(".bashrc"));
    }

    private static void Taps(CheckContext c)
    {
        var top = Row(c, "bin").TranslatePoint(default, c.Window)!.Value.Y;
        Tap(c, Row(c, "notes.md"));
        c.Shot("files-phone-picked");
        var tools = ToolNames(c);
        c.Check("파일을 누름", "골라지고, 도구 줄이 그 파일로 할 일로 바뀜", $"{Picked(c)} · {tools}",
            Picked(c) == "notes.md" && Shows(c, L.T("Main2_SelectedCount", 1)) && OneRow(c)
            && tools == Join("Files_Unselect", "GuestFiles_Download", "GuestFiles_Rename", "GuestFiles_Delete", "Common_More"));
        c.Check("고를 때의 목록", "제자리(줄이 밀리지 않음)", $"{top} → {Row(c, "bin").TranslatePoint(default, c.Window)!.Value.Y}", Row(c, "bin").TranslatePoint(default, c.Window)!.Value.Y == top);

        Tap(c, Row(c, "etc"));
        c.Shot("files-phone-picked-two");
        c.Check("고른 것이 있을 때 폴더를 누름", "열리지 않고 함께 골라짐 · 이름 바꾸기는 꺼짐", $"{Folder(c)} · {Picked(c)} · 이름 바꾸기 {Tip(c, "GuestFiles_Rename").IsEnabled}",
            Folder(c) == "/" && Picked(c) == "etc, notes.md" && !Tip(c, "GuestFiles_Rename").IsEnabled);
        Tap(c, Row(c, "etc"));
        var one = Picked(c);
        Tap(c, Tip(c, "Files_Unselect"));
        c.Check("다시 누름 · [선택 풀기]", "풀리고, 다 풀면 도구 줄이 돌아옴", $"{one} → {Picked(c)} · {ToolNames(c)}", one == "notes.md" && Picked(c) == "" && Tip(c, "GuestFiles_Upload").IsEnabled);

        var list = Cards(c);
        Tap(c, Row(c, "var"));
        c.Shot("files-phone-folder");
        c.Check("폴더를 한 번 누름", "그 폴더가 열리고 맨 위부터 보임", $"{Folder(c)} · 고른 것 '{Picked(c)}' · 밀림 {list.Scroll!.Offset.Y}",
            Folder(c) == "/var" && Picked(c) == "" && list.Scroll!.Offset.Y == 0);
        Tap(c, Tip(c, "GuestFiles_Up"));

        var at = CenterOf(c, Row(c, "home"));
        for (var i = 0; i < 2; i++)
        {
            c.Window.TouchEnd(c.Window.TouchBegin(at, RawInputModifiers.None), at, RawInputModifiers.None);
            c.Pump(100); // 첫 누름에 열린 폴더가 그려진 뒤에 두 번째가 닿는다
        }

        c.Pump(500);
        c.Check("폴더를 빠르게 두 번 누름", "한 번만 들어감", $"{Folder(c)} · 고른 것 '{Picked(c)}'", Folder(c) == "/home" && Picked(c) == "");
        Tap(c, Tip(c, "GuestFiles_Up"));

        string[] deep = ["var", "home", "root", "usr", "srv"];
        foreach (var name in deep) Tap(c, Row(c, name));
        c.Shot("files-phone-deep");
        var last = Visible<Button>(c).Last(b => ToolTip.GetTip(b) as string == Folder(c));
        var left = c.Window.ClientSize.Width - last.TranslatePoint(new Point(last.Bounds.Width, 0), c.Window)!.Value.X;
        c.Window.Width -= 52;
        c.Pump(300);
        var leftNarrow = c.Window.ClientSize.Width - last.TranslatePoint(new Point(last.Bounds.Width, 0), c.Window)!.Value.X;
        c.Window.Width += 52;
        c.Pump(300);
        c.Check("깊은 폴더", "주소 줄에 지금 폴더가 보임(화면이 좁아져도)", $"{Folder(c)} · 오른쪽 여백 {left}, 좁히면 {leftNarrow}", Folder(c) == "/" + string.Join('/', deep) && left >= 8 && leftNarrow >= 8);
        foreach (var _ in deep) Tap(c, Tip(c, "GuestFiles_Up"));
    }

    /// <summary>길게 누르기 — 메뉴가 가리키는 것은 고른 것이 아니라 누른 줄이다.</summary>
    private static void Holds(CheckContext c)
    {
        Tap(c, Row(c, "report.pdf"));
        Hold(c, Row(c, "notes.md"), new Vector(8, 6));
        c.Shot("files-phone-hold");
        c.Check("고르지 않은 줄을 길게 누름(손가락이 조금 흔들림)", "메뉴가 남아 있고 맨 위가 [선택]", $"{MenuNames(c)} · 고른 것 {Picked(c)}",
            MenuNames(c) == Join("Files_Select", "GuestFiles_Download", "GuestFiles_CopyPath", "GuestFiles_Rename", "GuestFiles_Delete") && Picked(c) == "report.pdf");

        ClearRequests(c);
        Tap(c, MenuEntry(c, "GuestFiles_Delete"));
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("files-phone-hold-delete");
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.Pump(500);
        var removed = Removed(c);
        c.Check("그 메뉴에서 [지우기]", "누른 줄만 묻고 그것만 지움(따로 고른 것은 그대로)", $"{asked} · {string.Join(" / ", removed)}".ReplaceLineEndings(" "),
            asked == L.T("GuestFiles_DeleteConfirm", "notes.md", 1, "/") && removed.Count == 1 && removed[0].Contains("notes.md") && !removed[0].Contains("report.pdf") && Picked(c) == "report.pdf");

        Hold(c, Row(c, "report.pdf"));
        var chosen = MenuNames(c);
        Tap(c, MenuEntry(c, "Files_Unselect"));
        c.Check("고른 줄을 길게 누름", "맨 위가 [선택 풀기]", $"{chosen} → '{Picked(c)}'", chosen.StartsWith(L.T("Files_Unselect")) && Picked(c) == "");

        Hold(c, Row(c, "etc"));
        c.Shot("files-phone-hold-folder");
        var folder = MenuNames(c);
        var stayed = Folder(c);
        Tap(c, MenuEntry(c, "Files_Select"));
        c.Check("폴더를 길게 누름", "손을 떼도 열리지 않고, [선택]으로 고름", $"{folder} · {stayed} → {Picked(c)}",
            folder.StartsWith(L.T("Files_Select")) && folder.Contains(L.T("GuestFiles_Open")) && stayed == "/" && Picked(c) == "etc");
        Tap(c, Tip(c, "Files_Unselect"));

        Hold(c, Tip(c, "GuestFiles_Upload"));
        c.Check("아이콘 단추를 길게 누름", "이름을 알리고 실행하지 않음", AppServices.Dialogs.ToastText ?? "없음", AppServices.Dialogs.ToastText == L.T("GuestFiles_Upload"));
    }

    private static void Download(CheckContext c)
    {
        SavePicker.Use(c.Window);
        Tap(c, Row(c, "README.txt"));
        Tap(c, Tip(c, "GuestFiles_Download"));
        c.WaitFor(() => Shows(c, L.T("GuestFiles_Downloaded", 1)));
        c.Shot("files-phone-downloaded");
        var saved = Path.GetFileName(SavePicker.Saved)!;
        var content = File.ReadAllText(SavePicker.Saved!);
        Tap(c, Tip(c, "Files_Unselect"));
        Hold(c, Row(c, "etc"));
        Tap(c, MenuEntry(c, "GuestFiles_Download"));
        c.WaitFor(() => Shows(c, L.T("GuestFiles_Downloaded", 1)));
        c.Check("[내려받기]", "파일은 그 이름으로, 폴더는 tar 로 저장", $"{saved} '{content.Split('\n')[0]}' · {Path.GetFileName(SavePicker.Saved)}",
            saved == "README.txt" && content.Contains("README.txt") && Path.GetFileName(SavePicker.Saved) == "etc.tar");
    }

    /// <summary>기기의 뒤로 가기 — 화면을 떠나기 전에 메뉴와 선택부터 물린다.</summary>
    private static void BackButton(CheckContext c)
    {
        var page = c.Nav.CurrentPage;
        foreach (var key in new[] { "Common_More", "Guest2_FilesMethod" })
        {
            Tap(c, Tip(c, key));
            var opened = MenuNames(c);
            Back();
            c.Check($"{L.T(key)} 메뉴를 열고 뒤로 가기", "메뉴만 닫히고 화면은 그대로", $"{opened} → '{MenuNames(c)}' · 화면 {c.Nav.CurrentPage == page}", opened != "" && MenuNames(c) == "" && c.Nav.CurrentPage == page);
        }

        Tap(c, Row(c, "notes.md"));
        Hold(c, Row(c, "etc"));
        Back();
        var menu = $"메뉴 {MenuNames(c) != ""} · {Picked(c)}";
        Back();
        var picked = $"'{Picked(c)}' · 화면 {c.Nav.CurrentPage == page}";
        Back();
        c.Check("기기의 뒤로 가기", "메뉴를 닫고, 선택을 풀고, 그다음에 화면을 떠남", $"{menu} → {picked} → 화면 {c.Nav.CurrentPage == page}",
            menu == "메뉴 False · notes.md" && picked == "'' · 화면 True" && c.Nav.CurrentPage != page);

        void Back()
        {
            c.Window.RaiseEvent(new RoutedEventArgs(TopLevel.BackRequestedEvent));
            c.Pump(600);
        }
    }

    // ------------------------------------------------------------ 도우미

    /// <summary>파일 화면을 열고 에이전트로 읽는 것을 허락한다.</summary>
    private static async Task OpenFilesAsync(CheckContext c)
    {
        await OpenAsync(c, 100, c.Desktop ? "summary" : "files");
        if (c.Desktop) OpenTab(c, "GuestFiles_Toggle");
        Confirm(c);
        c.WaitFor(() => Shows(c, "etc"));
    }

    private static ListBox Cards(CheckContext c) => Visible<ListBox>(c).Single(list => list.Classes.Contains("cards"));

    /// <summary>카드 목록의 줄 — 화면 밖이면 보이는 곳까지 민다(그때 만들어진다).</summary>
    private static ListBoxItem Row(CheckContext c, string name)
    {
        var list = Cards(c);
        var row = list.Items.OfType<GuestFileRow>().First(r => r.Name == name);
        list.ScrollIntoView(row);
        c.Pump(200);
        return (ListBoxItem)list.ContainerFromItem(row)!;
    }

    private static List<string> Names(CheckContext c) => [.. Cards(c).Items.OfType<GuestFileRow>().Select(row => row.Name)];

    private static string Picked(CheckContext c) => string.Join(", ", Cards(c).SelectedItems!.OfType<GuestFileRow>().Select(row => row.Name).Order(StringComparer.Ordinal));

    /// <summary>주소 줄의 마지막 폴더.</summary>
    private static string Folder(CheckContext c) => Visible<Button>(c).Select(b => ToolTip.GetTip(b) as string).Last(tip => tip?.StartsWith('/') == true)!;

    private static Button Tip(CheckContext c, string key) => Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T(key));

    /// <summary>서버가 받은 지우기 명령들.</summary>
    private static List<string> Removed(CheckContext c) => [.. Requests(c).Select(Text).Where(request => request.Contains("rm "))];

    /// <summary>주소 줄 위의 단추들 — 왼쪽부터.</summary>
    private static List<Button> Tools(CheckContext c)
    {
        var address = CenterOf(c, Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == "/")).Y;
        return [.. Visible<GuestFilesPanel>(c).Single().GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && CenterOf(c, b).Y < address - 20).OrderBy(b => CenterOf(c, b).X)];
    }

    private static string ToolNames(CheckContext c) => string.Join(" · ", Tools(c).Select(b => ToolTip.GetTip(b)));

    /// <summary>단추가 모두 한 줄에 있고 서로 겹치거나 화면을 벗어나지 않는다.</summary>
    private static bool OneRow(CheckContext c)
    {
        var tools = Tools(c).Select(b => new Rect(b.TranslatePoint(default, c.Window)!.Value, b.Bounds.Size)).ToList();
        return tools.All(t => t.Y == tools[0].Y && t.Height >= 48 && t.Width >= 48 && t.Right <= c.Window.ClientSize.Width)
               && tools.Zip(tools.Skip(1)).All(pair => pair.First.Right <= pair.Second.X);
    }

    private static string Join(params string[] keys) => string.Join(" · ", keys.Select(key => L.T(key)));

    /// <summary>펼친 메뉴의 항목들 — 메뉴는 창의 맨 위 층에 그려진다.</summary>
    private static List<MenuItem> Menu(CheckContext c) => [.. c.Window.GetVisualDescendants().OfType<MenuItem>().Where(item => item.IsEffectivelyVisible)];

    /// <summary>펼친 메뉴의 이름들 — 꺼진 것은 괄호 안에.</summary>
    private static string MenuNames(CheckContext c) => string.Join(" · ", Menu(c).Select(item => item.IsEnabled ? $"{item.Header}" : $"({item.Header})"));

    private static MenuItem MenuEntry(CheckContext c, string key) => Menu(c).First(item => item.Header as string == L.T(key));
}
