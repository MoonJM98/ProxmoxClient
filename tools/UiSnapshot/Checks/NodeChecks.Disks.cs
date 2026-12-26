using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using ProxmoxClient.UI.Converters;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>노드 관리의 디스크 화면.</summary>
public static partial class NodeChecks
{
    private static async Task DisksAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Disks");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "/dev/sda"));
        c.Shot("disks");

        if (c.Desktop)
        {
            var wear = RowTexts(c, "/dev/sda", "/dev/sdb", "/dev/nvme0n1", "/dev/sdc").Select(row => row[8]).ToList();
            c.Check("SSD 마모도", "닳은 비율(남은 98·모름·97·4)", string.Join(" / ", wear), wear.SequenceEqual(["2.0 %", "", "3.0 %", "96.0 %"]));
            var disks = Visible<DataGrid>(c).First();
            disks.ScrollIntoView(null, disks.Columns[^1]); // 태블릿에서는 끝 열이 화면 밖에 걸린다
            c.Pump(200);
            for (var i = 0; i < 2; i++) ClickAt(c, Visible<DataGridColumnHeader>(c).First(h => h.Content as string == L.T("Table_Wearout")));
            c.Shot("disks-sorted");
            var order = Visible<DataGridRow>(c).OrderBy(r => r.TranslatePoint(default, c.Window)!.Value.Y).Select(r => Texts(r)[0])
                .Where(device => !device.StartsWith("└ ")).ToList(); // 파티션은 제 디스크를 따라다닌다
            c.Check("마모도로 정렬", "많이 닳은 디스크가 맨 위, 모르는 디스크가 맨 아래", string.Join(", ", order),
                order.Take(3).SequenceEqual(["/dev/sdc", "/dev/nvme0n1", "/dev/sda"]));
            disks.ScrollIntoView(null, disks.Columns[0]);
            c.Pump(200);
            await DiskChoicesAsync(c);
            return;
        }

