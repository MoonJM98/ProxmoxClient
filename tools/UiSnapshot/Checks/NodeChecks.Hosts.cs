using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>쓰던 글 지키기 — hosts 파일을 고치다 새로 고치거나 떠날 때, 긴 글을 적던 창을 뒤로 가기로 닫을 때.</summary>
public static partial class NodeChecks
{
    private static async Task HostsAsync(CheckContext c)
    {
        const string line = "192.168.10.12 pve2.example.local pve2";
        var home = c.Nav.CurrentPage;
        await OpenHostsAsync(c);
        c.Shot("hosts");
        var read = HostsEditor(c).Text;
        HostsEditor(c).Focus();
        c.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); // 되돌리기가 읽은 글까지 지우지 않는지
        c.Pump(200);
        Click(c, "Common_Refresh");
        c.Pump(300);
        c.Check("고치지 않은 hosts", "[저장]은 꺼 두고, 새로 고쳐도 묻지 않음", $"저장 {CanSave(c)} · 물음 {Asked()}",
            !CanSave(c) && Asked().Length == 0 && HostsEditor(c).Text == read && read!.StartsWith("127.0.0.1"));

        Append(c, line);
        c.Shot("hosts-edited");
        Click(c, "Common_Refresh");
        c.Pump(300);
        c.Shot("hosts-discard");
        var asked = Asked();
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        c.Check("고친 뒤 새로 고침", "버릴지 묻고, 취소하면 글이 남음", $"{asked} · 저장 {CanSave(c)}",
            asked == L.T("Nh_DiscardText") && HostsEditor(c).Text!.EndsWith(line) && CanSave(c));

        if (c.Desktop)
        {
            HostsEditor(c).Focus();
            c.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.None, null);
            c.Pump(300);
            asked = Asked();
            AppServices.Dialogs.HandleBack();
            c.Pump(300);
            c.Check("고친 뒤 F5", "[새로고침]과 같이 버릴지 묻고, 취소하면 글이 남음", $"{asked} · 저장 {CanSave(c)}",
                asked == L.T("Nh_DiscardText") && HostsEditor(c).Text!.EndsWith(line) && CanSave(c));

