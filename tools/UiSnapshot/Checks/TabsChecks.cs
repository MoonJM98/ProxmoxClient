using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>밑줄 하위 탭 — 실제 누르기·끌기로.</summary>
public static class TabsChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await SubTabsAsync(c);
        await HomeAsync(c, home);
    }

    /// <summary>모든 하위 탭이 같은 밑줄 모양이고 왼쪽 선이 같다. 손가락 화면은 48 높이의 한 줄을 옆으로 민다.</summary>
    private static async Task SubTabsAsync(CheckContext c)
    {
        var lefts = new List<double>();
        await OpenAsync(c, 100, "hardware");
        c.WaitFor(() => SubTabs(c).Any());
        c.Shot("tabs-hardware");
        lefts.Add(LeftOf(c));
        CtrlClick(c, SubTabs(c).First());
        c.Check("고른 탭을 Ctrl 과 함께 누름", "풀리지 않고 그대로", Selected(c), SubTabs(c).First().IsSelected);
        await BackAsync(c);

        await OpenAsync(c, 100, "firewall");
        c.WaitFor(() => SubTabs(c).Any());
        c.Shot("tabs-firewall");
        lefts.Add(LeftOf(c));
        c.WaitFor(() => Visible<CheckBox>(c).Any());
        var content = Visible<CheckBox>(c).First().TranslatePoint(default, c.Window)!.Value.X;
        c.Check("탭 아래 내용의 왼쪽 선", "탭과 같음", $"{lefts[^1]} · {content}", content == lefts[^1]);
        ClickAt(c, SubTab(c, "GuestTab_Options"));
        c.Pump(500);
        c.Shot("tabs-firewall-options");
        var picked = SubTab(c, "GuestTab_Options");
        var others = SubTabs(c).Where(tab => tab != picked).ToList();
        c.Check("하위 탭의 모양", "고른 것만 파란 밑줄 · 굵은 글자, 칩은 없음", $"{Selected(c)} · 밑줄 {picked.BorderBrush} {picked.BorderThickness} · {picked.FontWeight}",
            Selected(c) == L.T("GuestTab_Options") && ReferenceEquals(picked.BorderBrush, Resource("BrushAccent")) && picked.FontWeight == FontWeight.SemiBold
            && others.All(tab => tab.BorderBrush is ISolidColorBrush { Color.A: 0 } && tab.FontWeight == FontWeight.Normal)
            && !Visible<RadioButton>(c).Any(chip => SubTabs(c).Any(tab => LabelOf(tab) == LabelOf(chip))));

        if (!PlatformInfo.IsTouch)
        {
            picked.Focus();
            c.Window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
            c.Pump(500);
            c.Check("탭에서 ←", "왼쪽 탭으로", Selected(c), Selected(c) == LabelOf(SubTabs(c).ElementAt(SubTabs(c).ToList().IndexOf(picked) - 1)));
        }

        await BackAsync(c);
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        c.WaitFor(() => SubTabs(c).Any());
        c.Pump(500);
        c.Shot("tabs-ceph");
        lefts.Add(LeftOf(c));
        c.Check("화면마다 탭의 왼쪽 선", "모두 같음", string.Join(" · ", lefts), lefts.Distinct().Count() == 1);
        if (PlatformInfo.IsTouch) SwipeTabs(c);
    }

    /// <summary>넘치는 탭 — 반쯤 가린 탭을 누르면 다 보이게 밀리고, 손가락으로 밀면 마지막 탭까지 닿는다.</summary>
    private static void SwipeTabs(CheckContext c)
    {
        var heights = SubTabs(c).Select(tab => tab.Bounds.Height).Distinct().ToList();
        c.Check("손가락 화면의 탭 높이", "48 이상", string.Join(" · ", heights), heights.All(height => height >= 48));
        if (c.Desktop) return;

        var cut = SubTabs(c).First(tab => !Shown(c, tab));
        var edge = cut.TranslatePoint(new Point(8, 24), c.Window)!.Value;
        var finger = c.Window.TouchBegin(edge, RawInputModifiers.None);
        c.Window.TouchEnd(finger, edge, RawInputModifiers.None);
        c.Pump(500);
        c.Shot("tabs-ceph-cut");
        c.Check("화면 끝에 걸친 탭을 누름", "열리고 다 보이게 밀림", $"{LabelOf(cut)} · 고름 {cut.IsSelected} · 보임 {Shown(c, cut)}", cut.IsSelected && Shown(c, cut));

        var last = SubTabs(c).Last(tab => tab.Parent == cut.Parent); // CephFS 안에도 하위 탭이 있다
        var width = c.Window.ClientSize.Width;
        for (var i = 0; i < 5 && !Shown(c, last); i++) Drag(c, new Point(width - 30, edge.Y), new Point(80, edge.Y));
        c.Check("탭 줄을 옆으로 밂", "마지막 탭이 보이고 고른 탭은 그대로", $"{LabelOf(last)} {Shown(c, last)} · {Selected(c)}", Shown(c, last) && cut.IsSelected);
        Tap(c, last);
        c.Check("마지막 탭을 누름", "그 탭이 열림", Selected(c), last.IsSelected);
    }

    // ------------------------------------------------------------ 도우미

    private static IBrush? Resource(string key) => Application.Current!.FindResource(key) as IBrush;

    private static string Selected(CheckContext c) => LabelOf(SubTabs(c).First(tab => tab.IsSelected));

    private static double LeftOf(CheckContext c) => Math.Round(SubTabs(c).First().TranslatePoint(default, c.Window)!.Value.X, 1);

    /// <summary>옆으로 밀린 줄에서 다 보이는가.</summary>
    private static bool Shown(CheckContext c, Control control)
    {
        var left = control.TranslatePoint(default, c.Window)!.Value.X;
        return left >= 0 && left + control.Bounds.Width <= c.Window.ClientSize.Width;
    }

    private static void CtrlClick(CheckContext c, Control target)
    {
        var at = CenterOf(c, target);
        c.Window.MouseDown(at, MouseButton.Left, RawInputModifiers.Control);
        c.Window.MouseUp(at, MouseButton.Left, RawInputModifiers.Control);
        c.Pump(300);
    }

    private static void Drag(CheckContext c, Point from, Point to)
    {
        var finger = c.Window.TouchBegin(from, RawInputModifiers.None);
        for (var step = 1; step <= 10; step++)
        {
            c.Window.TouchMove(finger, from + (to - from) * (step / 10.0), RawInputModifiers.None);
            c.Pump(30);
        }

        c.Window.TouchEnd(finger, to, RawInputModifiers.None);
        TablesChecks.RunTimers(c, 600);
    }
}
