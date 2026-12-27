using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Settings;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>자잘한 모양 — 단추의 크기와 간격, 넓은 휴대폰에서 본문의 자리.</summary>
public static partial class LookChecks
{
    private static async Task DetailsAsync(CheckContext c, Page? home)
    {
        if (c.Desktop)
        {
            await WrappedDangerAsync(c, home);
            return;
        }

        var small = new List<string>();
        Measure("main");
        await c.Wait(AppServices.Navigator.PushAsync(new GuestDetailViewModel(c.Session, Guest(c, 100))));
        c.Pump(800);
        Measure("guest");
        await HomeAsync(c, home);
        await c.Wait(AppServices.Navigator.PushAsync(new NodeDetailViewModel(c.Session, c.Cluster.Nodes.First(n => n.Node == "pve1"), c.Cluster.Guests)));
        c.Pump(800);
        Measure("node");
        await HomeAsync(c, home);
        c.Check("그림 단추의 크기", "44 이상", $"작은 것 {small.Count} [{string.Join(", ", small)}]", small.Count == 0);

        await OpenAsync(c, 100, "snapshots");
        c.Pump(500);
        c.Shot("button-row");
        var button = Box(c, Visible<Button>(c).First(b => LabelOf(b) == L.T("SnapshotDialog_08")));
        var below = Visible<TextBlock>(c).Select(t => Box(c, t)).Where(box => box.Top >= button.Bottom).Min(box => box.Top);
        c.Check("단추 줄과 설명 사이", "8 이상", $"{below - button.Bottom:0}", below - button.Bottom >= 8);
        await HomeAsync(c, home);

        var (width, height) = (c.Window.Width, c.Window.Height);
        await OpenNodeAsync(c, "pve1", "NodeTab_Time");
        c.WaitFor(() => Card() is not null);
        c.Shot("time");
        var narrow = Box(c, Card()!);
        (c.Window.Width, c.Window.Height) = (860, 412);
        c.Pump(500);
        c.Shot("time-wide");
        var wide = Box(c, Card()!);
        c.Check("시간 카드", "휴대폰 폭에 맞고, 눕히면 본문과 함께 가운데", $"{narrow.Left:0}~{narrow.Right:0} / {wide.Left:0}~{wide.Right:0}",
            narrow.Left == 12 && narrow.Right == width - 12 && wide.Left == 70 && wide.Right == 790);
        await HomeAsync(c, home);

        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), new AppSettingsPage(c.Session.Settings)));
        c.Pump(500);
        ClickAt(c, Visible<ListBoxItem>(c).First(tab => LabelOf(tab) == L.T("MainWindow_09")));
        c.Pump(500);
        c.Shot("console-settings-wide");
        var note = Box(c, TextBlocks(c).First(t => t.Text == L.T("ConsoleSettingsWindow_18")));
        var field = Box(c, Visible<ComboBox>(c).First());
        c.Check("콘솔 설정의 안내", "눕혀도 입력 칸과 같은 왼쪽 선", $"안내 {note.Left:0} · 칸 {field.Left:0}", note.Left == field.Left);
        (c.Window.Width, c.Window.Height) = (width, height);
        await HomeAsync(c, home);

        Border? Card() => Visible<Border>(c).FirstOrDefault(border => border.Classes.Contains("card"));

        void Measure(string name)
        {
            c.Shot("icons-" + name);
            small.AddRange(Visible<Button>(c).Where(b => b.Classes.Contains("icon") && Math.Min(b.Bounds.Width, b.Bounds.Height) < 44)
                .Select(b => $"{name} {ToolTip.GetTip(b) ?? LabelOf(b)} {b.Bounds.Width:0}x{b.Bounds.Height:0}"));
        }
    }

    /// <summary>창을 좁혀 [삭제]가 다음 줄로 내려가면 그 줄의 왼쪽 끝에서 시작한다.</summary>
    private static async Task WrappedDangerAsync(CheckContext c, Page? home)
    {
        var width = c.Window.Width;
        await OpenNodeAsync(c, "pve1", "NodeTab_Network");
        c.WaitFor(() => Danger() is not null);
        var gap = Box(c, Danger()!).Left - Row().Where(b => b != Danger()).Select(b => Box(c, b)).Where(box => box.Right <= Box(c, Danger()!).Left).Max(box => box.Right);
        var indents = new List<double>();
        for (var narrow = 1000; narrow >= 400; narrow -= 20)
        {
            c.Window.Width = narrow;
            c.Pump(100);
            var (danger, left) = (Box(c, Danger()!), Row().Min(b => Box(c, b).Left));
            if (!Row().Any(b => b != Danger() && Math.Abs(Box(c, b).Top - danger.Top) < 1 && Box(c, b).Left < danger.Left)) indents.Add(danger.Left - left);
            if (indents.Count == 1) c.Shot("danger-wrapped");
        }

        c.Window.Width = width;
        c.Check("꺾인 [삭제]", "한 줄이면 앞 단추와 20 떨어지고, 줄의 처음이면 들여쓰지 않음", $"간격 {gap:0} · 줄의 처음일 때 {string.Join(" ", indents.Select(x => $"{x:0}"))}",
            Math.Abs(gap - 20) < 1 && indents.Count > 0 && indents.All(x => Math.Abs(x) < 1));
        await HomeAsync(c, home);

        Button? Danger() => Row().FirstOrDefault(b => b.Classes.Contains("danger"));
        List<Button> Row() => Visible<Button>(c).Where(b => b.Parent is WrapPanel && b.FindAncestorOfType<ProxmoxClient.UI.Views.Shared.TableTab>() is not null).ToList();
    }

    /// <summary>로그인 화면의 로고 뒤 번짐은 칸이 아니라 화면 전체에 깔린다.</summary>
    private static void LoginGlow(CheckContext c)
    {
        c.Shot("login-glow");
        var glow = Visible<Control>(c).First(x => (x is Border border ? border.Background : (x as ContentPresenter)?.Background) is LinearGradientBrush);
        c.Check("로고 뒤의 번짐", "화면 전체 폭", $"{glow.Bounds.Width:0} / {c.Window.ClientSize.Width:0}", glow.Bounds.Width >= c.Window.ClientSize.Width);
    }

    /// <summary>스위치는 옆의 글과 세로 가운데가 맞는다.</summary>
    private static void SwitchInLine(CheckContext c)
    {
        var text = TextBlocks(c).First(t => t.Text == L.T("ProfileDialog_07"));
        text.BringIntoView();
        c.Pump(300);
        c.Shot("server-switch");
        var knob = Visible<ToggleSwitch>(c).First().GetVisualDescendants().OfType<Border>().First(x => x.Name == "SwitchKnobBounds");
        var off = Box(c, knob).Center.Y - Box(c, text).Center.Y;
        c.Check("스위치와 글", "세로 가운데가 맞음", $"차이 {off:0.#}", Math.Abs(off) <= 1);
    }
}