            // 다른 탭을 봐도 글은 남고, 거기서 떠나도 묻는다
            OpenTab(c, "NodeTab_Dns");
            c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "192.168.10.1"));
        }

        PressBack(c);
        asked = Asked();
        AppServices.Dialogs.HandleBack();
        c.Pump(500);
        if (c.Desktop) OpenTab(c, "NodeTab_Hosts");
        c.Check("고친 뒤 뒤로", "버릴지 묻고, 취소하면 글이 남음", asked,
            asked == L.T("Nh_DiscardText") && HostsEditor(c).Text!.EndsWith(line));

        PressBack(c);
        Confirm(c);
        c.WaitFor(() => c.Desktop ? c.Nav.CurrentPage == home : !Visible<TextEditTab>(c).Any());
        c.Pump(1000);
        if (c.Desktop) await OpenHostsAsync(c);
        else OpenTab(c, "NodeTab_Hosts"); // 휴대폰은 노드 목록이 남아 있다
        c.WaitFor(() => HostsEditor(c).Text?.Length > 0);
        c.Check("버린 뒤 다시 열기", "서버의 글", HostsEditor(c).Text!, HostsEditor(c).Text == read && !CanSave(c));

        Append(c, line);
        ClearRequests(c);
        Click(c, "Common_Save");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Pump(300);
        c.Shot("hosts-save");
        asked = Asked();
        Confirm(c);
        c.WaitFor(() => HasText(c, "TextEditTab_Saved"));
        c.Pump(300);
        c.Shot("hosts-saved");
        var sent = Requests(c).Single();
        c.Check("저장", "무엇을 저장하는지 묻고 고친 글과 digest 를 보냄", $"{asked} · {Text(sent)}",
            asked.Contains(L.T("Nh_SaveNamed", L.T("NodeTab_Hosts"))) && sent["data"] == read + line && sent["digest"].Length > 0);
        Click(c, "Common_Refresh");
        c.Pump(300);
        c.Check("저장한 뒤", "묻지 않음", $"저장 {CanSave(c)} · 물음 {Asked()}", !CanSave(c) && Asked().Length == 0);

        Append(c, "\n10.0.0.9 nas");
        c.Fake("text=127.0.0.1 localhost%0A", "hosts");
        Click(c, "Common_Save");
        Confirm(c);
        c.WaitFor(() => HasText(c, "Nh_TextOutdated"));
        c.Shot("hosts-outdated");
        c.Check("그사이 바뀐 hosts", "저장하지 않았다고 알리고 쓰던 글은 남음", HostsEditor(c).Text!,
            HostsEditor(c).Text!.EndsWith("nas") && CanSave(c));
        await HomeAsync(c, home);

        c.Fake("hosts_error=1");
        await OpenHostsAsync(c, wait: false);
        c.WaitFor(() => HasText(c, "Tables_Retry"));
        Append(c, "x");
        c.Shot("hosts-error");
        c.Check("읽지 못한 hosts", "빈 글로 덮어쓰지 못하게 잠금", $"글 '{HostsEditor(c).Text}' · 저장 {CanSave(c)}",
            string.IsNullOrEmpty(HostsEditor(c).Text) && !CanSave(c));
        c.Fake("hosts_error=0");
        Click(c, "Tables_Retry");
        c.WaitFor(() => HostsEditor(c).Text?.Length > 0);
        c.Check("다시 시도", "읽고 나면 고칠 수 있음", HostsEditor(c).Text!, !HostsEditor(c).IsReadOnly);
        await HomeAsync(c, home);

        await OpenNodeAsync(c, "pve1", "NodeTab_Certificates");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "pveproxy-ssl.pem"));
        TableAction(c, "NodeCert_Upload");
        c.WaitFor(() => FieldOrNull(c, "NodeCert_Chain") is not null);
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        c.Check("적은 글이 없는 창", "뒤로 가기로 바로 닫힘", Asked(), AppServices.Dialogs.Sheet is null && Asked().Length == 0);
        TableAction(c, "NodeCert_Upload");
        c.WaitFor(() => FieldOrNull(c, "NodeCert_Chain") is not null);
        Type(c, Field(c, "NodeCert_Chain"), "-----BEGIN CERTIFICATE-----");
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        c.Shot("draft-discard");
        asked = Asked();
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        c.Check("긴 글을 적던 창", "뒤로 가기는 버릴지 묻고, 취소하면 글이 남음", asked,
            asked == L.T("Nh_DiscardText") && Field(c, "NodeCert_Chain").Text == "-----BEGIN CERTIFICATE-----");
        Click(c, "Common_Cancel");
        c.Pump(300);
        c.Check("[취소]", "묻지 않고 닫음", Asked(), AppServices.Dialogs.Sheet is null && Asked().Length == 0);
    }

    private static async Task OpenHostsAsync(CheckContext c, bool wait = true)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Hosts");
        if (wait) c.WaitFor(() => HostsEditor(c).Text?.Length > 0);
        c.Pump(300);
    }

    private static TextBox HostsEditor(CheckContext c) =>
        Visible<TextEditTab>(c).Single().GetVisualDescendants().OfType<TextBox>().Single();

    private static bool CanSave(CheckContext c) => Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T("Common_Save")).IsEnabled;

    private static string Asked() => AppServices.Dialogs.Current?.Message ?? string.Empty;

    private static void Append(CheckContext c, string text)
    {
        var editor = HostsEditor(c);
        editor.Focus();
        editor.CaretIndex = editor.Text?.Length ?? 0;
        c.Window.KeyTextInput(text);
        c.Pump(200);
    }

    /// <summary>제목 줄의 ←.</summary>
    private static void PressBack(CheckContext c)
    {
        c.Pump(500);
        ClickAt(c, c.Window.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PART_BackButton" && b.IsEffectivelyVisible));
        c.Pump(500);
    }
}
