using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>본문의 왼쪽 선 — 요약·표·글·방화벽 탭이 같은 자리에서 시작하고, 표는 머리글과 칸의 글자가 맞는다.</summary>
public static partial class LookChecks
{
    private static async Task MarginsAsync(CheckContext c, Page? home)
    {
        var side = c.Desktop ? 20 : 12;
        var tabs = new List<(string Name, double Left)>();
        var cells = Offsets(c); // 메인 화면의 표
        foreach (var (create, keys) in new (Func<NavWindow>, string[])[]
                 {
                     (() => GuestNavigator.Create(c.Session, Guest(c, 100)), ["GuestTab_Summary", "GuestTab_Hardware", "GuestTab_Monitor", "GuestTab_Tasks", "GuestTab_Backup", "GuestTab_Firewall"]),
                     (() => NodeNavigator.Create(c.Session, "pve1"), ["GuestTab_Summary", "NodeTab_Notes", "NodeTab_Time", "NodeTab_Network", "NodeTab_Hosts"])
                 })
        {
            await c.Wait(AppServices.Navigator.PushViewAsync("창", create()));
            c.Pump(600);
            var list = c.Nav.CurrentPage;
            foreach (var key in keys)
            {
                OpenTab(c, key);
                c.Pump(500);
                var from = c.Desktop ? Box(c, Visible<ListBox>(c).First(menu => menu.Classes.Contains("nav")).FindAncestorOfType<Border>()!).Right : 0;
                tabs.Add((L.T(key), Math.Round(Visible<Control>(c).Where(IsContent).Select(x => Box(c, x)).Where(box => box.Left >= from && box.Top > 50).Min(box => box.Left) - from)));
                cells.AddRange(Offsets(c));
                c.Shot($"margin-{key}");
                while (c.Nav.CurrentPage != list) await BackAsync(c);
            }

            await HomeAsync(c, home);
        }

        c.Check("본문의 왼쪽 선", $"모든 탭이 {side}", string.Join(" · ", tabs.Select(tab => $"{tab.Name} {tab.Left}")), tabs.All(tab => tab.Left == side));
        var off = cells.Where(cell => Math.Abs(cell.Off) > 0.5).Select(cell => $"{cell.Title} {cell.Off:0.#}").ToList();
        if (c.Desktop) c.Check("표 머리글과 칸의 왼쪽", "모두 0", $"{cells.Count}칸 · 어긋남 {off.Count} {string.Join(", ", off)}", cells.Count > 30 && off.Count == 0);

        // 하위 탭 줄의 칩은 여기서 보지 않는다(SubTabsView 가 정한다)
        static bool IsContent(Control x) =>
            (x is TextBox or ComboBox or Button or CheckBox or DataGrid or TextBlock { Text.Length: > 0 } || x.Classes.Contains("card") || x.Classes.Contains("FormPanel")) && x.FindAncestorOfType<RadioButton>(true) is null;
    }

    /// <summary>글과 짝인 단추는 창이 넓어도 글 바로 옆에 있다 — 태그 고치기, 안내 줄, 방화벽 사용, 작업 기록의 [더 보기].</summary>
    private static async Task NearTextAsync(CheckContext c, Page? home)
    {
        if (!c.Desktop) return;

        var (width, height) = (c.Window.Width, c.Window.Height);
        (c.Window.Width, c.Window.Height) = (1920, 1080);
        var gaps = new List<(string Name, double Gap)>();
        foreach (var (open, button) in new (Func<Task>, string)[]
                 {
                     (() => OpenAsync(c, 100, "summary"), "Guest2_TagsEdit"), (() => OpenAsync(c, 100, "hardware"), "Guest2_RebootNow"),
                     (() => OpenAsync(c, 100, "firewall"), "FirewallWindow_02"), (() => OpenNodeAsync(c, "pve1", "GuestTab_Tasks"), "Common_More")
                 })
        {
            await open();
            c.WaitFor(() => Find(button) is not null);
            c.Pump(400);
            c.Shot("near-" + button);
            var box = Box(c, Find(button)!);
            gaps.Add((L.T(button), box.Left - Visible<TextBlock>(c).Where(t => t.Text?.Length > 0).Select(t => Box(c, t))
                .Where(t => t.Right <= box.Left && t.Center.Y > box.Top && t.Center.Y < box.Bottom).Max(t => t.Right)));
            await HomeAsync(c, home);
        }

        (c.Window.Width, c.Window.Height) = (width, height);
        c.Check("글과 짝인 단추", $"1920 폭에서도 글과 {TextScale.Of(40)} 안쪽", string.Join(" · ", gaps.Select(g => $"{g.Name} {g.Gap:0}")), gaps.All(g => g.Gap <= TextScale.Of(40)));

        Button? Find(string key) => Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T(key) || ToolTip.GetTip(b) as string == L.T(key));
    }

    /// <summary>표 첫 줄의 칸마다 — 머리글 글자와 칸 내용의 왼쪽 차이. 사용률 칸은 막대가 없어도 글자를 막대 뒤에 맞추므로 뺀다.</summary>
    private static List<(string Title, double Off)> Offsets(CheckContext c)
    {
        c.WaitFor(() => Visible<DataGrid>(c).All(grid => grid.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.IsEffectivelyVisible))); // 표를 다 읽은 뒤에
        var offsets = new List<(string, double)>();
        foreach (var grid in Visible<DataGrid>(c))
        {
            var row = grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(x => x.IsEffectivelyVisible);
            if (row is null) continue;

            foreach (var (header, cell) in Shown<DataGridColumnHeader>(grid).Zip(Shown<DataGridCell>(row)))
            {
                var title = Shown<TextBlock>(header).FirstOrDefault(x => x.Text?.Length > 0);
                var value = Shown<Control>(cell).FirstOrDefault(x => x is TextBlock { Text.Length: > 0 } or CheckBox or Ellipse or Avalonia.Controls.Shapes.Path);
                if (title is not null && value is not null && !cell.GetVisualDescendants().OfType<ProgressBar>().Any()) offsets.Add((title.Text!, Box(c, value).Left - Box(c, title).Left));
            }
        }

        return offsets;

        IEnumerable<T> Shown<T>(Control owner) where T : Control =>
            owner.GetVisualDescendants().OfType<T>().Where(x => x.IsEffectivelyVisible && x.Bounds.Width > 0).OrderBy(x => Box(c, x).Left);
    }
}
