using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Guest;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class LookChecks
{
    /// <summary>데이터센터 옵션 — 읽을 수 있는 값과, 태그마다 한 줄인 색 편집.</summary>
    private static async Task DatacenterOptionsAsync(CheckContext c, Page? home)
    {
        await OpenDatacenterAsync(c, "GuestTab_Options");
        c.WaitFor(() => HasText(c, "DcOptions_Keyboard"));
        c.Pump(300);
        c.Shot("options-table");
        var wanted = new Dictionary<string, string>
        {
            ["DcOptions_Migration"] = $"{L.T("Lk_Encrypted")} · 10.10.0.0/24",
            ["DcOptions_Ha"] = L.T("Lk_HaMigrate"),
            ["DcOpt_Crs"] = $"{L.T("Lk_CrsBasic")} · {L.T("DcOpt_CrsRebalance")}",
            ["DcOptions_NextId"] = "100 ~ 100000",
            ["DcOptions_Bwlimit"] = $"{L.T("DcOpt_Bw_migration")} 97.66 MiB/s · {L.T("DcOpt_Bw_clone")} 50 MiB/s",
            ["DcOpt_UserTagAccess"] = $"{L.T("DcOpt_AllowList")} · ops, dev",
            ["DcOptions_TagStyle"] = $"{L.T("DcOpt_TagColors")}: prod, dev"
        };
        var shown = wanted.ToDictionary(row => row.Key, row => OptionValue(c, row.Key));
        c.Check("데이터센터 옵션의 값", "서버의 key=value 가 아니라 읽을 수 있는 글로", string.Join(" / ", shown.Values),
            wanted.All(row => shown[row.Key] == row.Value) && OptionValue(c, "DcOptions_Keyboard").EndsWith(" · en-us"));

        OptionValue(c, "DcOptions_TagStyle");
        SelectRow(c, L.T("DcOptions_TagStyle")); // 휴대폰은 누르면 바로 열린다
        if (c.Desktop) ClickTool(c, "Action_Edit");
        c.WaitFor(() => TagRows(c).Count == 2);
        c.Pump(300);
        c.Shot("tag-colors");
        var before = string.Join(" ", TagRows(c).Select(row => $"{NameBox(row).Text}:{Chip(row)}"));

        // dev 의 색을 바꾼다 — 틀린 색은 칸 아래에서 알린다
        ClickAt(c, PickButton(TagRows(c)[1]));
        c.Pump(200);
        c.Shot("tag-colors-pick");
        Type(c, ColorBox(c, "Lk_TagBack"), "12");
        Click(c, "Common_Ok");
        var badColor = SheetError(c);
        Type(c, ColorBox(c, "Lk_TagBack"), "#1a2b3c");
        c.Pump(200);
        var dev = Chip(TagRows(c)[1]);
        ClickAt(c, PickButton(TagRows(c)[1]));

        // 이름 없이 저장하려 하면 알린다. 이름을 적고 권하는 색을 고른다
        Click(c, "Lk_TagColorAdd");
        Click(c, "Common_Ok");
        var noName = SheetError(c);
        c.Shot("tag-colors-noname");
        Type(c, NameBox(TagRows(c)[2]), "web");
        ClickAt(c, PickButton(TagRows(c)[2]));
        c.Pump(200);
        ClickAt(c, Visible<Button>(c).First(b => AutomationProperties.GetName(b) == "9C6BDE"));
        c.Pump(200);

        ClickAt(c, TagButton(TagRows(c)[0], "Common_Delete"));
        c.Shot("tag-colors-edited");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Shot("tag-colors-confirm");
        var asked = AppServices.Dialogs.Current?.Message ?? "";
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Sheet is null);
        var sent = Requests(c, clear: true).Single();
        c.WaitFor(() => OptionValue(c, "DcOptions_TagStyle").EndsWith(": dev, web"));
        c.Shot("tag-colors-saved");
        c.Check("태그 색 — 태그마다 한 줄", "이름·색·미리 보기가 보이고, 틀린 색과 빈 이름은 알린다", $"{before} | {badColor} | {noName} | dev {dev}",
            before == "prod:prod #ff6a1b9a dev:dev #ffffeb3b" && badColor == L.T("Lk_TagBadColor", "dev") && noName == L.T("Lk_TagNoName") && dev == "dev #ff1a2b3c");
        c.Check("태그 색 — 저장", "서버의 형식 그대로 보내고, 확인 창에는 달라진 태그만", $"{asked.Split('\n')[^1]} | {Text(sent)}",
            sent.GetValueOrDefault("tag-style") == "color-map=dev:1A2B3C;web:9C6BDE" && asked.Contains("dev #FFEB3B → #1A2B3C, web #9C6BDE") &&
            GuestTags.Colors["web"].Back == "9C6BDE");
        await HomeAsync(c, home);
    }

    /// <summary>옵션 표에서 그 이름의 줄에 보이는 값 — 휴대폰은 화면 밖의 줄을 만들지 않아 걸러서 찾는다.</summary>
    private static string OptionValue(CheckContext c, string nameKey)
    {
        var name = L.T(nameKey);
        var filter = Visible<TextBox>(c).FirstOrDefault(t => t.PlaceholderText == L.T("TableTab_Filter"));
        if (filter is not null && filter.Text != name) filter.Text = name;
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == name));
        c.Pump(300);
        var cell = TextBlocks(c).First(t => t.Text == name);
        Control row = cell.FindAncestorOfType<DataGridRow>() as Control ?? cell.FindAncestorOfType<ListBoxItem>()!;
        return row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).First(t => !string.IsNullOrEmpty(t) && t != name)!;
    }

    private static List<Control> TagRows(CheckContext c) =>
        Visible<Button>(c).Where(b => ToolTip.GetTip(b) as string == L.T("Lk_TagPickColor")).Select(b => (Control)b.Parent!).ToList();

    private static TextBox NameBox(Control row) => row.GetVisualDescendants().OfType<AutoCompleteBox>().Single().GetVisualDescendants().OfType<TextBox>().Single();

    private static Button TagButton(Control row, string key) => row.GetVisualDescendants().OfType<Button>().First(b => ToolTip.GetTip(b) as string == L.T(key));

    private static Button PickButton(Control row) => TagButton(row, "Lk_TagPickColor");

    private static TextBox ColorBox(CheckContext c, string nameKey) => Visible<TextBox>(c).First(t => AutomationProperties.GetName(t) == L.T(nameKey));

    /// <summary>미리 보기의 글과 배경색.</summary>
    private static string Chip(Control row) => row.GetVisualDescendants().OfType<Border>()
        .Where(border => border.Child is TextBlock text && Math.Abs(text.FontSize - TextScale.Of(11)) < 0.1).Select(border => $"{((TextBlock)border.Child!).Text} {border.Background}").FirstOrDefault() ?? "없음";
}
