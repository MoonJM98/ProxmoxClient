using Avalonia.Controls;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

public static partial class DatacenterChecks
{
    /// <summary>고치기는 읽은 digest 를 함께 보내고, 그사이 바뀌었으면 덮어쓰지 않고 적은 값을 둔 채 알린다.</summary>
    private static async Task DigestAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await UseVersionAsync(c, "9.3.1");
        (string Tab, string? SubTab, string Row, string Field)[] editors =
        [
            ("DcTab_Ha", "DcHa_Resources", "db-01", "Table_Comment"), ("DcTab_Ha", "DcTab_HaRules", "pin-web", "Table_Comment"),
            ("CpuModel_Tab", null, "lab-epyc", "CpuModel_Flags"), ("DcTab_Replication", null, "pve2", "Table_Comment"),
            ("DcTab_Acme", "DcAcme_Plugins", "cf-dns", "DcStorage_Nodes"),
            ("DcTab_Mappings", "DcMapping_Usb", "usb-yubikey", "Table_Description")
        ];
        foreach (var (tab, subTab, row, field) in editors)
        {
            await CheckDigestAsync(c, tab, subTab, row, field);
            await HomeAsync(c, home);
        }

        await UseVersionAsync(c, "8.4.1");
        await CheckDigestAsync(c, "DcTab_Ha", "DcHaGroups_Tab", "prefer-pve1", "Table_Comment");
        await HomeAsync(c, home);
        await UseVersionAsync(c, "9.0.10");
    }

    private static async Task CheckDigestAsync(CheckContext c, string tab, string? subTab, string row, string field)
    {
        await OpenDatacenterAsync(c, tab);
        if (subTab is not null)
        {
            c.WaitFor(() => HasText(c, subTab));
            ClickAt(c, TextBlocks(c).Last(t => t.Text == L.T(subTab) && t.FindAncestorOfType<DataGrid>() is null));
        }

        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains(row) == true));
        c.Pump(300);
        c.Fake("digest=stale");
        SelectRow(c, row);
        ClearRequests(c);
        ClickTool(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, field) is not null);
        Type(c, Field(c, field), "pve2");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Check($"그사이 바뀐 설정 — {L.T(subTab ?? tab)}", "digest 를 보내고, 거절되면 창을 둔 채 알림", $"{SheetError(c)} | {Sent(c)}",
            SheetError(c) == L.T("FormDialog_Outdated") && Sent(c).Contains("digest="));
        c.Fake("digest=-");
        AppServices.Dialogs.CloseSheet();
        c.WaitFor(() => HasText(c, "Digest_Changed"));
        c.Check($"닫은 뒤 — {L.T(subTab ?? tab)}", "목록을 다시 읽고 다시 하라고 말함", Status(c), Status(c) == L.T("Digest_Changed"));
    }

    /// <summary>사용자 CPU 모델 — 기준 모델은 꼭 있어야 하고, 서버가 받는 이름에서 고를 수 있다.</summary>
    private static async Task CpuModelAsync(CheckContext c)
    {
        await UseVersionAsync(c, "9.3.1");
        await OpenDatacenterAsync(c, "CpuModel_Tab");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "lab-epyc"));
        Click(c, "Action_Add");
        Type(c, Field(c, "Table_Name"), "lab-new");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Check("CPU 모델 — 기준 모델을 비움", "보내지 않고 칸 아래에서 알림", $"{SheetError(c)} | {Sent(c)}",
            SheetError(c) == L.T("FormDialog_Required", L.T("CpuModel_Base")) && Sent(c).Length == 0);

        ClickAt(c, Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T("FormDialog_Refresh")));
        c.WaitFor(() => Visible<AutoCompleteBox>(c).First().IsDropDownOpen);
        c.Pump(300);
        c.Shot("cpu-model-base");
        var names = AllOf(c, "CpuModel_Base");
        c.Check("CPU 모델 — 기준 모델 목록", "사용자 모델과 추상 모델은 빼고", string.Join(", ", names.Take(6)),
            names.Contains("host") && !names.Exists(n => n.StartsWith("custom-") || n.StartsWith("x86-64-v")));
        AppServices.Dialogs.CloseSheet();
        await UseVersionAsync(c, "9.0.10");
    }
}
