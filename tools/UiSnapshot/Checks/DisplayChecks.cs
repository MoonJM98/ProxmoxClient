using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Main;
using ProxmoxClient.UI.Views.Settings;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>글자 크기와 폭 — 바꾸면 열려 있는 화면이 따라가고, 넓은 화면에서 본문·단추가 늘어지지 않으며, 작거나 흐린 글이 없다.</summary>
public static class DisplayChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage!;
        c.WaitFor(() => Shows(c, "web-01"));
        c.Pump(500);
        if (c.Main is not null) await KeysAsync(c, home);
        await SettingAsync(c, home);
        await LiveAsync(c, home);
        if (!c.Desktop) await WideAsync(c, home);
        if (c.Main is { } main) await SmallAsync(c, main, home);
        await ScreensAsync(c, home);
    }

    private static AppSettings Stored => new AppSettingsStore().LoadAsync().GetAwaiter().GetResult();

    private static int Saved => Stored.TextPercent;

    private static void Press(CheckContext c, Key key, RawInputModifiers more = RawInputModifiers.None)
    {
        c.Window.KeyPress(key, RawInputModifiers.Control | more, PhysicalKey.None, null);
        c.Window.KeyRelease(key, RawInputModifiers.Control | more, PhysicalKey.None, null);
        c.Pump(300);
    }

    /// <summary>지금 화면의 첫 표 — 글자 크기와 줄 높이.</summary>
    private static (double Font, double Row) Table(CheckContext c)
    {
        var row = Visible<DataGridRow>(c).First();
        return (row.FindAncestorOfType<DataGrid>()!.FontSize, row.Bounds.Height);
    }

    /// <summary>Ctrl+= · Ctrl+- · Ctrl+0 — 메인 창의 어느 화면에서나 바로 바뀌고, 뒤에 있던 화면도 따라가며, 저장된다.</summary>
    private static async Task KeysAsync(CheckContext c, Page home)
    {
        var normal = Table(c);
        string Show((double Font, double Row) table) => $"글자 {table.Font} 줄 {table.Row:0}";
        bool Is((double Font, double Row) table, double ratio) => Math.Abs(table.Font / normal.Font - ratio) < 0.04 && table.Row >= table.Font * 2;

        Press(c, Key.OemPlus);
        Press(c, Key.OemPlus, RawInputModifiers.Shift);
        var bigger = Table(c);
        c.Shot("display-keys-120");
        c.Check("Ctrl+= · Ctrl++", "표의 글자가 1.2배, 줄도 함께, 저장됨", $"{Show(normal)} → {Show(bigger)} · 저장 {Saved}%", Is(bigger, 1.2) && Saved == 120);

        await OpenAsync(c, 100, "hardware");
        c.WaitFor(() => Visible<DataGridRow>(c).Any());
        var there = Table(c);
        for (var i = 0; i < 6; i++) Press(c, Key.OemMinus);
        var smaller = Table(c);
        c.Shot("display-keys-80");
        c.Check("게스트 화면에서 Ctrl+-", "열려 있는 표가 줄고 80% 에서 멈춤", $"{Show(there)} → {Show(smaller)} · 저장 {Saved}%",
            Is(there, 1.2) && Is(smaller, 0.8) && Saved == AppSettings.MinTextPercent);
        await HomeAsync(c, home);
        var back = Table(c);
        Press(c, Key.D0);
        var reset = Table(c);
        c.Check("Ctrl+0", "뒤에 있던 메인 화면도 80% 였다가 처음 크기로", $"{Show(back)} → {Show(reset)} · 저장 {Saved}%",
            Is(back, 0.8) && reset == normal && Saved == AppSettings.DefaultTextPercent);
    }

    /// <summary>설정의 [글자 크기] — 고르면 바로 그 크기로 보이고, 저장하지 않고 나가면 돌아간다.</summary>
    private static async Task SettingAsync(CheckContext c, Page home)
    {
        async Task<TextBlock> OpenSettings()
        {
            await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), new AppSettingsPage(Stored)));
            c.Pump(600);
            return TextBlocks(c).First(t => t.Text == L.T("Disp_TextSize"));
        }

        var label = await OpenSettings();
        var normal = label.FontSize;
        Choose(c, "Disp_TextLargest");
        var preview = label.FontSize;
        c.Shot("display-setting-preview");
        var before = Saved;
        CancelPage(c);
        c.Check("글자 크기 — 취소", "고르면 바로 1.3배로 보이고, 닫으면 저장되지 않고 돌아감", $"{normal} → {preview} → {TextScale.UserPercent}% · 저장 {before}%",
            Math.Abs(preview / normal - 1.3) < 0.04 && before == 100 && TextScale.UserPercent == 100 && Saved == 100 && c.Nav.CurrentPage == home);

        await OpenSettings();
        Choose(c, "Disp_TextLarge");
        Click(c, "AppSettingsWindow_12");
        c.WaitFor(() => c.Nav.CurrentPage == home);
        c.Pump(600);
        c.Shot("display-setting-saved");
        var saved = (TextScale.UserPercent, Saved);
        await OpenSettings();
        var shown = $"{(Combo(c, "Disp_TextSize").SelectedItem as ComboBoxItem)?.Content}";
        Choose(c, "Disp_TextNormal");
        Click(c, "AppSettingsWindow_12");
        c.WaitFor(() => c.Nav.CurrentPage == home);
        c.Pump(600);
        c.Check("글자 크기 — 저장", "115% 로 남고, 다시 열면 그 값, 보통으로 되돌리면 100%", $"{saved} · {shown} · {TextScale.UserPercent}% · 저장 {Saved}%",
            saved == (115, 115) && shown == $"{L.T("Disp_TextLarge")} (115%)" && TextScale.UserPercent == 100 && Saved == 100);
    }

    /// <summary>[글자 크기]를 펼쳐 한 줄을 누른다 — 목록은 다른 창에 그려진다.</summary>
    private static void Choose(CheckContext c, string labelKey)
    {
        var box = Combo(c, "Disp_TextSize");
        ClickAt(c, box);
        var item = box.GetRealizedContainers().First(x => $"{(x as ContentControl)?.Content}".StartsWith($"{L.T(labelKey)} ", StringComparison.Ordinal));
        var top = TopLevel.GetTopLevel(item)!;
        var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), top)!.Value;
        top.MouseMove(at);
        top.MouseDown(at, MouseButton.Left);
        top.MouseUp(at, MouseButton.Left);
        c.Pump(500);
    }

    /// <summary>펼친 폴더블·눕힌 휴대폰 — 본문을 가운데로 모으고(스크롤 막대는 화면 끝에), 단추·하단 탭도 늘어지지 않는다.</summary>
    private static async Task WideAsync(CheckContext c, Page home)
    {
        var (width, height) = (c.Window.Width, c.Window.Height);
        foreach (var size in new[] { new Size(884, 1104), new Size(915, 412), new Size(width, height) })
        {
            (c.Window.Width, c.Window.Height) = (size.Width, size.Height);
            c.Pump(800);
            var name = $"{size.Width:0}";
            var bad = new List<string>();
            var widest = 0d;
            void Look(string screen)
            {
                foreach (var body in Visible<Control>(c).Where(x => x.Classes.Contains("body") && x.Bounds.Width > 0))
                {
                    var left = body.TranslatePoint(default, c.Window)!.Value.X;
                    widest = Math.Max(widest, body.Bounds.Width);
                    if (body.Bounds.Width > 744 || Math.Abs(left * 2 + body.Bounds.Width - size.Width) > 2)
                        bad.Add($"{screen} {body.GetType().Name} {left:0}+{body.Bounds.Width:0}");
                }

                bad.AddRange(Visible<ScrollViewer>(c).Where(x => x.Extent.Height > x.Viewport.Height + 1 && x.FindAncestorOfType<ScrollViewer>() is null && x.FindAncestorOfType<TextBox>() is null)
                    .Where(x => Math.Abs(x.TranslatePoint(new Point(x.Bounds.Width, 0), c.Window)!.Value.X - size.Width) > 1).Select(x => $"{screen} 스크롤 막대가 화면 끝이 아님 {x.Bounds}"));
                bad.AddRange(DisplayAudit.TooWide(c.Window).Select(x => $"{screen} {x}"));
            }

            foreach (var tab in c.Window.GetVisualDescendants().OfType<TabItem>().Where(t => t.IsEffectivelyVisible).ToList())
            {
                ClickAt(c, tab);
                Look($"{tab.Header}");
            }

            var tabs = c.Window.GetVisualDescendants().OfType<TabItem>().Where(t => t.IsEffectivelyVisible).ToList();
            var bar = tabs.Sum(t => t.Bounds.Width);
            ClickAt(c, tabs[0]);
            c.Shot($"display-wide-{name}");

            ClickAt(c, TextBlocks(c).First(t => t.Text == "web-01"));
            c.WaitFor(() => HasText(c, "Console_Open") || Visible<Button>(c).Any(b => LabelOf(b) == L.T("Console_Open")));
            c.Pump(800);
            Look("게스트");
            c.Shot($"display-wide-{name}-guest");
            var tile = Visible<Button>(c).Where(b => b.Classes.Contains("tile")).Max(b => b.Bounds.Width);
            var console = Visible<Button>(c).First(b => LabelOf(b) == L.T("Console_Open")).Bounds.Width;
            await HomeAsync(c, home);

            var isWide = size.Width > 800;
            c.Check($"폭 {name}", isWide ? "본문 720 까지 가운데, 스크롤 막대는 화면 끝, 타일 140·[콘솔] 400·하단 탭 560 까지" : "본문이 화면을 채움",
                $"본문 {widest:0} · 타일 {tile:0} · 콘솔 {console:0} · 탭 {bar:0} {string.Join(" / ", bad.Distinct())}",
                bad.Count == 0 && tile <= 141 && console <= 401 && bar <= Math.Min(size.Width, 561) && widest >= Math.Min(size.Width - 40, 700));
        }
    }

    /// <summary>작은 태블릿(짧은 변 600)과 글자를 키운 작은 PC 창 — 단추가 화면 밖으로 나가거나 겹치지 않고, 이름과 값이 잘리지 않는다.</summary>
    private static async Task SmallAsync(CheckContext c, MainViewModel main, Page home)
    {
        var (width, height) = (c.Window.Width, c.Window.Height);
        (c.Window.Width, c.Window.Height) = PlatformInfo.IsTouch ? (600, 960) : (900, 700);
        var bad = new List<string>();
        void Fits(string screen)
        {
            c.Pump(800);
            bad.AddRange(Visible<Control>(c).Where(x => x is Button or TextBox or ComboBox or CalendarDatePicker && x.FindAncestorOfType<DataGrid>() is null)
                .Select(x => (Label: x is TextBox box ? box.PlaceholderText : LabelOf(x) is { Length: > 0 } label ? label : ToolTip.GetTip(x) as string ?? x.GetType().Name,
                    Right: x.TranslatePoint(new Point(x.Bounds.Width, 0), c.Window)!.Value.X,
                    Edge: x.GetTransformedBounds() is { Clip.Width: > 0 } shown ? shown.Clip.Right : c.Window.Width)) // 저를 담은 카드의 끝
                .Where(x => x.Right > x.Edge + 1).Select(x => $"{screen} '{x.Label}' {x.Right:0}px({x.Edge:0} 에서 잘림)"));
            var periods = Visible<ListBoxItem>(c).Where(i => i.Parent is ListBox list && list.Classes.Contains("timeframes"));
            var buttons = Visible<Button>(c).Where(b => b.FindAncestorOfType<DataGrid>() is null).Concat<Control>(periods)
                .Select(b => (Label: LabelOf(b) is { Length: > 0 } label ? label : ToolTip.GetTip(b) as string ?? b.Name, Area: DisplayAudit.VisibleRect(b)?.Deflate(1) ?? default))
                .ToList();
            bad.AddRange(buttons.SelectMany((a, i) => buttons.Skip(i + 1).Where(b => a.Area.Intersects(b.Area)).Select(b => $"{screen} '{a.Label}'·'{b.Label}' 겹침")));
            bad.AddRange(TextBlocks(c).Where(t => t.Classes.Contains("figure") && t.TextLayout.TextLines.Any(l => l.HasCollapsed))
                .Select(t => $"{screen} '{t.Text}' 잘림"));
        }

        void Look(string screen)
        {
            Fits(screen);
            bad.AddRange(Visible<CheckBox>(c).SelectMany(box => box.GetVisualDescendants().OfType<TextBlock>()).Where(t => t.TextLayout.TextLines.Count > 1)
                .Select(t => $"{screen} '{t.Text}' {t.TextLayout.TextLines.Count}줄"));
            bad.AddRange(DisplayAudit.CutLabels(c.Window).Select(x => $"{screen} {x} 끊김"));
        }

        foreach (var percent in PlatformInfo.IsTouch ? new[] { 100, 130 } : [150])
        {
            TextScale.UserPercent = percent;
            main.NavIndex = 0;
            Look($"{percent}% 게스트");
            SelectRow(c, "web-01");
            Look($"{percent}% 고른 게스트");
            c.Shot($"display-small-{percent}");
            var name = TextBlocks(c).First(t => t.Name == "GuestName");
            if (name.TextLayout.TextLines[0].HasCollapsed) bad.Add($"{percent}% 이름이 잘림 {name.Bounds.Width:0}px");
            main.ClearSelectionCommand.Execute(null);
            for (var tab = 1; tab < 4; tab++)
            {
                main.NavIndex = tab;
                Look($"{percent}% 탭 {tab}");
            }

            c.Shot($"display-small-{percent}-tasks");
            await OpenAsync(c, 100, "files");
            AppServices.Dialogs.HandleBack(); // 에이전트로 읽을지 묻는 창
            Look($"{percent}% 파일");
            c.Shot($"display-small-{percent}-files");
            var address = Visible<Border>(c).First(b => ToolTip.GetTip(b) as string == L.T("GuestFiles_BreadcrumbHint")).Bounds.Width;
            if (address < 170) bad.Add($"{percent}% 파일의 주소 칸 {address:0}px");
            await HomeAsync(c, home);
            await OpenAsync(c, 200, "options");
            Look($"{percent}% CT 관리 창");
            c.Shot($"display-small-{percent}-guest");
            await HomeAsync(c, home);
            await OpenAsync(c, 100, "summary");
            Look($"{percent}% VM 요약");
            c.Shot($"display-small-{percent}-summary");
            await HomeAsync(c, home);

            // 골라야 나오는 날짜 칸과 로그 찾기의 ↑ ↓
            await OpenDatacenterAsync(c, "GuestTab_Tasks");
            PickDates();
            Look($"{percent}% 작업 기록");
            await HomeAsync(c, home);
            await OpenNodeAsync(c, "pve1", "NodeTab_Syslog");
            PickDates();
            Visible<TextBox>(c).First(t => t.PlaceholderText == L.T("Tables_LogFind")).Text = "pve1";
            Look($"{percent}% 로그");
            c.Shot($"display-small-{percent}-log");
            OpenTab(c, "NodeTab_Time");
            Look($"{percent}% 시간");
            OpenTab(c, "NodeTab_Certificates");
            Look($"{percent}% 인증서");
            await HomeAsync(c, home);
        }

        if (PlatformInfo.IsTouch) // 가장 큰 글자를 되돌리러 오는 화면
        {
            TextScale.UserPercent = AppSettings.MaxTextPercent;
            await c.Wait(main.OpenAppSettingsCommand.ExecuteAsync(null));
            Fits($"{AppSettings.MaxTextPercent}% 설정");
            c.Shot("display-small-settings");
            await HomeAsync(c, home);
        }

        void PickDates()
        {
            var period = Visible<ComboBox>(c).First(b => b.Items.Contains(L.T("Tables_PeriodPick")));
            period.SelectedIndex = period.ItemCount - 1;
        }

        main.NavIndex = 0;
        TextScale.UserPercent = AppSettings.DefaultTextPercent;
        (c.Window.Width, c.Window.Height) = (width, height);
        c.Pump(800);
        await HomeAsync(c, home);
        c.Check("작은 창", "단추와 칸이 화면 안에 겹치지 않게, 확인란은 한 줄, 고른 게스트의 이름·합계·파일 주소가 다 보임", string.Join(" / ", bad.Distinct()), bad.Count == 0);
    }

    /// <summary>화면을 열어 둔 채 바꿔도 단추가 옛 폭에 남아 글자가 끊기지 않는다 — 탭 칩과, 앞서 한 번 떴던 확인 창.</summary>
    private static async Task LiveAsync(CheckContext c, Page home)
    {
        var cut = new List<string>();
        async Task AskAsync()
        {
            var asked = AppServices.Dialogs.ConfirmAsync(L.T("Action_Delete"), "web-01");
            c.Pump(400);
            cut.AddRange(DisplayAudit.CutLabels(c.Window).Select(x => $"확인 창 {x}"));
            AppServices.Dialogs.HandleBack();
            await c.Wait(asked);
        }

        await OpenAsync(c, 100, "backup");
        await AskAsync();
        TextScale.UserPercent = 130;
        c.Pump(500);
        cut.AddRange(DisplayAudit.CutLabels(c.Window).Select(x => $"탭 {x}"));
        await AskAsync();
        TextScale.UserPercent = AppSettings.DefaultTextPercent;
        await HomeAsync(c, home);
        c.Check("열어 둔 채 바꾼 글자 크기", "단추 글자가 끊기지 않음", string.Join(", ", cut), cut.Count == 0);
    }

    /// <summary>주요 화면에 늘어진 단추·칸, 12px 보다 작은 글(터치), 바탕과 4.5:1 이 안 되는 글, 글자 크기 설정을 따르지 않는 글이 없다.</summary>
    private static async Task ScreensAsync(CheckContext c, Page home)
    {
        var (width, height) = (c.Window.Width, c.Window.Height);
        if (!PlatformInfo.IsTouch) (c.Window.Width, c.Window.Height) = (1920, 1080);
        c.Pump(500);
        var bad = new List<string>();
        var seen = 0;
        void Look(string screen)
        {
            c.Pump(700);
            seen++;
            bad.AddRange(DisplayAudit.All(c.Window).Select(x => $"{screen} | {x}"));
            bad.AddRange(DisplayAudit.NotScaled(c.Window, c.Pump).Select(x => $"{screen} | 박힌 글자 | {x}"));
        }

        Look("첫 화면");
        SelectRow(c, "web-01");
        Look("고른 게스트");
        await HomeAsync(c, home);
        foreach (var tab in new[] { "hardware", "backup", "snapshots", "firewall", "options", "files" })
        {
            await OpenAsync(c, 100, tab);
            Look($"게스트 {tab}");
            await HomeAsync(c, home);
        }

        foreach (var tab in new[] { "GuestTab_Summary", "DcTab_Storage", "GuestTab_Backup", "GuestTab_Firewall", "DcTab_Users", "GuestTab_Options" })
        {
            await OpenDatacenterAsync(c, tab);
            Look($"데이터센터 {L.T(tab)}");
            await HomeAsync(c, home);
        }

        foreach (var tab in new[] { "GuestTab_Summary", "NodeTab_Network", "NodeTab_Services" })
        {
            await OpenNodeAsync(c, "pve1", tab);
            Look($"노드 {L.T(tab)}");
            await HomeAsync(c, home);
        }

        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), new AppSettingsPage(c.Session.Settings)));
        Look("설정");
        await HomeAsync(c, home);
        (c.Window.Width, c.Window.Height) = (width, height);
        c.Pump(500);
        c.Check("화면마다", "늘어진 단추·칸, 작은 글, 흐린 글, 크기가 박힌 글이 없음", $"{seen}곳 · {string.Join(" / ", bad.Distinct().Take(12))}", bad.Count == 0);
    }
}
