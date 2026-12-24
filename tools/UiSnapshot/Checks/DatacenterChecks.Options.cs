using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    /// <summary>데이터센터 옵션 — WebAuthn ID 를 바꾸기 전의 경고, 태그 권한의 기본값.</summary>
    private static async Task OptionsAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "GuestTab_Options");
        c.WaitFor(() => HasText(c, "DcOptions_Keyboard"));
        c.Pump(300);

        EditOption(c, "DcOpt_WebAuthn", "DcOpt_WebAuthnId");
        c.Shot("options-webauthn");
        Type(c, Field(c, "DcOpt_WebAuthnId"), "https://pve2.lab.example");
        Click(c, "Common_Ok");
        c.Check("WebAuthn — ID 형식", "도메인 이름만 적으라고 칸 아래에서 알림", SheetError(c), SheetError(c) == L.T("Dc2_WebAuthnBadId"));
        Type(c, Field(c, "DcOpt_WebAuthnId"), "pve2.lab.example");
        Click(c, "Common_Ok");
        var asked = Asked(c);
        c.Shot("options-webauthn-warning");
        Refuse(c);
        c.Check("WebAuthn — ID 바꾸기", "위험 표시로 묻고, 취소하면 보내지 않으며 창이 남음", asked.Replace("\n", " / "),
            asked.Contains("pve1.lab.example → pve2.lab.example") && Sent(c).Length == 0 && FieldOrNull(c, "DcOpt_WebAuthnId") is not null);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("WebAuthn — 그래도 저장", "한 번만 묻고 저장", $"{Status(c)} | {Sent(c)}",
            Status(c) == L.T("DcOptions_Updated") && Sent(c).Contains("id=pve2.lab.example"));

        EditOption(c, "DcOpt_WebAuthn", "DcOpt_WebAuthnId");
        foreach (var key in new[] { "DcOpt_WebAuthnRp", "DcOpt_Origin", "DcOpt_WebAuthnId" }) Field(c, key).Text = "";
        c.Pump(100);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("WebAuthn — 지우기", "모두 비우면 설정을 지움", Sent(c), Sent(c).Contains("delete=webauthn"));

        EditOption(c, "DcOpt_WebAuthn", "DcOpt_WebAuthnId");
        Type(c, Field(c, "DcOpt_WebAuthnRp"), "PVE Lab");
        Click(c, "Common_Ok");
        var needsBoth = SheetError(c);
        Type(c, Field(c, "DcOpt_WebAuthnId"), "pve1.lab.example");
        Click(c, "Common_Ok");
        asked = Asked(c);
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("WebAuthn — 처음 정하기", "이름과 ID 가 모두 있어야 하고, 처음에는 경고하지 않음", $"{needsBoth} | {Sent(c)}",
            needsBoth == L.T("Dc2_WebAuthnNeedsBoth") && !asked.Contains(" → ") && Sent(c).Contains("rp=PVE Lab"));

        EditOption(c, "DcOptions_Bwlimit", "DcOpt_Bw_clone");
        var migration = Field(c, "DcOpt_Bw_migration").Text;
        Type(c, Field(c, "DcOpt_Bw_clone"), "60");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Status(c).Length > 0);
        c.Check("대역폭 제한 — 한 칸만 고침", "고치지 않은 칸은 반올림해 보인 값이 아니라 서버의 값 그대로", $"{migration} | {Sent(c)}",
            migration == "97.66" && Sent(c).Contains("migration=100000") && Sent(c).Contains("clone=61440"));

        EditOption(c, "DcOpt_UserTagAccess", "DcOpt_UserAllowList");
        Combo(c, "DcOpt_UserAllow").SelectedIndex = 0;
        Field(c, "DcOpt_UserAllowList").Text = "";
        c.Pump(100);
        c.Shot("options-tag-access");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Sheet is null && RowText(c, L.T("DcOpt_UserTagAccess")).Contains(L.T("DcOpt_UserAllowDefault")));
        c.Pump(300);
        c.Shot("options-table");
        c.Check("태그 권한의 기본값", "표에도 '자유'라고 보임", string.Join(" · ", RowText(c, L.T("DcOpt_UserTagAccess"))),
            RowText(c, L.T("DcOpt_UserTagAccess")).Contains(L.T("DcOpt_UserAllowDefault")));
    }

    private static void EditOption(CheckContext c, string rowKey, string fieldKey)
    {
        Visible<TextBox>(c).First(t => t.PlaceholderText == L.T("TableTab_Filter")).Text = L.T(rowKey); // 휴대폰은 화면 밖의 줄을 만들지 않는다
        c.Pump(400);
        ClearRequests(c);
        ClickAt(c, TextBlocks(c).First(t => t.Text == L.T(rowKey))); // 휴대폰은 누르면 바로 열린다
        if (c.Desktop) ClickTool(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, fieldKey) is not null);
        c.Pump(300);
    }
}