        var cards = Visible<ListBoxItem>(c).Select(item => string.Join(" ", Texts(item))).ToList();
        c.Check("휴대폰 카드", "수명이 거의 다한 디스크만 마모를 알림", string.Join(" / ", cards.Where(t => t.Contains(L.T("Nh_DiskWorn", "")))),
            cards.Count(t => t.Contains(L.T("Nh_DiskWorn", ""))) == 1 && cards.Exists(t => t.StartsWith("/dev/sdc") && t.Contains(L.T("Nh_DiskWorn", "96.0 %"))));
        SelectRow(c, "/dev/sda");
        c.Shot("disk-detail");
        c.Check("상세 시트", "닳은 비율", $"{TextBlocks(c).Any(t => t.Text == "2.0 %")}", TextBlocks(c).Any(t => t.Text == "2.0 %"));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        await DiskChoicesAsync(c);
    }

    /// <summary>LVM·LVM-Thin·ZFS 가 얼마나 찼는지.</summary>
    private static async Task PoolsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Disks");
        Click(c, "NodeDisks_TabLvm");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "pve"));
        c.Shot("pools-lvm");
        if (c.Desktop)
        {
            var groups = RowTexts(c, "pve", "backup").Select(row => string.Join(" | ", row.Skip(3).Take(3))).ToList();
            c.Check("LVM", "할당률 · 볼륨 수 · 물리 볼륨, 크기를 모르면 빈칸", string.Join(" / ", groups),
                groups.SequenceEqual(["98.2 % | 14 | /dev/sda3 (893 GiB), /dev/sdf1 (7 GiB)", " | 0 | "]));
            c.Fake("no_lvcount=1");
            await c.Wait(Visible<TableTab>(c).Single().ReloadAsync());
            c.Pump(300);
            var headers = Visible<DataGridColumnHeader>(c).Select(h => h.Content as string).ToList();
            c.Check("볼륨 수를 모르는 서버", "열을 두지 않음", string.Join(" · ", headers), !headers.Contains(L.T("Nh_VolumeCount")) && headers.Contains(L.T("Nh_Allocated")));
            c.Fake("no_lvcount=0");
        }

        Click(c, "NodeDisks_TabLvmThin");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "fast"));
        c.Shot("pools-thin");
        if (c.Desktop)
        {
            var pools = RowTexts(c, "data", "fast", "old").Select(row => $"{row[0]} {row[4]} {row[6]}").ToList();
            c.Check("LVM-Thin", "데이터와 메타데이터의 사용률", string.Join(" / ", pools),
                pools.SequenceEqual(["data 38.8 % 4.2 %", "fast 22.5 % 91.0 %", "old 85.0 % "]));
            var bars = Visible<ProgressBar>(c).Where(b => b.Value > 80).Select(b => $"{b.Value:F0}:{b.Foreground}").Order().ToList();
            c.Check("찬 풀의 색", "80% 부터 주의, 90% 부터 위험", string.Join(" / ", bars), bars.SequenceEqual([$"85:{Conv.WarnBrush}", $"91:{Conv.ErrorBrush}"]));
        }
        else
        {
            var cards = Visible<ListBoxItem>(c).Select(item => string.Join(" ", Texts(item))).ToList();
            c.Check("휴대폰 카드", "쓴 양과 메타데이터를 이름과 함께", string.Join(" / ", cards), cards.Exists(t =>
                t.Contains(L.T("Nh_UsedOf", "310 GiB", "800 GiB", "38.8 %")) && t.Contains(L.T("Nh_MetadataOf", "4.2 %"))));
            var colored = TextBlocks(c).SelectMany(t => t.Inlines ?? []).OfType<Run>().Where(run => run.IsSet(TextElement.ForegroundProperty))
                .Select(run => $"{run.Text}:{run.Foreground}").ToList();
            c.Check("휴대폰 카드의 찬 풀", "80% 부터 주황, 90% 부터 빨강 — 그 글만", string.Join(" / ", colored), colored.SequenceEqual(
                [$"{L.T("Nh_MetadataOf", "91.0 %")}:{Conv.ErrorBrush}", $"{L.T("Nh_UsedOf", "85 GiB", "100 GiB", "85.0 %")}:{Conv.WarnBrush}"]));
        }

        Click(c, "NodeDisks_TabZfs");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "tank"));
        c.Shot("pools-zfs");
        c.Check("ZFS", "쓴 비율", string.Join(" ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("31.6 %") == true)),
            TextBlocks(c).Any(t => t.Text?.Contains("31.6 %") == true));
    }

    /// <summary>디스크를 고르고 지울 때 어느 디스크인지 보인다.</summary>
    private static async Task DiskChoicesAsync(CheckContext c)
    {
        // 쓰는 디스크는 GPT 로 초기화할 수 없다
        SelectRow(c, "/dev/sda");
        c.Shot("disk-used");
        var locked = Visible<Button>(c).FirstOrDefault(b => LabelOf(b).StartsWith(L.T("NodeDisks_InitGpt")));
        c.Check("쓰는 디스크", "GPT 초기화 잠금", $"{locked?.IsEffectivelyEnabled}", locked is null or { IsEffectivelyEnabled: false });
        if (!c.Desktop) AppServices.Dialogs.HandleBack();
        c.Pump(300);

        SelectRow(c, "/dev/sdb");
        TableAction(c, "NodeDisks_InitGpt");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("disk-gpt");
        var question = AppServices.Dialogs.Current?.Message ?? "";
        c.Check("GPT 초기화 확인", "크기·모델·일련번호", question.ReplaceLineEndings(" / "),
            question.Contains("3.64 TiB") && question.Contains("WDC WD40EFRX") && question.Contains("WD-WCC7K0000001"));
        AppServices.Dialogs.Current?.CancelCommand.Execute(null);
        c.Pump(300);

        // 지우기 — 장치 이름을 똑같이 적어야 보낸다
        SelectRow(c, "/dev/sdc");
        TableAction(c, "NodeDisks_Wipe");
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
        c.Shot("disk-wipe");
        var shown = string.Join(" / ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("1839E1D9E5F7") == true)).ReplaceLineEndings(" · ");
        c.Check("지우기 창", "종류·용도·크기·모델·일련번호", shown,
            shown.Contains("SSD") && shown.Contains(L.T("Nh_DiskPartitions")) && shown.Contains("465.66 GiB") && shown.Contains("CT500MX500SSD1"));
        Type(c, Field(c, "Action_TypeToConfirm"), "/dev/sdc");
        var sent = Send(c, typed: true);
        c.Check("지우기", "그 디스크만", Text(sent), Text(sent) == "PUT /nodes/pve1/disks/wipedisk disk=/dev/sdc");
        c.Pump(1500);

        // ZFS — 같은 모델도 일련번호로 가려 고른다
        Click(c, "NodeDisks_TabZfs");
        Click(c, "NodeDisks_Create");
        c.WaitFor(() => Visible<CheckBox>(c).Any(b => $"{b.Content}".Contains("/dev/sdb")));
        Type(c, Field(c, "Table_Name"), "tank");
        var boxes = Visible<CheckBox>(c).Where(b => $"{b.Content}".StartsWith("/dev/")).ToList();
        c.Check("고르는 글", "같은 모델도 서로 다름", string.Join(" / ", boxes.Select(b => b.Content)),
            boxes.Count == 3 && boxes.Select(b => $"{b.Content}").Distinct().Count() == 3 && boxes.Exists(b => $"{b.Content}".Contains("WD-WCC7K0000002")));
        ClickAt(c, boxes[0]);
        ClickAt(c, boxes[1]);
        Combo(c, "NodeDisks_RaidLevel").SelectedIndex = 1;
        c.Pump(200);
        bool Differ() => Shows(c, L.T("Nh_DiskSizesDiffer"));
        var same = Differ();
        ClickAt(c, boxes[2]);
        c.Shot("disk-zfs");
        c.Check("크기가 다른 디스크", "같으면 조용하고, 다르면 알림", $"{same} → {Differ()}", !same && Differ());
        ClickAt(c, boxes[2]);
        sent = Send(c);
        c.Check("ZFS 만들기", "고른 디스크만", Text(sent), Text(sent) ==
            "POST /nodes/pve1/disks/zfs name=tank devices=/dev/sdb,/dev/sdd raidlevel=mirror compression=on ashift=12 add_storage=1");
        c.Pump(1500);

        // LVM — 하나만 고른다
        Click(c, "NodeDisks_TabLvm");
        Click(c, "NodeDisks_Create");
        c.WaitFor(() => Visible<ComboBox>(c).Any());
        var combo = Combo(c, "Table_Device");
        combo.SelectedIndex = 1;
        combo.IsDropDownOpen = true;
        c.Pump(300);
        c.Shot("disk-lvm-list");
        combo.IsDropDownOpen = false;
        c.Pump(300);
        c.Shot("disk-lvm");
        c.Check("하나 고르기", "일련번호까지", $"{combo.SelectionBoxItem}", $"{combo.SelectionBoxItem}".Contains("WD-WCC7K0000002"));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
    }

    /// <summary>표에서 첫 칸이 이 글자인 줄들의 칸 글자.</summary>
    internal static List<List<string>> RowTexts(CheckContext c, params string[] names)
    {
        var rows = Visible<DataGridRow>(c).Select(row => row.GetVisualDescendants().OfType<DataGridCell>()
            .Select(cell => string.Join(" ", Texts(cell))).ToList()).ToList();
        return [.. names.Select(name => rows.First(row => row[0] == name))];
    }

    internal static List<string> Texts(Control control) =>
        [.. control.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!)];
}
