using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>휠과 초점 — 스크롤하다가 값을 바꾸지 않는다.</summary>
public static class FocusChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await WheelAsync(c);
        if (c.Desktop) await DateWheelAsync(c);
        await HomeAsync(c, home);
    }

    /// <summary>닫힌 고르기 칸 위의 휠은 바깥을 스크롤하고, 펼친 목록 위의 휠은 목록을 스크롤한다.</summary>
    private static async Task WheelAsync(CheckContext c)
    {
        var nodes = Enumerable.Range(1, 40).Select(i => ($"{i}", $"pve{i}")).ToList();
        var form = FormDialog.ShowAsync(L.T("Action_Edit"),
        [
            new FormField { Key = "name", LabelKey = "Table_Name" }, // 스크롤해도 아래 칸이 화면에 남는다
            new FormField { Key = "node", LabelKey = "Wz_Node", Kind = FormFieldKind.Choice, Choices = nodes, Initial = "20" },
            new FormField { Key = "note", LabelKey = "Table_Comment", Kind = FormFieldKind.Multiline, Rows = 60 }
        ]);
        c.Pump(300);
        var box = Combo(c, "Wz_Node");
        var outer = box.FindAncestorOfType<ScrollViewer>()!;
        box.Focus();
        Wheel(c, box, -1);
        var (down, movedTo) = (box.SelectedItem, outer.Offset.Y);
        c.Shot("wheel-closed");
        Wheel(c, box, 1);
        c.Check("닫힌 고르기 칸 위의 휠", "값은 그대로, 바깥이 내려갔다 올라옴", $"{down} · {movedTo:0} → {box.SelectedItem} · {outer.Offset.Y:0}",
            down is "pve20" && box.SelectedItem is "pve20" && movedTo > 0 && outer.Offset.Y == 0);

        box.IsDropDownOpen = true;
        c.Pump(300);
        var item = box.GetRealizedContainers().OfType<Control>().First(IsWhole);
        var list = item.FindAncestorOfType<ScrollViewer>()!;
        var from = list.Offset.Y;
        Wheel(c, item, -1);
        c.Shot("wheel-open");
        c.Check("펼친 목록 위의 휠", "목록만 내려감", $"목록 {from:0} → {list.Offset.Y:0} · 바깥 {outer.Offset.Y:0} · {box.SelectedItem}",
            list.Offset.Y > from && outer.Offset.Y == 0 && box.SelectedItem is "pve20");
        box.IsDropDownOpen = false;
        c.Pump(200);
        AppServices.Dialogs.CloseSheet();
        await c.Wait(form);
    }

    /// <summary>작업 기록의 날짜 칸 — 휠로 조회 기간이 바뀌지 않는다.</summary>
    private static async Task DateWheelAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "GuestTab_Tasks");
        var period = Visible<ComboBox>(c).First(b => b.Items.Contains(L.T("Tables_PeriodPick")));
        period.SelectedItem = L.T("Tables_PeriodPick");
        c.Pump(500);
        var date = Visible<CalendarDatePicker>(c).First();
        date.SelectedDate = DateTime.Today;
        c.Pump(500);
        Wheel(c, date, 1);
        c.Shot("wheel-date");
        c.Check("날짜 칸 위의 휠", "날짜는 그대로", $"{date.SelectedDate:yyyy-MM-dd}", date.SelectedDate == DateTime.Today);
        date.SelectedDate = null;
        c.Pump(500);
    }

    private static void Wheel(CheckContext c, Control over, double lines)
    {
        var window = TopLevel.GetTopLevel(over)!; // 펼친 목록은 다른 창일 수 있다
        window.MouseWheel(over.TranslatePoint(new Point(over.Bounds.Width / 2, over.Bounds.Height / 2), window)!.Value, new Vector(0, lines));
        c.Pump(200);
    }
}
