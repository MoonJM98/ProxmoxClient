using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>입력 창 — 서버가 거절하거나 변경 확인에서 취소해도 적은 값이 남고, 무엇이 바뀌는지 보고 확인한다.</summary>
public static class FormChecks
{
    private const string Secret = "S3cret-pass";

    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "alice@pve"));
        Refused(c);
        Edited(c);
        await HomeAsync(c, home);
        await OutdatedAsync(c);
        await HomeAsync(c, home);
        await FieldsAsync(c);
        await GuestsAsync(c);
    }

    /// <summary>새로 만들기 — 취소·거절·고쳐서 다시.</summary>
    private static void Refused(CheckContext c)
    {
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Type(c, Field(c, "DcUsers_UserName"), "carol");
        Type(c, Field(c, "DcUsers_InitialPassword"), Secret);
        Type(c, Field(c, "DcUsers_ConfirmPassword"), Secret);
        Type(c, Field(c, "Table_Email"), "carol@bad");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("form-confirm");
        var asked = Dialogs.Current!;
        c.Check("변경 확인", "적은 값을 보이고 비밀번호와 요청 주소는 감춤", asked.Message.Replace("\n", " / "),
            asked.Message.Contains($"{L.T("DcUsers_UserName")}: carol") && asked.Message.Contains("carol@bad")
            && !asked.Message.Contains(Secret) && !asked.Message.Contains("/access/users") && !DialogTexts(c).Contains("POST /access/users"));
        c.Window.GetVisualDescendants().OfType<ToggleButton>().First(b => b.Name == "DetailsButton").IsChecked = true;
        c.Pump(200);
        c.Shot("form-confirm-details");
        c.Check("변경 확인 [자세히]", "요청 주소가 보임", asked.Details ?? "-", DialogTexts(c).Contains("POST /access/users"));

        asked.CancelCommand.Execute(null);
        c.Pump(300);
        c.Check("변경 확인에서 취소", "보내지 않고 적은 값이 남음", $"요청 {Requests(c).Count}개, 이름 {FieldOrNull(c, "DcUsers_UserName")?.Text}",
            Requests(c).Count == 0 && FieldOrNull(c, "DcUsers_UserName")?.Text == "carol" && Field(c, "DcUsers_InitialPassword").Text == Secret);

        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetErrors(c).Count > 1);
        c.Shot("form-refused");
        c.Check("서버가 거절", "창이 남고 그 칸 아래에 까닭", string.Join(" / ", SheetErrors(c)),
            SheetErrors(c).Any(p => p.Contains("valid email address")) && SheetErrors(c).Contains(L.T("FormDialog_FixFields"))
            && Field(c, "DcUsers_UserName").Text == "carol");

        c.Fake("form_delay_ms=900");
        Type(c, Field(c, "Table_Email"), "carol@example.com");
        c.Check("고쳐 적으면", "그 칸의 붉은 글이 사라짐", string.Join(" / ", SheetErrors(c)), !SheetErrors(c).Any(p => p.Contains("valid email")));
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Visible<ProgressBar>(c).Any());
        c.Shot("form-sending");
        Dialogs.HandleBack(); // 보내는 중에는 닫히지 않는다
        c.Pump(100);
        var kept = Dialogs.Sheet is not null && !Visible<Button>(c).First(b => b.Content as string == L.T("Common_Ok")).IsEffectivelyEnabled;
        c.WaitFor(() => Dialogs.Sheet is null);
        c.Fake("form_delay_ms=0");
        c.Check("다시 보내기", "보내는 동안 잠겨 있다가 받아들이면 닫힘", $"보내는 중 잠김 {kept} · {Text(Requests(c).Single())}",
            kept && Requests(c).Single() is { } sent && sent["userid"] == "carol@pve" && sent["email"] == "carol@example.com");
        c.Pump(500);
    }

    /// <summary>고치기 — 바뀐 칸만 전 → 후로.</summary>
    private static void Edited(CheckContext c)
    {
        SelectRow(c, "alice@pve");
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        Type(c, Field(c, "Table_Comment"), "담당 변경");
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Pump(200);
        c.Shot("form-changes");
        var message = Dialogs.Current!.Message;
        c.Check("고친 칸", "바뀐 칸만 보임", message.Replace("\n", " / "),
            message.EndsWith($"\n\n{L.T("Table_Comment")}: 운영 담당 → 담당 변경"));
        Dialogs.Current.CancelCommand.Execute(null);
        c.Pump(200);
        Dialogs.HandleBack();
        c.Pump(300);
    }

    /// <summary>창을 연 사이 다른 곳에서 바뀐 설정 — 덮어쓰지 않고 알리며, 닫으면 목록을 다시 읽는다.</summary>
    private static async Task OutdatedAsync(CheckContext c)
    {
        await OpenAsync(c, 100, "firewall");
        c.WaitFor(() => Visible<Control>(c).Any(x => x is DataGridRow or ListBoxItem { DataContext: TableRow }));
        ClickAt(c, Visible<Control>(c).First(x => x is DataGridRow or ListBoxItem { DataContext: TableRow }));
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        c.Fake("value=changed", "fw-digest");
        Type(c, Field(c, "Table_Comment"), "고친 설명");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetErrors(c).Count > 0);
        c.Shot("form-outdated");
        c.Check("그사이 바뀐 설정", "저장하지 않았다고 알리고 적은 값이 남음", string.Join(" / ", SheetErrors(c)),
            SheetErrors(c).Contains(L.T("FormDialog_Outdated")) && Field(c, "Table_Comment").Text == "고친 설명");
        Click(c, "Common_Cancel");
        c.WaitFor(() => HasText(c, "Digest_Changed"));
        c.Check("그대로 닫기", "목록을 다시 읽었다고 알림", HasText(c, "Digest_Changed") ? L.T("Digest_Changed") : "-", HasText(c, "Digest_Changed"));
        c.Fake("value=fwdigest1", "fw-digest");
    }

    /// <summary>칸의 규칙 — 고르지 않은 필수 칸, 목록에 없는 지금 값, 다른 칸에 따라 보이는 칸, 숫자 범위.</summary>
    private static async Task FieldsAsync(CheckContext c)
    {
        var form = FormDialog.ShowAsync("칸", new List<FormField>
        {
            new() { Key = "mode", LabelKey = "Table_Mode", Kind = FormFieldKind.Choice, Choices = [("dhcp", "DHCP"), ("static", "Static")], Initial = "dhcp" },
            new() { Key = "address", LabelKey = "Table_Address", Required = true, VisibleWhen = v => v["mode"] == "static" },
            new() { Key = "storage", LabelKey = "Table_Storage", Kind = FormFieldKind.Choice, Choices = [("local", "local")], Initial = "old-nas" },
            new() { Key = "node", LabelKey = "Table_Node", Kind = FormFieldKind.Choice, Choices = [("pve1", "pve1"), ("pve2", "pve2")], Required = true },
            new() { Key = "count", LabelKey = "NodePower_MaxWorkers", Initial = "3", Number = new NumberRange(1, 10) }
        });
        c.Pump(300);
        c.Shot("form-fields");
        c.Check("목록에 없는 지금 값", "그대로 골라 두고 알림", $"{Combo(c, "Table_Storage").SelectedItem}",
            Combo(c, "Table_Storage").SelectedItem as string == L.T("FormDialog_NotInList", "old-nas"));
        c.Check("필수 고르기", "첫 항목을 대신 고르지 않음", $"{Combo(c, "Table_Node").SelectedItem ?? "없음"}", Combo(c, "Table_Node").SelectedItem is null);
        c.Check("필요 없는 칸", "보이지 않음", FieldOrNull(c, "Table_Address") is null ? "숨김" : "보임", FieldOrNull(c, "Table_Address") is null);

        Combo(c, "Table_Mode").SelectedIndex = 1;
        c.Pump(200);
        Type(c, Field(c, "NodePower_MaxWorkers"), "4a2");
        Click(c, "Common_Ok");
        c.Shot("form-problems");
        c.Check("확인하면", "빈 칸과 범위를 벗어난 수를 모두 알림", string.Join(" / ", SheetErrors(c)),
            SheetErrors(c).SequenceEqual([L.T("FormDialog_Required", L.T("Table_Address")), L.T("FormDialog_RequiredPick", L.T("Table_Node")),
                L.T("FormDialog_NumberRange", 1, 10)]) && Field(c, "NodePower_MaxWorkers").Text == "42");

        var count = Field(c, "NodePower_MaxWorkers");
        Type(c, count, "9");
        for (var i = 0; i < 3; i++) Key(c, PhysicalKey.ArrowUp);
        c.Check("위 화살표", "끝에서 멈춤", $"{count.Text}", count.Text == "10");
        Type(c, Field(c, "Table_Address"), "10.0.0.5");
        Combo(c, "Table_Node").SelectedIndex = 1;
        Combo(c, "Table_Mode").SelectedIndex = 0;
        c.Pump(200);
        Click(c, "Common_Ok");
        await c.Wait(form);
        c.Check("돌려준 값", "숨은 칸은 비어 있음", string.Join(" ", (form.Result ?? new Dictionary<string, string>()).Select(p => $"{p.Key}={p.Value}")),
            form.Result is { } v && v["address"] == "" && v["storage"] == "old-nas" && v["node"] == "pve2" && v["count"] == "10");
    }

    /// <summary>게스트 여럿 고르기 — 찾기·상태 거르기를 바꿔도 고른 것이 남고, 찾는 칸의 Enter 는 보내지 않는다.</summary>
    private static async Task GuestsAsync(CheckContext c)
    {
        var guests = c.Cluster.Guests.OrderBy(g => g.VmId).ToList();
        var form = FormDialog.ShowAsync("게스트", new List<FormField>
        {
            new()
            {
                Key = "vms", LabelKey = "NodePower_Guests", Kind = FormFieldKind.MultiChoice, Required = true, Guests = guests,
                Choices = guests.Select(g => ($"{g.VmId}", $"{g.VmId}  {g.Name}")).ToList()
            }
        });
        c.Pump(300);
        var picker = Visible<CheckPicker>(c).Single();
        var search = picker.GetVisualDescendants().OfType<TextBox>().First();
        Type(c, search, "dns");
        Key(c, PhysicalKey.Enter);
        var open = Dialogs.Sheet is not null;
        Click(c, "Picker_All");
        c.Shot("form-guests-search");
        c.Check("찾아서 고르기", "보이는 것만 고르고 Enter 로 보내지 않음", $"열림 {open} · {picker.Value}", open && picker.Value == "200");

        search.Clear();
        Click(c, "Cluster_FilterRunning");
        Click(c, "Picker_All");
        c.Shot("form-guests");
        var running = string.Join(",", guests.Where(g => g.IsRunning).Select(g => g.VmId));
        c.Check("실행 중 모두", "켜진 게스트만 번호 순", $"{picker.Value} (켜진 것 {running})", picker.Value == running);

        Click(c, "Cluster_FilterStopped");
        c.Shot("form-guests-hidden");
        c.Check("다른 것을 보는 동안", "고른 것이 남고 안 보이는 수를 알림", string.Join(" / ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("개") == true)),
            picker.Value == running && HasText(c, "Picker_CountHidden", 3, guests.Count, 3));
        Click(c, "Common_Ok");
        await c.Wait(form);
        c.Check("돌려준 게스트", running, form.Result?["vms"] ?? "취소됨", form.Result?["vms"] == running);
    }

    private static DialogService Dialogs => AppServices.Dialogs;

    private static List<string?> DialogTexts(CheckContext c) =>
        [.. c.Window.GetVisualDescendants().OfType<SelectableTextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)];

    private static void Key(CheckContext c, PhysicalKey key)
    {
        c.Window.KeyPressQwerty(key, RawInputModifiers.None);
        c.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        c.Pump(100);
    }
}
