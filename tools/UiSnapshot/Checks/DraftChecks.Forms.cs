using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Login;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DraftChecks
{
    /// <summary>입력 창 — 두 칸부터 묻고, 창이 스스로 채운 칸은 세지 않는다.</summary>
    private static async Task FormsAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "alice@pve"));
        AddUser(c);
        Type(c, Field(c, "DcUsers_UserName"), "carol");
        Dialogs.HandleBack();
        c.Pump(300);
        c.Check("한 칸만 적은 창", "뒤로 가기로 바로 닫힌다", Asked(), !Dialogs.IsSheetOpen && Asked().Length == 0);

        AddUser(c);
        Type(c, Field(c, "DcUsers_UserName"), "carol");
        Type(c, Field(c, "DcUsers_InitialPassword"), "S3cret-pass");
        c.Window.MouseDown(new Point(3, 3), MouseButton.Left);
        c.Window.MouseUp(new Point(3, 3), MouseButton.Left);
        c.Pump(300);
        c.Check("바깥을 누르면", "아무 일도 없다", Asked(), Dialogs.IsSheetOpen && Asked().Length == 0);
        Dialogs.HandleBack();
        c.Pump(300);
        c.Shot("draft-form");
        var asked = Asked();
        Dialogs.HandleBack();
        c.Pump(300);
        c.Check("두 칸을 적은 창", "뒤로 가기는 버릴지 묻고, 취소하면 적은 것이 남는다", asked,
            asked == L.T("Nh_DiscardText") && FieldOrNull(c, "DcUsers_UserName")?.Text == "carol" && FieldOrNull(c, "DcUsers_InitialPassword")?.Text == "S3cret-pass");
        if (!Dialogs.IsSheetOpen) AddUser(c);
        Click(c, "Common_Cancel");
        c.Check("[취소]", "묻지 않고 닫는다", Asked(), !Dialogs.IsSheetOpen && Asked().Length == 0);
        await HomeAsync(c, home);

        Following(c);
        PickItem(c, "Table_Type", "b");
        c.Shot("draft-following");
        var filled = $"{Field(c, "Table_Name").Text} · {Combo(c, "Table_Device").SelectedItem}";
        Dialogs.HandleBack();
        c.Pump(300);
        c.Check("한 칸을 고쳐 다른 칸들이 따라 바뀐 창", "바로 닫힌다", $"{filled} · {Asked()}",
            filled == "b-disk · b1" && !Dialogs.IsSheetOpen && Asked().Length == 0);

        Following(c);
        Type(c, Field(c, "Table_Name"), "mine");
        PickItem(c, "Table_Type", "b");
        Dialogs.HandleBack();
        c.Pump(300);
        c.Check("적은 이름은 따라 바뀌지 않은 창", "두 칸을 고친 것이라 묻는다", Asked(), Asked() == L.T("Nh_DiscardText"));
        Dialogs.Current?.ConfirmCommand.Execute(null);
        c.Pump(300);
        c.Check("[버리기]", "닫힌다", $"열림 {Dialogs.IsSheetOpen}", !Dialogs.IsSheetOpen);
    }

    private static void AddUser(CheckContext c)
    {
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.IsSheetOpen);
        c.Pump(300);
    }

    /// <summary>하나뿐이라 저절로 골라진 노드, 종류를 따라 바뀌는 이름과 장치.</summary>
    private static void Following(CheckContext c)
    {
        _ = FormDialog.ShowAsync("따라 바뀌는 칸",
        [
            new FormField { Key = "node", LabelKey = "Table_Node", Kind = FormFieldKind.Choice, Required = true, Choices = [("pve1", "pve1")] },
            new FormField
            {
                Key = "type", LabelKey = "Table_Type", Kind = FormFieldKind.Choice, Initial = "a", Choices = [("a", "a"), ("b", "b")],
                FillOthers = values => new Dictionary<string, string> { ["name"] = values["name"] is "" or "a-disk" or "b-disk" ? values["type"] + "-disk" : values["name"] }
            },
            new FormField { Key = "name", LabelKey = "Table_Name" },
            new FormField
            {
                Key = "device", LabelKey = "Table_Device", Kind = FormFieldKind.Choice,
                ChoicesFrom = new ChoiceSource("type", async type =>
                {
                    await Task.Delay(100);
                    return [($"{type}1", $"{type}1"), ($"{type}2", $"{type}2")];
                })
            }
        ]);
        c.WaitFor(() => Dialogs.IsSheetOpen && Combo(c, "Table_Device").SelectedIndex == 0);
        c.Pump(300);
    }

    /// <summary>서버 추가·편집 — 휴대폰은 화면 하나, PC·태블릿은 등록 화면과 설정 화면.</summary>
    private static async Task ServersAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await AddServerAsync(c);
        PressBack(c);
        c.Shot("draft-server-add");
        var asked = Asked();
        Dialogs.HandleBack();
        c.Pump(500);
        c.Check("서버를 적다가 뒤로", "버릴지 묻고, 취소하면 적은 것이 남는다", asked,
            asked == L.T("Nh_DiscardText") && c.Nav.CurrentPage != home && FieldOrNull(c, "ProfileDialog_03")?.Text == "10.0.0.9");
        if (c.Desktop)
        {
            if (c.Nav.CurrentPage == home) await AddServerAsync(c);
            Escape(c);
            asked = Asked();
            Dialogs.HandleBack();
            c.Pump(500);
            c.Check("서버를 적다가 Esc", "버릴지 묻는다", asked, asked == L.T("Nh_DiscardText") && c.Nav.CurrentPage != home);
            if (c.Nav.CurrentPage == home) await AddServerAsync(c);
            Click(c, "AppSettingsWindow_13");
            c.Pump(500);
            c.Check("서버를 적다가 [취소]", "묻지 않고 나간다", Asked(), c.Nav.CurrentPage == home && Asked().Length == 0);
        }

        await HomeAsync(c, home);
        await EditServerAsync(c);
        Type(c, Visible<TextBox>(c).First(), "다른 이름");
        PressBack(c);
        c.Check("한 칸만 고친 서버", "바로 나간다", Asked(), c.Nav.CurrentPage == home && Asked().Length == 0);
        await HomeAsync(c, home);

        await EditServerAsync(c);
        Type(c, Visible<TextBox>(c).First(), "다른 이름");
        Type(c, Visible<TextBox>(c).ElementAt(1), "10.0.0.9");
        if (c.Desktop) Escape(c);
        else PressBack(c);
        c.Shot("draft-server-edit");
        asked = Asked();
        Dialogs.Current?.ConfirmCommand.Execute(null);
        c.Pump(700);
        c.Check("두 칸을 고친 서버", "버릴지 묻고, [버리기]를 누르면 나간다", asked, asked == L.T("Nh_DiscardText") && c.Nav.CurrentPage == home);
        await HomeAsync(c, home);
    }

    private static async Task AddServerAsync(CheckContext c)
    {
        await c.Wait(c.Desktop ? AppServices.Navigator.PushViewAsync(L.T("ProfileRegisterWindow_01"), new ProfileRegisterView())
            : AppServices.Navigator.PushAsync(new ProfileEditViewModel(null)));
        c.Pump(600);
        Type(c, Visible<TextBox>(c).First(), "새 서버");
        Type(c, Visible<TextBox>(c).ElementAt(1), "10.0.0.9");
    }

    /// <summary>서버 편집을 열고, 저절로 읽는 것(인증 영역)까지 기다린다.</summary>
    private static async Task EditServerAsync(CheckContext c)
    {
        var edit = new ProfileEditViewModel(c.Session.Profile.Clone());
        await c.Wait(AppServices.Navigator.PushAsync(edit));
        c.Pump(600);
        c.WaitFor(() => !edit.IsFetchingRealms && !edit.IsVerifying);
        c.Pump(300);
    }

    private static void Escape(CheckContext c)
    {
        c.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        c.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        c.Pump(500);
    }
}
