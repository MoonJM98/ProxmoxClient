using Avalonia.Controls;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    /// <summary>데이터센터 옵션 — WebAuthn ID 를 바꾸기 전의 경고, 태그 권한의 기본값, 토큰 정책과 위치.</summary>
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
            Status(c) == L.T("GuestSettingsWindow_M06") && Sent(c).Contains("id=pve2.lab.example"));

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

        await UseVersionAsync(c, "9.2.31");
        await ReopenOptionsAsync(c);
        var notes = HasOption(c, "Table_Description");
        var added = HasOption(c, "Dc2_TokenPolicy") && HasOption(c, "Lk_NodeLocation");
        c.Check("토큰 정책과 위치", "토큰 창과 노드 옵션이 말하는 두 옵션이 있고, 메모와 같은 '설명' 줄은 없음", $"두 옵션 {added} · 설명 {notes}", added && !notes);
        if (!added) return;

        EditOption(c, "Dc2_TokenPolicy", "Dc2_TokenMaxDays");
        var needsExpiry = Visible<CheckBox>(c).Any(b => b.Content as string == L.T("Dc2_TokenNeedsExpiry"));
        Type(c, Field(c, "Dc2_TokenMaxDays"), "90");
        ClickAt(c, CheckBoxOf(c, "Dc2_TokenNoExtension"));
        ClickAt(c, CheckBoxOf(c, "Dc2_TokenExtendsOnRegenerate"));
        c.Shot("options-token-policy");
        var implied = !Visible<CheckBox>(c).Any(b => b.Content as string == L.T("Dc2_TokenNeedsExpiry"));
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Sheet is null);
        c.Pump(300);
        c.Shot("options-token-policy-done");
        c.Check("토큰 정책 정하기", "일로 적고 초로 보냄. 최대 기간을 정하면 만료는 늘 필요하다", $"{Sent(c)} · {needsExpiry} → {!implied} · {string.Join(" · ", RowText(c, L.T("Dc2_TokenPolicy")))}",
            needsExpiry && implied && Sent(c) == "PUT /cluster/options token-policy=max-lifetime=7776000,require-expiry=1,disallow-expiry-extension=1,allow-extension-on-regenerate=1" &&
            RowText(c, L.T("Dc2_TokenPolicy")).Any(text => text.Contains($"{L.T("Dc2_TokenMaxDays")} 90")));

        await UseVersionAsync(c, "9.3.1");
        await ReopenOptionsAsync(c);
        EditOption(c, "DcOptions_NextId", "DcOpt_NextIdLower");
        ClickAt(c, CheckBoxOf(c, "Dc2_NextIdUnique"));
        ClickAt(c, CheckBoxOf(c, "Dc2_NextIdEnforce"));
        c.Shot("options-next-id");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => AppServices.Dialogs.Sheet is null);
        c.Check("다음 번호의 규칙", "쓴 적 없는 번호만 권하기와 거절을 보냄", Sent(c), Sent(c) == "PUT /cluster/options next-id=lower=100,upper=100000,unique=1,enforce=1");

        await UseVersionAsync(c, "9.0.10");
        await ReopenOptionsAsync(c);
        c.Check("옛 서버의 옵션", "서버가 모르는 두 옵션은 두지 않음", $"{HasOption(c, "Dc2_TokenPolicy")} · {HasOption(c, "Lk_NodeLocation")}",
            !HasOption(c, "Dc2_TokenPolicy") && !HasOption(c, "Lk_NodeLocation"));
    }

    private static async Task ReopenOptionsAsync(CheckContext c)
    {
        await BackAsync(c);
        await OpenDatacenterAsync(c, "GuestTab_Options");
        c.WaitFor(() => HasText(c, "DcOptions_Keyboard"));
        c.Pump(300);
    }

    /// <summary>그 옵션의 줄이 있는가 — 휴대폰은 화면 밖의 줄을 만들지 않아 걸러서 본다.</summary>
    private static bool HasOption(CheckContext c, string rowKey)
    {
        Visible<TextBox>(c).First(t => t.PlaceholderText == L.T("TableTab_Filter")).Text = L.T(rowKey);
        c.Pump(400);
        return HasText(c, rowKey);
    }

    private static void EditOption(CheckContext c, string rowKey, string fieldKey)
    {
        HasOption(c, rowKey);
        ClearRequests(c);
        ClickAt(c, TextBlocks(c).First(t => t.Text == L.T(rowKey))); // 휴대폰은 누르면 바로 열린다
        if (c.Desktop) ClickTool(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, fieldKey) is not null);
        c.Pump(300);
    }
}
