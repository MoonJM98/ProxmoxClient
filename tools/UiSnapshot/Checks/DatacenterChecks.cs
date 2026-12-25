using System.Globalization;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Datacenter;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>데이터센터 창 — HA·백업 작업·알림·매핑·풀·옵션. <c>CHECK_ONLY=ha,backup</c> 처럼 몇 묶음만 볼 수 있다.</summary>
public static partial class DatacenterChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("CHECK_ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        (string, Func<CheckContext, Task>)[] groups = [("ha", HaAsync), ("backup", BackupAsync), ("notify", NotifyAsync),
            ("mapping", MappingAsync), ("options", OptionsAsync), ("pool", PoolAsync), ("digest", DigestAsync), ("cpu", CpuModelAsync), ("metrics", MetricsAsync),
            ("bulk", BulkAsync), ("summary", SummaryAsync), ("log", LogAsync)];
        foreach (var (name, check) in groups)
        {
            if (only?.Contains(name) == false) continue;
            await check(c);
            await HomeAsync(c, home);
        }
    }

    private static bool IsKorean => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ko";

    /// <summary>서버가 그 버전인 것처럼 — 앱은 접속할 때 읽은 버전을 쓰므로 다시 읽는다.</summary>
    private static async Task UseVersionAsync(CheckContext c, string version)
    {
        c.Fake("pve_version=" + version);
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    /// <summary>표 아래의 결과 글.</summary>
    private static string Status(CheckContext c) =>
        TextBlocks(c).FirstOrDefault(t => t.Classes.Contains("DialogStatus"))?.Text ?? "";

    /// <summary>그 글자가 든 표 줄(휴대폰은 카드)의 모든 글.</summary>
    private static List<string> RowText(CheckContext c, string text)
    {
        var cell = TextBlocks(c).First(t => t.Text == text);
        Control row = cell.FindAncestorOfType<DataGridRow>() as Control ?? cell.FindAncestorOfType<ListBoxItem>()!;
        return [.. row.GetVisualDescendants().OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!)];
    }

    /// <summary>글 보기 화면·확인 창까지 지금 보이는 모든 글.</summary>
    private static string Texts(CheckContext c) => string.Join("\n", TextBlocks(c).Select(t => t.Text)
        .Concat(Visible<TextBox>(c).Select(t => t.Text)).Where(t => !string.IsNullOrEmpty(t)));

    /// <summary>받은 쓰기 요청을 한 줄로("PUT /경로 이름=값").</summary>
    private static string Sent(CheckContext c) => string.Join(" + ", Requests(c).Select(Text));

    /// <summary>표의 작업 단추 — 자리가 모자라면 [더 보기]의 메뉴에 있다.</summary>
    private static void ClickTool(CheckContext c, string labelKey)
    {
        var label = L.T(labelKey);
        var button = Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == label || ToolTip.GetTip(b) as string == label);
        if (button is not null) ClickAt(c, button); // 왼쪽 메뉴에도 같은 이름이 있을 수 있다
        else ClickMenu(c, "GuestLife_MoreMenu", labelKey);
    }

    /// <summary>떠 있는 확인 창의 글 — 없으면 빈 글.</summary>
    private static string Asked(CheckContext c)
    {
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        return AppServices.Dialogs.Current!.Message;
    }

    private static void Refuse(CheckContext c)
    {
        AppServices.Dialogs.Current!.CancelCommand.Execute(null);
        c.Pump(300);
    }

    /// <summary>[고급]을 켠다 — 앱이 기억하므로 이미 켜져 있을 수 있다.</summary>
    private static void ShowAdvanced(CheckContext c)
    {
        if (CheckBoxOf(c, "FormDialog_Advanced").IsChecked != true) Click(c, "FormDialog_Advanced");
    }

    private static bool HasCheck(CheckContext c, string labelKey) => Visible<CheckBox>(c).Any(b => b.Content as string == L.T(labelKey));

    private static string Problems(CheckContext c) =>
        string.Join(" / ", Visible<ClusterSummaryView>(c).Select(v => (ClusterSummaryViewModel)v.DataContext!)
            .SelectMany(m => m.Problems).Select(p => p.Text));
}
