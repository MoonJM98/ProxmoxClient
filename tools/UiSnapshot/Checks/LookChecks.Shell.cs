using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Guest;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Storage;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class LookChecks
{
    /// <summary>관리 창의 메뉴 — 한 창에 같은 그림이 둘 없고, 같은 메뉴는 어느 창에서나 같은 그림이다.</summary>
    private static async Task IconsAsync(CheckContext c, Page? home)
    {
        var icons = new Dictionary<string, HashSet<string>>(); // 메뉴 이름 → 그림
        var wrong = new List<string>();
        foreach (var (name, window) in new[]
                 {
                     ("datacenter", DatacenterNavigator.Create(c.Session)), ("node", NodeNavigator.Create(c.Session, "pve1")),
                     ("storage", StorageNavigator.Create(c.Session, c.Cluster.Storages.First(s => s.Storage == "local"))),
                     ("vm", GuestNavigator.Create(c.Session, Guest(c, 101))), ("ct", GuestNavigator.Create(c.Session, Guest(c, 200)))
                 })
        {
            await c.Wait(AppServices.Navigator.PushViewAsync(window.Title, window));
            c.Pump(600);
            c.Shot("icons-" + name);
            var tabs = Visible<ListBox>(c).First(list => list.Classes.Contains("nav")).Items.OfType<ListBoxItem>().Select(item => item.Tag).OfType<NavTab>().ToList();
            wrong.AddRange(tabs.GroupBy(tab => tab.IconKey).Where(group => group.Count() > 1)
                .Select(group => $"{name}: {string.Join("·", group.Select(tab => L.T(tab.LabelKey)))} 같은 그림"));
            foreach (var tab in tabs) (icons.TryGetValue(tab.LabelKey, out var known) ? known : icons[tab.LabelKey] = []).Add(tab.IconKey);
            await HomeAsync(c, home);
        }

        wrong.AddRange(icons.Where(pair => pair.Value.Count > 1).Select(pair => $"{L.T(pair.Key)}: {string.Join("·", pair.Value)}"));
        c.Check("메뉴의 그림", "한 창에 같은 그림이 둘 없고, 같은 메뉴는 어느 창에서나 같은 그림", wrong.Count == 0 ? $"메뉴 {icons.Count}개" : string.Join(", ", wrong),
            wrong.Count == 0 && icons.Count > 40);
    }

    /// <summary>PC 관리 창 — 대상의 이름은 위 제목에만 있고, 다른 대상으로 옮기면 제목이 바뀐다.</summary>
    private static async Task TitlesAsync(CheckContext c, Page? home)
    {
        if (!c.Desktop) return;

        var seen = new List<string>();
        await OpenDatacenterAsync(c, "DcTab_Storage");
        Read("title-datacenter", L.T("DcWindow_Title"));
        await OpenNodeAsync(c, "pve1", "NodeTab_Dns");
        Read("title-node", "pve1");
        c.Window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.None, null);
        c.Pump(600);
        Read("title-node-next", "pve2");
        await OpenStorageAsync(c, "local", "StorageContent_Iso");
        Read("title-storage", "local");
        await OpenAsync(c, 101, "hardware");
        Read("title-guest", "db-01");
        Click(c, "Lk_OtherGuest");
        c.Pump(300);
        c.Shot("title-guest-pick");
        c.Window.KeyTextInput("web-01");
        c.Pump(300);
        c.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
        c.Pump(600);
        Read("title-guest-next", "web-01");
        await HomeAsync(c, home);
        c.Check("관리 창의 이름", "제목과 왼쪽을 통틀어 한 번, 옮기면 그 이름으로", string.Join(" · ", seen), seen.All(times => times.EndsWith(" 1번")));

        void Read(string shot, string name)
        {
            c.Pump(400);
            c.Shot(shot);
            var times = c.Window.GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsEffectivelyVisible && t.Text?.Contains(name) == true &&
                t.TranslatePoint(default, c.Window) is { } at && (at.X < 230 || at.Y < 50));
            seen.Add($"{c.Nav.CurrentPage?.Header} {times}번");
        }
    }

    /// <summary>여러 화면의 글과 도움 글에서 같은 것을 다른 말로 부르지 않는지 본다(문구 전체는 단위 검사가 본다).</summary>
    private static async Task WordsAsync(CheckContext c, Page? home)
    {
        var seen = new HashSet<string>();
        Read();
        foreach (var tab in new[] { "DcTab_Storage", "DcTab_Sdn", "DcTab_Users" })
        {
            await OpenDatacenterAsync(c, tab);
            c.Pump(600);
            Read();
            c.Shot("words-" + tab.Split('_')[1].ToLowerInvariant());
            await HomeAsync(c, home);
        }

        var avoid = new[] { "스토리지", "새로 고침", "가상 네트워크", "자원", "암호 변경" }.Where(word => seen.Any(text => text.Contains(word))).ToList();
        c.Check("같은 것은 같은 말로", "저장소·VNet·비밀번호, 다른 이름은 없음", $"글 {seen.Count}개 · 다른 이름 {avoid.Count}개 {string.Join(",", avoid)}",
            avoid.Count == 0 && seen.Contains(L.T("Cluster_TabStorage")) && seen.Contains(L.T("DcSdn_Vnets")) && L.T("Cluster_TabStorage") == L.T("DcTab_Storage"));

        void Read() => seen.UnionWith(TextBlocks(c).Select(t => t.Text).Concat(Visible<Control>(c).Select(control => ToolTip.GetTip(control) as string))
            .Concat(Visible<ContentControl>(c).Select(LabelOf)).OfType<string>());
    }
}
