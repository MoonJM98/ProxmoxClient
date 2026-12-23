using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;
using static UiSnapshot.Checks.SecurityChecks;

namespace UiSnapshot.Checks;

/// <summary>SDN — 적용하지 않은 변경이 보이는지, 고친 것만 보내는지, 적용하기 전에 무엇이 바뀌는지 알리는지.</summary>
public static class SdnChecks
{
    public static async Task RunAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        await OldServersAsync(c, home);
        c.Fake("version=9.1.2");
        await c.Wait(c.Session.Api.GetVersionAsync());
        await ChangesAsync(c, home);
        await ApplyAsync(c);
    }

    /// <summary>미리 보기는 9.1, 되돌리기는 9.0 부터 — 없는 서버에서는 안내줄에도 단추가 없다.</summary>
    private static async Task OldServersAsync(CheckContext c, Page? home)
    {
        var seen = new List<string>();
        foreach (var version in new[] { "8.4.1", "9.0.10" })
        {
            c.Fake("version=" + version);
            await c.Wait(c.Session.Api.GetVersionAsync());
            await OpenDatacenterAsync(c, "DcTab_Sdn");
            c.WaitFor(() => Visible<NoticeBar>(c).Any(n => n.IsVisible));
            seen.Add(string.Join(" ", Visible<NoticeBar>(c).First(n => n.IsVisible).GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible).Select(LabelOf)));
            await HomeAsync(c, home);
        }

        var apply = L.T("NodeNetwork_Apply");
        c.Check("SDN 안내줄의 단추", "8.4 는 적용만, 9.0 은 되돌리기까지", string.Join(" | ", seen), seen is [var old, var newer] &&
            old == apply && newer == $"{apply} {L.T("DcSdn_Rollback")}");
    }

    /// <summary>적용하지 않은 변경 — 목록은 적용하면 될 값과 바뀐 것을 보이고, 고칠 때는 digest 를 함께 보낸다.</summary>
    private static async Task ChangesAsync(CheckContext c, Page? home)
    {
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "dev") && HasText(c, "Sec_SdnChanges", 4));
        c.Pump(300);
        c.Shot("sdn-zones");
        const string changes = "MTU: 1500 → 9000";
        var deleted = false;
        var fresh = false;
        if (c.Desktop)
        {
            fresh = HasRow(c, "1450") && HasRow(c, changes); // 새로 만든 영역의 값은 pending 에만 있다
            SelectRow(c, "lab");
            deleted = Visible<Button>(c).First(b => LabelOf(b) == L.T("Action_Edit")) is { IsEffectivelyEnabled: false } edit &&
                      ToolTip.GetTip(edit) as string == L.T("Sec_SdnDeleted");
            c.Shot("sdn-zone-deleted");
        }
        else
        {
            SelectRow(c, "prod");
            c.Pump(400);
            c.Shot("sdn-zone-sheet");
            fresh = HasRow(c, changes);
            Dialogs.HandleBack();
            c.Pump(300);
            SelectRow(c, "lab");
            c.Pump(400);
            deleted = !HasText(c, "Action_Edit") && !HasText(c, "Action_Delete");
            Dialogs.HandleBack();
            c.Pump(300);
        }

        c.Check("SDN 적용 전 변경", "새 값·바뀐 내용·개수를 보이고, 지운 것은 고칠 수 없음",
            $"{Visible<NoticeBar>(c).First(n => n.IsVisible).Text} · 새 값 {fresh} · 지운 줄 잠김 {deleted}", fresh && deleted);

        var sent = new List<IReadOnlyDictionary<string, string>> { Edit(c, "prod", ("NodeNetwork_Mtu", "9100")) };
        Click(c, "DcSdn_Vnets");
        c.WaitFor(() => HasRow(c, "vnet100"));
        sent.Add(Edit(c, "vnet100", ("DcSdn_Alias", "웹")));
        SelectRow(c, "vnet100");
        Act(c, "DcSdn_Subnets");
        c.WaitFor(() => HasRow(c, "10.10.101.0/24"));
        c.Pump(300);
        c.Shot("sdn-subnets");
        sent.Add(Edit(c, "10.10.100.0/24", ("Table_Gateway", "10.10.100.254")));
        await BackAsync(c);
        Click(c, "DcSdn_Controllers");
        c.WaitFor(() => HasRow(c, "evpn1"));
        sent.Add(Edit(c, "evpn1", ("DcSdn_Asn", "65001")));
        Click(c, "DcSdn_Fabrics");
        c.WaitFor(() => HasRow(c, "fab1"));
        sent.Add(Edit(c, "fab1", ("DcFabric_Ip4Prefix", "10.101.0.0/24")));
        SelectRow(c, "fab1");
        Act(c, "DcFabric_Nodes");
        c.WaitFor(() => HasRow(c, "10.100.0.1"));
        sent.Add(Edit(c, "10.100.0.1", ("DcFabric_NodeIp", "10.101.0.1")));
        c.Pump(300);
        c.Shot("sdn-fabric-nodes");
        c.Check("SDN 고치기", "읽을 때의 digest 와, 고치지 않은 설정도 그대로 함께 — 서버에 없던 칸(포트 격리 등)은 보내지 않음",
            string.Join(" | ", sent.Select(Text)), sent.All(r => r["method"] == "PUT" && r.GetValueOrDefault("digest")?.Length == 40) &&
            Text(sent[0]).StartsWith("PUT /cluster/sdn/zones/prod bridge=vmbr0 nodes=pve1,pve2 mtu=9100 dns=cloudflare digest=") &&
            Text(sent[1]).StartsWith("PUT /cluster/sdn/vnets/vnet100 zone=prod alias=웹 tag=100 vlanaware=1 digest=") &&
            Text(sent[3]).StartsWith("PUT /cluster/sdn/controllers/evpn1 asn=65001 peers=10.0.0.1,10.0.0.2 digest="));
        await HomeAsync(c, home);

        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "prod"));
        SelectRow(c, "prod");
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is FormSheet);
        Type(c, Field(c, "NodeNetwork_Mtu"), "1400");
        c.Fake("stale=1");
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => HasText(c, "FormDialog_Outdated"));
        c.Shot("sdn-outdated");
        c.Check("그사이 바뀐 SDN 설정", "저장하지 않고 까닭을 알리며, 넣은 값은 남음", $"{SheetError(c)} · MTU {Field(c, "NodeNetwork_Mtu").Text}",
            HasText(c, "FormDialog_Outdated") && Field(c, "NodeNetwork_Mtu").Text == "1400");
        c.Fake("stale=0");
        Dialogs.HandleBack();
        c.Pump(300);
        if (Dialogs.Current is not null) Confirm(c); // 넣은 값을 버릴지 묻는다
        await HomeAsync(c, home);
    }

    /// <summary>적용 미리 보기와 적용 — 노드마다 바뀌는 것을 보이고, 함께 적용되는 노드 설정을 알린 뒤 묻는다.</summary>
    private static async Task ApplyAsync(CheckContext c)
    {
        c.Fake("net_pending=pve2");
        await OpenDatacenterAsync(c, "DcTab_Sdn");
        Click(c, "DcSdn_Zones");
        c.WaitFor(() => HasRow(c, "prod"));

        Act(c, "DcSdn_DryRun");
        c.WaitFor(() => DiffLine(c, "+ vni 10000") is not null);
        c.Pump(300);
        c.Shot("sdn-preview");
        var node = Visible<ComboBox>(c).First();
        var (local, added, removed) = (node.SelectedItem, DiffLine(c, "+ vni 10000"), DiffLine(c, "- bgp router-id 192.168.10.1\n"));
        node.SelectedItem = "pve2";
        c.WaitFor(() => HasText(c, "Sec_SdnNoChangeOnNode"));
        c.Shot("sdn-preview-none");
        var none = HasText(c, "Sec_SdnNoChangeOnNode");
        c.Fake("sdn_denied=1");
        foreach (var name in new[] { "pve1", "pve2", "pve1" }) node.SelectedItem = name; // 읽는 사이 다른 노드를 고르면 앞의 실패는 버린다
        c.WaitFor(() => HasText(c, "Tables_Retry"));
        c.Shot("sdn-preview-denied");
        var denied = Visible<NoticeBar>(c).First().Text;
        c.Fake("sdn_denied=0");
        Click(c, "Tables_Retry");
        c.WaitFor(() => DiffLine(c, "+ vni 10000") is not null);
        c.Check("SDN 적용 미리 보기", "접속한 노드의 바뀌는 줄을 색으로, 없으면 없다고, 권한이 없으면 까닭을",
            $"{local} · +{added?.Foreground} -{removed?.Foreground} · 없음 {none} · {denied}",
            local as string == "pve1" && added?.Foreground == StatusChip.BrushOf(StatusLevel.Good) &&
            removed?.Foreground == StatusChip.BrushOf(StatusLevel.Error) && none && denied == L.T("Sec_SdnPreviewDenied") &&
            DiffLine(c, "+ vni 10000") is not null);
        await BackAsync(c);

        ClearRequests(c);
        Act(c, "NodeNetwork_Apply");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("sdn-apply-confirm");
        var question = Dialogs.Current!;
        question.CancelCommand.Execute(null);
        c.Pump(300);
        var cancelled = Requests(c).Count;
        Act(c, "NodeNetwork_Apply");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        var sent = Requests(c, clear: true).Select(Text).ToList();
        c.Check("SDN 적용", "함께 적용되는 노드를 알리고, 취소하면 보내지 않음", $"'{question.Message.ReplaceLineEndings(" ")}' · 취소 {cancelled} · {string.Join(" / ", sent)}",
            question.IsDestructive && question.Message.Contains("pve2") && !question.Message.Contains("pve1") && cancelled == 0 &&
            sent is ["PUT /cluster/sdn"]);
    }

    private static Run? DiffLine(CheckContext c, string start)
    {
        return Visible<SelectableTextBlock>(c).SelectMany(t => t.Inlines ?? []).OfType<Run>().FirstOrDefault(r => r.Text?.StartsWith(start) == true);
    }
}
