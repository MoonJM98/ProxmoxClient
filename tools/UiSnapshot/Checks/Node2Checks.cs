using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Node;
using ProxmoxClient.UI.Views.Settings;
using ProxmoxClient.UI.Views.Shared;
using static UiSnapshot.Checks.NodeChecks;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     노드 관리에 더한 화면 — ZFS 풀 상세, 파티션, 업데이트 이력, 시간, CephFS 의 MDS, 스니펫, ACME 계정, 열지 못하는 파일, 권한이 적은 사용자.
///     환경 변수 ONLY=zfs 처럼 쉼표로 일부만 돌릴 수 있다.
/// </summary>
public static class Node2Checks
{
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Task>)[]
                 {
                     ("zfs", ZfsAsync), ("partitions", PartitionsAsync), ("apt", AptAsync), ("time", TimeAsync), ("cephfs", CephFsAsync),
                     ("snippets", SnippetsAsync), ("acme", AcmeAccountsAsync), ("files", BrokenFilesAsync), ("reader", ReaderAsync), ("root", RootOnlyAsync)
                 })
        {
            if (only is not null && !only.Contains(name)) continue;

            foreach (var notice in AppServices.Dialogs.Notices.ToList()) notice.Close();
            try
            {
                await check(c);
            }
            catch (Exception ex) // 한 묶음이 막혀도 나머지는 본다
            {
                c.Shot("stuck-" + name);
                Console.WriteLine(ex.StackTrace);
                c.Check(name, "끝까지 진행", $"{ex.GetType().Name}: {ex.Message}", false);
                for (var i = 0; i < 5 && AppServices.Dialogs.HandleBack(); i++) c.Pump(200);
            }

            await HomeAsync(c, home);
        }
    }

    // ---------------------------------------------------------------- ZFS 풀 상세

    private static async Task ZfsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Disks");
        Click(c, "NodeDisks_TabZfs");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "data"));
        c.Shot("zfs-list");
        c.Check("풀 목록의 상태", "고장 난 풀은 주의 색", string.Join(" · ", Levels(c, "Status_Online", "Tables_State_degraded")),
            Levels(c, "Status_Online", "Tables_State_degraded").SequenceEqual([StatusLevel.Good, StatusLevel.Warning]));

        OpenPool(c, "data");
        c.WaitFor(() => Visible<ZfsPoolView>(c).Any() && Shows(c, "mirror-1"));
        c.Shot("zfs-degraded");
        c.Check("풀 상세", "상태 · 마지막 점검 · 설명 · 권장 조치 · 데이터 오류", string.Join(" · ", TextBlocks(c).Select(t => t.Text).Take(12)),
            HasText(c, "Nd_ZfsScan") && Shows(c, "scrub repaired 1.50M") && Shows(c, "Sufficient replicas exist") && Shows(c, "Replace the faulted device")
            && Shows(c, "No known data errors") && Shows(c, $"{L.T("Tables_State_degraded")} (DEGRADED)"));

        var red = StatusChip.BrushOf(StatusLevel.Error);
        bool IsRed(string text) => TextBlocks(c).Where(t => t.Text?.Contains(text) == true).All(t => t.Foreground == red);
        c.Check("문제 있는 장치", "고장 난 디스크와 체크섬 오류가 있는 디스크, 그것이 든 미러만 위험색",
            $"…001 {IsRed("7K0000001")} · …002 {IsRed("7K0000002")} · mirror-0 {IsRed("mirror-0")} · mirror-1 {IsRed("mirror-1")} · sdi {IsRed("/dev/sdi")}",
            IsRed("7K0000001") && IsRed("7K0000002") && IsRed("mirror-0") && IsRed("too many errors") && !IsRed("mirror-1") && !IsRed("/dev/sdi"));
        var counts = TextBlocks(c).Select(t => t.Text).Where(t => t is "12" or "118" || t == L.T("Nd_ZfsCounts", 0, 0, 12)
            || t?.StartsWith(L.T("Nd_ZfsCounts", 3, 118, 0)) == true).ToList();
        c.Check("오류 수", "읽기·쓰기·체크섬", string.Join(" / ", counts), counts.Count == 2);
        double Left(string text) => TextBlocks(c).First(t => t.Text?.Contains(text) == true).TranslatePoint(default, c.Window)!.Value.X;
        c.Check("들여쓰기", "풀 < 미러 < 디스크", $"{Left("mirror-0") - Left("spares"):F0} · {Left("7K0000001") - Left("mirror-0"):F0}",
            Left("mirror-0") > Left("spares") && Left("7K0000001") > Left("mirror-0"));
        await BackAsync(c);

        c.Fake("zfs_fail=1");
        OpenPool(c, "tank");
        c.WaitFor(() => Visible<ZfsPoolView>(c).Any() && Shows(c, "zpool status"));
        c.Shot("zfs-fail");
        c.Check("읽지 못한 풀", "서버가 알린 까닭",
            string.Join(" · ", TextBlocks(c).Where(t => t.Foreground == StatusChip.BrushOf(StatusLevel.Error)).Select(t => t.Text)), Shows(c, "command 'zpool status -P tank' failed"));
        c.Fake("zfs_fail=0");
        await BackAsync(c);

        // 바꿀 권한이 없어도 볼 수 있다
        await BackAsync(c);
        await OpenNodeAsAsync(c, "pve1", "NodeTab_Disks", "Sys.Audit");
        Click(c, "NodeDisks_TabZfs");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "tank"));
        OpenPool(c, "tank");
        c.WaitFor(() => Visible<ZfsPoolView>(c).Any() && Shows(c, "nvme0n1p1"));
        c.Shot("zfs-online");
        c.Check("보기 권한만 있을 때", "상세가 열리고 붉은 줄이 없다", $"{Visible<ZfsPoolView>(c).Any()}", Shows(c, "nvme0n1p1") && !IsRed("nvme0n1p1") && !IsRed("tank"));
    }

    /// <summary>PC 는 두 번 눌러 바로, 휴대폰은 나머지 값(남은 용량·조각화)이 있는 시트에서.</summary>
    private static void OpenPool(CheckContext c, string name)
    {
        OpenRow(c, name);
        if (!c.Desktop) Click(c, "Nh_Details");
    }

    // ---------------------------------------------------------------- 파티션

    private static async Task PartitionsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Disks");
        c.WaitFor(() => Shows(c, "└ sda3"));
        c.Shot("partitions");
        string[] expected =
        [
            "/dev/nvme0n1", "└ nvme0n1p1", "└ nvme0n1p9", "/dev/sda", "└ sda1", "└ sda2", "└ sda3", "/dev/sdb", "/dev/sdc", "└ sdc1", "└ sdc2", "└ sdc10"
        ];
        var seen = Devices(c);
        ScrollTo(c, "/dev/sdc10");
        seen = [.. seen.Union(Devices(c))]; // 휴대폰에는 아홉 개쯤만 보인다
        c.Check("디스크 목록", "파티션은 디스크 아래에 번호 순서로", string.Join(", ", seen), seen.Take(expected.Length).SequenceEqual(expected));
        c.Check("파티션의 용도", "마운트됨 · OSD 번호 · DB", $"{Shows(c, "EFI")} {Shows(c, "osd.3")} {Shows(c, "DB")}",
            Shows(c, $"ext4 · {L.T("Nh_DiskMounted")}") && Shows(c, "LVM · osd.3 · osd.4") && Shows(c, "LVM · DB"));

        if (c.Desktop)
        {
            foreach (var (column, name) in new[] { ("Table_Size", "크기"), ("Table_Device", "장치"), ("Table_Usage", "용도") })
                for (var turn = 0; turn < 2; turn++)
                {
                    ClickAt(c, Visible<DataGridColumnHeader>(c).First(h => h.Content as string == L.T(column)));
                    var devices = Devices(c);
                    if (turn == 1 && column == "Table_Size") c.Shot("partitions-sorted");
                    var owner = "";
                    var isApart = false;
                    foreach (var device in devices)
                        if (device.StartsWith("└ ")) isApart |= !$"/dev/{device[2..]}".StartsWith(owner);
                        else owner = device;
                    c.Check($"{name}(으)로 정렬 {turn + 1}", "파티션이 제 디스크 바로 아래에", string.Join(", ", devices), devices.Count > 10 && !isApart
                        && string.Join(", ", devices).Contains("/dev/sdc, └ sdc1, └ sdc2, └ sdc10"));
                }
        }

        ScrollTo(c, "/dev/sda2");
        SelectRow(c, "└ sda2");
        if (c.Desktop)
        {
            c.Check("파티션을 고르면", "SMART·GPT 는 까닭과 함께 꺼지고 지우기는 된다",
                $"{SecurityChecks.WhyNot(c, "NodeDisks_Smart")} / {SecurityChecks.WhyNot(c, "NodeDisks_InitGpt")} / {SecurityChecks.WhyNot(c, "NodeDisks_Wipe")}",
                SecurityChecks.WhyNot(c, "NodeDisks_Smart") == L.T("Nd_SmartOfDisk") && SecurityChecks.WhyNot(c, "NodeDisks_InitGpt") == L.T("Nh_DiskInUse")
                && SecurityChecks.WhyNot(c, "NodeDisks_Wipe") is null);
        }
        else
        {
            c.Shot("partition-sheet");
            var buttons = Visible<Button>(c).Select(LabelOf).ToList();
            c.Check("파티션의 상세 시트", "지우기만 있고 SMART·GPT 는 없다", string.Join(" · ", buttons), buttons.Contains(L.T("NodeDisks_Wipe"))
                && !buttons.Contains(L.T("NodeDisks_Smart")) && !buttons.Contains(L.T("NodeDisks_InitGpt")));
            AppServices.Dialogs.HandleBack();
            c.Pump(300);
        }

        ScrollTo(c, "/dev/sdc1");
        SelectRow(c, "└ sdc1");
        TableAction(c, "NodeDisks_Wipe");
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
        c.Shot("partition-wipe");
        c.Check("파티션 지우기 창", "종류와 용도", "", Shows(c, $"{L.T("Table_Type")}: {L.T("Nd_Partition")}") && Shows(c, $"ext4 · {L.T("Nh_DiskMounted")}"));
        Type(c, Field(c, "Action_TypeToConfirm"), "/dev/sdc1");
        var sent = Text(Send(c, typed: true));
        c.Check("파티션 지우기", "그 파티션만", sent, sent == "PUT /nodes/pve1/disks/wipedisk disk=/dev/sdc1");
        c.WaitFor(() => HasText(c, "NodeDisks_WipeDone")); // 끝날 때까지 다른 작업은 받지 않는다

        // 디스크를 지우면 파티션도 함께 사라진다 — 무엇이 든 파티션인지 보인다
        ScrollTo(c, "/dev/sda");
        SelectRow(c, "/dev/sda");
        TableAction(c, "NodeDisks_Wipe");
        c.WaitFor(() => FieldOrNull(c, "Action_TypeToConfirm") is not null);
        c.Shot("disk-wipe-partitions");
        c.Check("디스크 지우기 창", "함께 사라질 파티션의 용도", "", Shows(c, $"{L.T("Nh_DiskPartitions")} (BIOS boot, EFI · {L.T("Nh_DiskMounted")}, LVM)"));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);

        // 비어 있는 파티션에도 저장소를 만들 수 있다
        c.Fake("free_part=1");
        Click(c, "NodeDisks_TabLvm");
        Click(c, "NodeDisks_Create");
        c.WaitFor(() => Visible<ComboBox>(c).Any());
        var choices = Combo(c, "Table_Device").Items.Select(i => $"{i}").ToList();
        c.Check("LVM 을 만들 장치", "비어 있는 파티션도, 파티션이라고 적어", string.Join(" / ", choices),
            choices.Exists(choice => choice.Contains($"/dev/sda4 · 100 GiB · {L.T("Nd_Partition")}")) && !choices.Exists(choice => choice.Contains("/dev/sda3")));
        c.Fake("free_part=0");
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
    }

    /// <summary>휴대폰의 카드 목록을 그 장치까지 내린다.</summary>
    private static void ScrollTo(CheckContext c, string device)
    {
        if (c.Desktop) return;

        var list = Visible<ListBox>(c).First(l => l.Classes.Contains("cards"));
        list.ScrollIntoView(list.Items.OfType<TableRow>().First(row => row.Source["devpath"] == device));
        c.Pump(300);
    }

    /// <summary>목록의 장치 이름을 보이는 차례로.</summary>
    private static List<string> Devices(CheckContext c)
    {
        return (c.Desktop ? Visible<DataGridRow>(c).Cast<Control>() : Visible<ListBoxItem>(c).Where(i => i.FindAncestorOfType<ListBox>()!.Classes.Contains("cards")))
            .OrderBy(row => row.TranslatePoint(default, c.Window)!.Value.Y).Select(row => Texts(row)[0]).ToList();
    }

    // ---------------------------------------------------------------- 업데이트와 apt 이력

    private static async Task AptAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Updates");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "libc6"));
        c.Shot("updates-origin");
        if (c.Desktop) c.Check("업데이트의 출처", "Proxmox · Debian", string.Join(" / ", RowTexts(c, "pve-manager", "libc6").Select(r => r[4])),
            RowTexts(c, "pve-manager", "libc6").Select(r => r[4]).SequenceEqual(["Proxmox", "Debian"]));
        TableAction(c, "Nd_CopyList");
        var copied = await Copied(c);
        c.Check("목록 복사", "패키지마다 지금 → 새 버전", copied.Replace("\n", " / "),
            copied == $"pve-manager 9.0.10 → 9.0.11\nqemu-server 9.0.2 → 9.0.3\nlibc6 2.41-1 → 2.41-2\nproxmox-kernel-6.17.4-1-pve-signed {L.T("Nh_NewPackage", "6.17.4-1")}");
        c.Check("9.0 서버", "이력과 모든 변경 기록이 없다", string.Join(" · ", SubTabNames(c)), !SubTabNames(c).Contains(L.T("Nd_AptHistory")) && !Offers(c, "Nd_AllChangelogs"));
        await BackAsync(c);

        await SetVersionAsync(c, "9.3.1");
        await OpenNodeAsync(c, "pve1", "NodeTab_Updates");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "libc6"));
        c.Shot("updates-9.3");
        c.Fake("changelogs_fail=1");
        TableAction(c, "Nd_AllChangelogs");
        c.WaitFor(() => Shows(c, "Temporary failure"));
        c.Shot("changelogs-fail");
        c.Check("변경 기록을 받지 못하면", "서버가 알린 까닭", "", Shows(c, "could not download changelogs: Temporary failure resolving"));
        c.Fake("changelogs_fail=0");
        ClickAt(c, Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T("MainWindow_03") || LabelOf(b) == L.T("MainWindow_03")));
        c.WaitFor(() => LogText(c).Length > 5);
        c.Pump(300);
        c.Shot("changelogs");
        var log = LogText(c);
        c.Check("모든 변경 기록", "맨 위부터, 패키지마다 버전과 기록", string.Join(" / ", log.Where(line => line.Length > 0).Take(4)),
            log[0] == "■ pve-manager  9.0.10 → 9.0.11" && log.Contains("  * ui: apt history: show the terminal output") && log.Contains("■ libc6  2.41-1 → 2.41-2")
            && log.Contains($"■ proxmox-kernel-6.17.4-1-pve-signed  6.17.4-1 ({L.T("Nd_AptInstall")})") && log.Contains(L.T("Nd_ChangelogUnlisted"))
            && Visible<LogLine>(c).Any(line => line.Text == log[0]));
        await BackAsync(c);

        ClickAt(c, SubTab(c, "Nd_AptHistory"));
        c.WaitFor(() => Shows(c, "dist-upgrade"));
        c.Pump(300);
        c.Shot("history");
        string[] states = [L.T("TaskStatus_Running"), L.T("TaskStatus_Ok"), L.T("TaskStatus_Failed"), L.T("TaskStatus_Aborted")];
        c.Check("이력의 상태", "진행 중 · 완료 · 실패 · 중단됨", string.Join(" · ", states.Where(state => TextBlocks(c).Any(t => t.Text == state))),
            states.All(state => TextBlocks(c).Any(t => t.Text == state)));
        var changes = $"{L.T("NodeApt_Upgrade")} 4 · {L.T("Nd_AptInstall")} 1";
        c.Check("언제·누가·무엇을", "alice 가 업그레이드 4 · 설치 1", "", Shows(c, "alice") && Shows(c, changes) && (!c.Desktop || Shows(c, "pve-manager, qemu-server, ceph-base")));

        var filter = Visible<TextBox>(c).First();
        Type(c, filter, "nut-client");
        c.Pump(200);
        c.Check("패키지 이름으로 찾기", "그 패키지가 바뀐 두 건", string.Join(" / ", Listed(c)), Listed(c).Count == 2);
        OpenRow(c, TextBlocks(c).Last(t => t.Text?.Contains("apt install nut-client") == true).Text!);
        c.WaitFor(() => HasText(c, "Nd_AptOutput"));
        c.Pump(300);
        c.Shot("history-failed");
        c.Check("실패한 실행", "위에 까닭", Notice(c), Notice(c).StartsWith("Sub-process /usr/bin/dpkg"));
        await BackAsync(c);
        Type(c, Visible<TextBox>(c).First(), "alice");
        c.Pump(200);
        OpenRow(c, TextBlocks(c).Last(t => t.Text?.Contains("dist-upgrade") == true).Text!);
        c.WaitFor(() => Shows(c, "ceph-common"));
        c.Pump(300);
        c.Shot("history-packages");
        var packages = c.Desktop
            ? RowTexts(c, "pve-manager", "proxmox-kernel-6.17.4-1-pve-signed").Select(row => string.Join(" | ", row.Take(4))).ToList()
            : [CardText(c, "pve-manager"), CardText(c, "proxmox-kernel-6.17.4-1-pve-signed")];
        c.Check("그때 바뀐 패키지", "이전 버전 → 새 버전", string.Join(" / ", packages), packages.SequenceEqual(c.Desktop
            ? [$"pve-manager | {L.T("NodeApt_Upgrade")} | 9.3.0 | 9.3.1", $"proxmox-kernel-6.17.4-1-pve-signed | {L.T("Nd_AptInstall")} |  | 6.17.4-1"]
            : [$"pve-manager {L.T("NodeApt_Upgrade")} · 9.3.0 → 9.3.1", $"proxmox-kernel-6.17.4-1-pve-signed {L.T("Nd_AptInstall")} · 6.17.4-1"]));
        TableAction(c, "Nd_CopyList");
        copied = await Copied(c);
        c.Check("이력의 목록 복사", "패키지마다 버전과 한 일", copied.Replace("\n", " / "), copied.Split('\n').Length == 5
            && copied.Contains("qemu-server 9.1.4 → 9.1.6") && copied.EndsWith($"proxmox-kernel-6.17.4-1-pve-signed 6.17.4-1 ({L.T("Nd_AptInstall")})"));

        TableAction(c, "NodeApt_Changelog");
        c.WaitFor(() => LogText(c).Length > 5);
        c.Shot("history-changelog");
        c.Check("그때의 변경 기록", "한 원본에서 나온 패키지는 함께, 받지 못한 것은 까닭", "", LogText(c).Contains("■ ceph-base, ceph-common  19.2.3-pve1 → 19.2.3-pve2")
            && LogText(c).Contains("changelog for ceph could not be downloaded: 404 Not Found"));
        await BackAsync(c);
        TableAction(c, "Nd_AptOutput");
        c.WaitFor(() => LogText(c).Length > 5);
        c.Shot("history-output");
        c.Check("화면 출력", "그때 나온 글", LogText(c)[0], LogText(c)[0] == "Log started: apt-get dist-upgrade" && LogText(c).Contains("Setting up qemu-server (9.1.6) ..."));
        await BackAsync(c);
        await BackAsync(c);
        await BackAsync(c);

        // 로그를 볼 권한이 없으면 화면 출력을 볼 수 없다
        await OpenNodeAsAsync(c, "pve1", "NodeTab_Updates", "Sys.Audit");
        ClickAt(c, SubTab(c, "Nd_AptHistory"));
        c.WaitFor(() => Shows(c, "nut-client"));
        OpenRow(c, TextBlocks(c).Last(t => t.Text?.Contains("apt purge") == true).Text!);
        c.WaitFor(() => Offers(c, "NodeApt_Changelog"));
        c.Check("Sys.Audit 만 있으면", "변경 기록은 있고 화면 출력은 없다", "", Offers(c, "NodeApt_Changelog") && !Offers(c, "Nd_AptOutput"));
        await SetVersionAsync(c, "9.0.10");
    }

    // ---------------------------------------------------------------- 시간

    private static async Task TimeAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "NodeTab_Time");
        c.WaitFor(() => Shows(c, "Asia/Seoul"));
        c.Shot("time");
        var (server, _) = Clocks(c);
        c.Check("서버 시각", "서울 시간대의 지금 · 1초 안", $"{server:u} · {HasText(c, "Nd_TimeSame")}", HasText(c, "Nd_TimeSame") && server.Offset == TimeSpan.FromHours(9)
            && Math.Abs((server - DateTimeOffset.UtcNow).TotalSeconds) < 3 && Notice(c).Length == 0);
        TablesChecks.RunTimers(c, 2500);
        c.Check("시각이 흐른다", "2.5초 뒤에는 2~4초 뒤", $"{(Clocks(c).Server - server).TotalSeconds}", (Clocks(c).Server - server).TotalSeconds is >= 2 and <= 4);
        await BackAsync(c);

        foreach (var (skew, key) in new[] { (20, "Nd_ServerAhead"), (90, "Nd_ServerAhead"), (-600, "Nd_ServerBehind") })
        {
            c.Fake("time_skew=" + skew);
            await OpenNodeAsync(c, "pve1", "NodeTab_Time");
            c.WaitFor(() => Difference().Length > 0);
            c.Shot($"time-{skew}");
            var clocks = Clocks(c);
            c.Check($"서버가 {skew}초 어긋나면", "30초 넘으면 주의", $"{Difference()} / {Notice(c)}", Difference().Length > 0 && Notice(c).Length > 0 == Math.Abs(skew) > 30
                && Math.Abs((clocks.Server - clocks.Device).TotalSeconds - skew) <= 2);
            await BackAsync(c);

            // 서버가 초 단위로만 알려 주므로 1초는 다를 수 있다
            string Difference() => Enumerable.Range(Math.Abs(skew) - 1, 3).Select(s => L.T(key, Format.Duration(TimeSpan.FromSeconds(s)))).FirstOrDefault(t => Shows(c, t)) ?? string.Empty;
        }

        c.Fake("time_skew=0");
        await OpenNodeAsync(c, "pve1", "NodeTab_Time");
        c.WaitFor(() => Shows(c, "Asia/Seoul"));
        Click(c, "Nd_ChangeTimezone");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        Type(c, Field(c, "NodeTime_Timezone"), "Seul");
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("timezone-unknown");
        c.Check("목록에 없는 시간대", "칸 아래에 알리고 보내지 않음", SheetError(c), SheetError(c) == L.T("Nd_UnknownTimezone"));
        var found = PickFrom(c, "NodeTime_Timezone", "America/New_York", "timezone", "new york");
        c.Check("시간대 찾기", "도시 이름으로(띄어 써도)", found, found == "America/New_York");
        var sent = Text(Send(c));
        c.WaitFor(() => Shows(c, "America/New_York"));
        c.Pump(300);
        c.Shot("timezone-changed");
        var newYork = Clocks(c).Server;
        c.Check("시간대 바꾸기", "고른 것만 보내고, 서버 시각이 그 시간대로", $"{sent} · {newYork:u}", sent == "PUT /nodes/pve1/time timezone=America/New_York"
            && newYork.Offset == TimeZoneInfo.FindSystemTimeZoneById("America/New_York").GetUtcOffset(DateTime.UtcNow) && Math.Abs((newYork - DateTimeOffset.UtcNow).TotalSeconds) < 3);
        await BackAsync(c);

        await OpenNodeAsAsync(c, "pve1", "NodeTab_Time", "Sys.Audit");
        c.WaitFor(() => Shows(c, "America/New_York"));
        c.Shot("time-reader");
        c.Check("보기 권한만", "시각은 보이고, 바꾸는 단추는 까닭을 알리며 꺼짐", WhyOff(c, "Nd_ChangeTimezone"), Shows(c, "UTC-") && WhyOff(c, "Nd_ChangeTimezone") == Needs("Sys.Modify"));
    }

    private static (DateTimeOffset Server, DateTimeOffset Device) Clocks(CheckContext c)
    {
        var times = TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains(" UTC") == true)
            .Select(t => DateTimeOffset.ParseExact(t!, "yyyy-MM-dd HH:mm:ss 'UTC'zzz", null)).ToList();
        return (times[0], times[1]);
    }

    // ---------------------------------------------------------------- CephFS 의 MDS

    private static async Task CephFsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        OpenCephFs();
        c.Shot("cephfs");
        c.Check("대기 중인 MDS 가 있으면", "CephFS 를 만들 수 있고 안내는 없다", $"{SecurityChecks.WhyNot(c, "CephTab_CreateFs") ?? "켜짐"} · {Notice(c)}",
            SecurityChecks.WhyNot(c, "CephTab_CreateFs") is null && Notice(c).Length == 0);

        OpenMds();
        c.Shot("mds");
        c.Check("MDS 목록", "노드 · 상태 · 맡은 CephFS · 주소", string.Join(" / ", MdsRows()), MdsRows() is [var first, var second]
            && first.StartsWith(c.Desktop ? $"pve1 pve1 {L.T("Tables_State_active")} cephfs 192.168.10.11" : $"pve1 {L.T("Tables_State_active")} pve1 · CephFS cephfs")
            && second.Contains("pve2") && second.Contains(L.T("Tables_State_standby")) && !second.Contains("cephfs"));

        Act("pve2", "NodeServices_Stop");
        var sent = Confirmed();
        WaitRow("pve2", "Status_Stopped");
        c.Shot("mds-stopped");
        c.Check("대기 MDS 중지", "그 노드에 요청하고 상태가 바뀐다", $"{sent} · {string.Join(" / ", MdsRows())}", sent == "POST /nodes/pve2/ceph/stop service=mds.pve2");
        Pick("pve2");
        c.Check("멈춘 MDS", "시작만 할 수 있다", $"시작 {Can("NodeServices_Start")} · 중지 {Can("NodeServices_Stop")} · 재시작 {Can("NodeServices_Restart")}",
            Can("NodeServices_Start") && !Can("NodeServices_Stop") && !Can("NodeServices_Restart"));
        Unpick();

        OpenFileSystems();
        c.WaitFor(() => Notice(c).Length > 0);
        c.Shot("cephfs-no-standby");
        var why = SecurityChecks.WhyNot(c, "CephTab_CreateFs");
        c.Check("대기 중인 MDS 가 없으면", "[CephFS 만들기]가 꺼지고 까닭과 [MDS 만들기]가 보인다", $"{why} / {Notice(c)}",
            why == L.T("Nd_MdsNeeded") && Notice(c) == why && HasButton(c, "CephTab_CreateMds"));

        ClickAt(c, Visible<NoticeBar>(c).First().GetVisualDescendants().OfType<Button>().Single());
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        var suggested = Field(c, "Table_Name").Text;
        PickNode("pve2");
        var followed = Field(c, "Table_Name").Text;
        c.Check("MDS 이름", "쓰지 않은 이름을 권하고, 노드를 바꾸면 따라간다", $"{suggested} → {followed}", suggested == "pve1-2" && followed == "pve2-2");
        var problems = new[] { "pve2", "2nd", "mds-", "mds_b" }.Select(name =>
        {
            Type(c, Field(c, "Table_Name"), name);
            Click(c, "Common_Ok");
            c.Pump(200);
            return SheetError(c);
        }).ToList();
        c.Shot("mds-create");
        c.Check("쓸 수 없는 이름", "칸 아래에 알리고 보내지 않음", string.Join(" / ", problems), problems.SequenceEqual(
            [L.T("Nd_MdsNameUsed"), L.T("Nd_MdsNameBad"), L.T("Nd_MdsNameBad"), L.T("Nd_MdsNameBad")]));
        Type(c, Field(c, "Table_Name"), "mds-b");
        PickNode("pve1");
        PickNode("pve2");
        c.Check("직접 적은 이름", "노드를 바꿔도 남는다", Field(c, "Table_Name").Text ?? "", Field(c, "Table_Name").Text == "mds-b");
        sent = Text(Send(c));
        c.WaitFor(() => Notice(c).Length == 0);
        c.Check("MDS 만들기", "고른 노드에 적은 이름으로, 안내가 걷힌다", sent, sent == "POST /nodes/pve2/ceph/mds/mds-b" && SecurityChecks.WhyNot(c, "CephTab_CreateFs") is null);

        Click(c, "CephTab_CreateFs");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        Type(c, Field(c, "Table_Name"), "archive");
        sent = Text(Send(c));
        c.WaitFor(() => Shows(c, "archive_metadata") && Notice(c).Length > 0);
        c.Check("CephFS 만들기", "대기하던 MDS 가 맡고, 다시 만들 수 없게 된다", $"{sent} · {Notice(c)}",
            sent == "POST /nodes/pve1/ceph/fs/archive pg_num=128 add-storage=1" && SecurityChecks.WhyNot(c, "CephTab_CreateFs") is { Length: > 0 });

        c.Fake("ceph_unsafe=1");
        OpenMds();
        c.WaitFor(() => MdsRows().Any(row => row.Contains("mds-b") && row.Contains("archive")));
        Act("mds-b", "NodeServices_Stop");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("mds-unsafe");
        c.Check("일하는 MDS 중지", "Ceph 이 말리면 까닭과 위험 단추", AppServices.Dialogs.Current!.Message.Replace('\n', ' '), AppServices.Dialogs.Current.IsDestructive);
        AppServices.Dialogs.HandleBack();
        c.Fake("ceph_unsafe=0");
        c.Pump(300);

        Act("mds-b", "Action_Delete");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        Type(c, Visible<TextBox>(c).Last(), "mds-b");
        sent = Text(Send(c, typed: true));
        c.WaitFor(() => MdsRows().All(row => !row.Contains("mds-b")));
        c.Check("MDS 삭제", "이름을 적어야 그 노드에 요청한다", $"{sent} · {string.Join(" / ", MdsRows())}", sent == "DELETE /nodes/pve2/ceph/mds/mds-b" && MdsRows().Count == 2);

        Act("pve2", "NodeServices_Start");
        sent = Confirmed();
        WaitRow("pve2", "Tables_State_active");
        c.Check("MDS 시작", "맡을 사람이 없던 CephFS 를 이어받는다", $"{sent} · {string.Join(" / ", MdsRows())}", sent == "POST /nodes/pve2/ceph/start service=mds.pve2");
        await BackAsync(c);

        c.Fake("mds_fail=1");
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        OpenCephFs();
        c.Check("MDS 목록을 못 읽으면", "CephFS 만들기를 막지 않는다", $"{SecurityChecks.WhyNot(c, "CephTab_CreateFs") ?? "켜짐"}",
            SecurityChecks.WhyNot(c, "CephTab_CreateFs") is null && Notice(c).Length == 0);
        await BackAsync(c);
        c.Fake("mds_fail=0");

        await OpenNodeAsAsync(c, "pve1", "DcTab_Ceph", "Sys.Audit");
        OpenCephFs();
        OpenMds();
        c.Check("보기 권한만", "목록은 보이고, 바꾸는 단추는 까닭을 알리며 꺼진다", $"{string.Join(" / ", MdsRows())} · {WhyOff(c, "CephTab_CreateMds")}",
            MdsRows().Count == 2 && WhyOff(c, "CephTab_CreateMds") == Needs("Sys.Modify"));

        void OpenCephFs()
        {
            Click(c, "CephTab_CephFs");
            c.WaitFor(() => Shows(c, "cephfs_metadata"));
            c.Pump(500);
        }

        void OpenMds()
        {
            if (!c.Desktop) Click(c, "Nd_Mds");
            c.WaitFor(() => MdsRows().Count > 1);
            c.Pump(300);
        }

        void OpenFileSystems()
        {
            if (!c.Desktop) Click(c, "NodeDisks_FileSystem");
        }

        // PC 는 파일 시스템 표와 한 화면에 있다 — MDS 표는 아래쪽
        List<string> MdsRows() => Listed(c).Where(row => !c.Desktop || row.Contains("192.168.10.")).Order().ToList();
        void WaitRow(string name, string stateKey) => c.WaitFor(() => MdsRows().Any(row => row.StartsWith(name) && row.Contains(L.T(stateKey))));
        void Pick(string name)
        {
            c.WaitFor(() => Visible<TableTab>(c).Last().IsEffectivelyEnabled);
            ClickAt(c, TextBlocks(c).Last(t => t.Text == name && (t.FindAncestorOfType<DataGridRow>() ?? (Control?)t.FindAncestorOfType<ListBoxItem>()) is not null));
            c.Pump(300);
        }

        Button? RowButton(string key) => Visible<Button>(c).LastOrDefault(b => LabelOf(b) == L.T(key));
        bool Can(string key) => RowButton(key)?.IsEffectivelyEnabled == true;
        void Unpick()
        {
            if (!c.Desktop) AppServices.Dialogs.HandleBack();
            c.Pump(300);
        }

        void Act(string name, string key)
        {
            Pick(name);
            ClearRequests(c);
            ClickAt(c, RowButton(key)!);
        }

        string Confirmed()
        {
            Confirm(c);
            c.WaitFor(() => Requests(c).Count > 0);
            return Text(Requests(c).Single());
        }

        void PickNode(string node)
        {
            var combo = Combo(c, "Table_Node");
            combo.SelectedItem = combo.Items.Cast<string>().First(label => label.StartsWith(node));
            c.Pump(300);
        }
    }

    // ---------------------------------------------------------------- 권한이 적은 사용자

    /// <summary>바꾸는 단추는 말없이 사라지지 않고, 모자란 권한을 알리며 꺼져 있다.</summary>
    private static async Task ReaderAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        var misnamed = new List<string>();
        foreach (var (tab, sub, button) in new (string, string?, string)[]
                 {
                     ("NodeTab_Notes", null, "Action_Edit"), ("NodeTab_Network", null, "NodeNetwork_AddBridge"), ("NodeTab_Dns", null, "Action_Edit"),
                     ("NodeTab_Hosts", null, "Common_Save"), ("NodeTab_Certificates", null, "NodeCert_Upload"),
                     ("NodeTab_Subscription", null, "NodeSubscription_Upload"), ("NodeTab_Disks", "NodeDisks_TabLvm", "NodeDisks_Create"),
                     ("DcTab_Ceph", "CephTab_Pools", "Action_Add"), ("DcTab_Ceph", "CephTab_Monitors", "CephTab_CreateMon"),
                     ("DcTab_Ceph", "CephTab_CephFs", "CephTab_CreateFs"), ("DcTab_Ceph", "CephFlags_Tab", "CephFlags_Change")
                 })
        {
            await OpenNodeAsAsync(c, "pve1", tab, "Sys.Audit");
            c.Pump(500);
            if (sub is not null) Click(c, sub);
            c.Pump(800);
            c.Shot($"reader-{tab}-{sub}");
            var name = sub is null ? L.T(tab) : $"{L.T(tab)} · {L.T(sub)}";
            c.Check(name, $"[{L.T(button)}] 은(는) 모자란 권한을 알리며 꺼짐", WhyOff(c, button), WhyOff(c, button) == Needs("Sys.Modify"));
            misnamed.AddRange(SpokenAsReason(c).Select(control => $"{name}: {LabelOf(control)}"));
            await HomeAsync(c, home);
        }

        c.Check("화면 낭독기", "꺼진 단추도 까닭이 아니라 제 이름으로 읽힘", string.Join(" / ", misnamed), misnamed.Count == 0);

        // 노드 옵션 — 줄을 골라 고친다
        await OpenNodeAsAsync(c, "pve1", "GuestTab_Options", "Sys.Audit");
        SelectRow(c, L.T("NodeOptions_WakeOnLan"));
        c.Pump(500);
        c.Shot("reader-options");
        c.Check(L.T("GuestTab_Options"), "[편집] 은 모자란 권한을 알리며 꺼짐", WhyOff(c, "ServerManagerWindow_03"), WhyOff(c, "ServerManagerWindow_03") == Needs("Sys.Modify"));
        if (!c.Desktop) AppServices.Dialogs.HandleBack();
        c.Pump(300);
    }

    /// <summary>서버가 root@pam 에게만 맡기는 일 — 관리자 역할로도 거절되므로 그 이름을 알리며 꺼 둔다.</summary>
    private static async Task RootOnlyAsync(CheckContext c)
    {
        await Guest2Checks.LoginAsAsync(c, "alice@pve");
        await OpenNodeAsync(c, "pve1", "NodeTab_Disks");
        SelectRow(c, "/dev/sdb");
        c.Pump(300);
        c.Shot("root-disks");
        c.Check("다른 관리자 — 디스크 지우기", "root@pam 이 필요하다고 알리며 꺼짐", $"{WhyOff(c, "NodeDisks_Wipe")} · GPT {WhyOff(c, "NodeDisks_InitGpt")}",
            WhyOff(c, "NodeDisks_Wipe") == Needs("root@pam") && WhyOff(c, "NodeDisks_InitGpt") != Needs("root@pam"));
        if (!c.Desktop) AppServices.Dialogs.HandleBack();
        c.Pump(300);
        await BackAsync(c);
        if (!c.Desktop) await BackAsync(c);

        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        Click(c, "CephTab_Osd");
        c.Pump(800);
        c.Shot("root-osd");
        c.Check("다른 관리자 — OSD 만들기", "root@pam 이 필요하다고 알리며 꺼짐", WhyOff(c, "CephTab_CreateOsd"), WhyOff(c, "CephTab_CreateOsd") == Needs("root@pam"));
        await Guest2Checks.LoginAsAsync(c, "root@pam");
    }

    // ---------------------------------------------------------------- 스니펫

    private static async Task SnippetsAsync(CheckContext c)
    {
        await c.Wait(AppServices.Navigator.PushViewAsync("창", FeatureRegistry.Storage!(c.Session, c.Cluster.Storages.First(s => s.Storage == "local"))));
        c.Pump(500);
        var tabs = Visible<ListBox>(c).First(list => list.Classes.Contains("nav")).Items.OfType<ListBoxItem>().Select(item => item.Tag).OfType<NavTab>().Select(tab => L.T(tab.LabelKey)).ToList();
        c.Check("스니펫을 담지 않는 저장소", "탭이 없다", string.Join(" · ", tabs), tabs.Contains(L.T("StorageContent_Iso")) && !tabs.Contains(L.T("StorageContent_snippets")));
        await BackAsync(c);

        c.Fake("node=pve1&storage=files&type=dir&content=iso,snippets", "storage");
        foreach (var name in new[] { "web-init.yaml", "gpu-hook.pl" })
            c.Fake($"volid=files:snippets/{name}&content=snippets&format=snippet&size=812&ctime={DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 86400}", "volume");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenStorageAsync(c, "files", "StorageContent_snippets");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "web-init.yaml"));
        c.Shot("snippets");
        c.Check("스니펫 목록", "파일과 크기, 올릴 수 없다는 안내", string.Join(" / ", Listed(c)), Listed(c).Count == 2 && HasText(c, "Nd_SnippetsHint") && !HasButton(c, "StorageUpload_Button"));

        ClearRequests(c);
        SelectRow(c, "web-init.yaml");
        Click(c, "Action_Delete");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("snippet-delete");
        var asked = AppServices.Dialogs.Current!.Message;
        Confirm(c);
        c.WaitFor(() => Listed(c).Count == 1);
        var sent = string.Join(", ", Requests(c).Select(Text));
        c.Check("스니펫 삭제", "쓰는 게스트가 시작하지 못한다고 알리고, 확인하면 지운다", $"{asked} → {sent}",
            asked == L.T("Nd_DeleteSnippet", "files:snippets/web-init.yaml") && sent == "DELETE /nodes/pve1/storage/files/content/files:snippets/web-init.yaml");
    }

    // ---------------------------------------------------------------- ACME 계정

    private static async Task AcmeAccountsAsync(CheckContext c)
    {
        const string privateCa = "https://ca.example.com/acme/acme/directory", keyCa = "https://eab.example.com/directory";
        await OpenDatacenterAsync(c, "DcTab_Acme");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "default"));

        OpenRegister();
        c.Shot("acme-register");
        c.Check("계정 이름", "default 가 이미 있으면 비워 둔다", Field(c, "Table_Name").Text ?? "", string.IsNullOrEmpty(Field(c, "Table_Name").Text) && FieldOrNull(c, "Nd_AcmeUrl") is null);
        Fill("default", "Nd_AcmeCustom", "ca.example.com", "admin");
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("acme-custom");
        c.Check("쓸 수 없는 이름·이메일·주소", "칸 아래에 알리고 넘어가지 않음", Problems(c),
            HasText(c, "Nd_AcmeNameUsed") && HasText(c, "DcOpt_BadEmail") && HasText(c, "StorageDownload_UrlInvalid"));
        Fill("회사", null, privateCa);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Check("서버가 받지 않는 이름", "규칙을 알린다", Problems(c), Problems(c) == L.T("Nd_AcmeNameBad"));
        Fill("corp", null, "https://nowhere.example.com/directory");
        Click(c, "Common_Ok");
        c.WaitFor(() => Shows(c, "Name or service not known"));
        c.Check("닿지 않는 인증 기관", "까닭이 보이고 적은 값이 남는다", Problems(c), Field(c, "Table_Name").Text == "corp" && Field(c, "Nd_AcmeUrl").Text == "https://nowhere.example.com/directory");

        Fill("corp", null, privateCa);
        Click(c, "Common_Ok");
        c.WaitFor(() => HasText(c, "Nd_AcmeEab"));
        c.Shot("acme-private");
        c.Check("약관이 없는 사설 기관", "주소와 외부 계정 키 칸만", "", Shows(c, privateCa) && !HasText(c, "Nd_AcmeTerms") && !HasText(c, "DcAcme_AcceptTos") && HasText(c, "Nd_AcmeEabOptional"));
        Type(c, Field(c, "Nd_AcmeEabKid"), "kid-1");
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Check("키 ID 만 적으면", "알리고 보내지 않음", Problems(c), HasText(c, "Nd_AcmeEabBoth"));
        Field(c, "Nd_AcmeEabKid").Clear();
        var sent = Text(Send(c));
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "corp"));
        c.Check("사설 기관에 등록", "적은 주소를 보내고, 없는 약관과 키는 보내지 않음", sent, sent == $"POST /cluster/acme/account name=corp contact=admin@example.com directory={privateCa}");

        OpenRegister();
        Fill("keyed", "Nd_AcmeCustom", keyCa);
        Click(c, "Common_Ok");
        c.WaitFor(() => HasText(c, "Nd_AcmeTerms"));
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("acme-eab");
        c.Check("키가 있어야 하는 기관", "약관 주소와 [열기]·[복사], 키는 꼭 적어야 한다", Problems(c),
            Field(c, "Nd_AcmeTerms") is { Text: "https://eab.example.com/terms", IsReadOnly: true } && HasButton(c, "TableTab_Open") && HasText(c, "Nd_AcmeEabNeeded")
            && HasText(c, "FormDialog_Required", L.T("Nd_AcmeEabKid")) && HasText(c, "FormDialog_Required", L.T("Nd_AcmeEabKey")));
        Click(c, "Common_Copy");
        var copied = await Copied(c);
        c.Check("약관 주소 복사", "그대로", copied, copied == "https://eab.example.com/terms");
        Click(c, "TableTab_Open");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Check("약관 열기", "브라우저를 띄운다(여기서는 띄울 수 없어 주소를 알린다)", AppServices.Dialogs.Current!.Message.Replace('\n', ' '),
            AppServices.Dialogs.Current.Message == L.T("Mb_OpenLinkFailed", "https://eab.example.com/terms"));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        Type(c, Field(c, "Nd_AcmeEabKid"), "kid-1");
        Type(c, Field(c, "Nd_AcmeEabKey"), "c2VjcmV0");
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Check("동의하지 않으면", "보내지 않음", Problems(c), HasText(c, "DcAcme_TosRequired"));
        ClickAt(c, Visible<CheckBox>(c).Single(box => box.Content as string == L.T("DcAcme_AcceptTos")));
        sent = Text(Send(c));
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "keyed"));
        c.Check("키로 등록", "동의한 약관과 키를 보낸다", sent,
            sent == $"POST /cluster/acme/account name=keyed contact=admin@example.com directory={keyCa} tos_url=https://eab.example.com/terms eab-kid=kid-1 eab-hmac-key=c2VjcmV0");

        OpenRegister();
        Fill("public", null, null);
        Click(c, "Common_Ok");
        c.WaitFor(() => HasText(c, "Nd_AcmeTerms"));
        c.Shot("acme-terms");
        c.Check("널리 알려진 기관", "약관만 묻고 외부 계정 키는 묻지 않는다", Field(c, "Nd_AcmeTerms").Text ?? "", !HasText(c, "Nd_AcmeEab"));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);

        SelectRow(c, "default");
        TableAction(c, "DcAcme_ViewAccount");
        c.WaitFor(() => HasText(c, "Nd_AcmeLocation"));
        c.Shot("acme-account");
        c.Check("계정 보기", "이메일 · 상태 · 만든 시각 · 인증 기관 · 약관을 이름 붙여", string.Join(" · ", TextBlocks(c).Select(t => t.Text).SkipWhile(t => t != "default").Take(16)),
            Shows(c, "admin@example.com, ops@example.com") && HasText(c, "Nd_AcmeValid") && Shows(c, "2026-03-02") && Shows(c, "Let's Encrypt V2")
            && Shows(c, "LE-SA-v1.5.pdf") && !TextBlocks(c).Any(t => t.Text?.Contains('{') == true || t.Text?.Contains("mailto") == true));
        ClickAt(c, TextBlocks(c).First(t => t.Text?.Contains("LE-SA-v1.5.pdf") == true).FindAncestorOfType<Button>()!);
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Check("계정의 약관 열기", "주소를 누르면 연다", AppServices.Dialogs.Current!.Message.Replace('\n', ' '), AppServices.Dialogs.Current.Message.Contains("LE-SA-v1.5.pdf"));
        AppServices.Dialogs.HandleBack();
        c.Check("사람이 읽지 않는 주소", "누르는 글이 아니다", "", TextBlocks(c).Where(t => t.Text?.StartsWith("https://acme-v02", StringComparison.Ordinal) == true)
            .All(t => t.FindAncestorOfType<Button>() is null));
        await BackAsync(c);

        TableAction(c, "DcAcme_DirectoryMeta");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        Click(c, "Common_Ok");
        c.WaitFor(() => HasText(c, "Nd_AcmeCaa"));
        c.Shot("acme-directory");
        c.Check("인증 기관 정보", "약관 · 웹사이트 · CAA 이름", string.Join(" · ", TextBlocks(c).Select(t => t.Text).SkipWhile(t => t != L.T("Nd_AcmeUrl")).Take(8)),
            Shows(c, "LE-SA-v1.5.pdf") && Shows(c, "https://letsencrypt.org") && TextBlocks(c).Any(t => t.Text == "letsencrypt.org") && !HasText(c, "Nd_AcmeEab"));
        await BackAsync(c);

        await SetVersionAsync(c, "8.0.4");
        OpenRegister();
        Fill("old", "Nd_AcmeCustom", privateCa);
        Click(c, "Common_Ok");
        c.WaitFor(() => HasText(c, "Nd_AcmeTerms"));
        c.Check("8.0 서버", "약관만 물을 수 있어 외부 계정 키 칸이 없다", Field(c, "Nd_AcmeTerms").Text ?? "", !HasText(c, "Nd_AcmeEab"));
        AppServices.Dialogs.HandleBack();
        c.Pump(300);
        await SetVersionAsync(c, "9.0.10");

        void OpenRegister()
        {
            TableAction(c, "DcAcme_Register");
            c.WaitFor(() => FieldOrNull(c, "Table_Email") is not null);
        }

        void Fill(string name, string? directoryKey, string? url, string email = "admin@example.com")
        {
            Type(c, Field(c, "Table_Name"), name);
            Type(c, Field(c, "Table_Email"), email);
            if (directoryKey is not null) Combo(c, "DcAcme_Directory").SelectedItem = L.T(directoryKey);
            c.Pump(200);
            if (url is not null) Type(c, Field(c, "Nd_AcmeUrl"), url);
        }
    }

    // ---------------------------------------------------------------- 열지 못하는 파일

    /// <summary>고른 파일을 열거나 쓰지 못하면 까닭을 알린다 — 안드로이드의 오류는 .NET 의 파일 예외가 아니라, 새면 앱이 꺼진다.</summary>
    private static async Task BrokenFilesAsync(CheckContext c)
    {
        BrokenPicker.Use(c.Window);
        await OpenNodeAsync(c, "pve1", "NodeTab_Certificates");
        c.WaitFor(() => Shows(c, "pveproxy-ssl.pem"));
        TableAction(c, "NodeCert_Upload");
        c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
        Click(c, "FormDialog_LoadFile");
        c.Shot("files-load");
        c.Check("파일에서 불러오기", "그 칸 아래에 까닭", Problems(c), Problems(c) == L.T("FormDialog_FileReadFailed", BrokenPicker.Reason));
        AppServices.Dialogs.HandleBack();
        await BackAsync(c);

        await OpenNodeAsync(c, "pve1", "NodeTab_Syslog");
        c.WaitFor(() => Visible<LogView>(c).Any());
        Told("Tables_SaveFile", "Tables_FileSaveFailed");
        await BackAsync(c);

        await c.Wait(AppServices.Navigator.PushViewAsync(L.T("MainWindow_04"), new AppSettingsPage(c.Session.Settings)));
        AppLog.Error("검사", new InvalidOperationException("기록이 비지 않게"));
        c.Pump(300);
        Told("Settings_LogSave", "Settings_LogSaveFailed");

        void Told(string button, string message)
        {
            AppServices.Dialogs.Toast("-");
            Click(c, button);
            c.Check(L.T(button), "저장하지 못한 까닭", $"{AppServices.Dialogs.ToastText}", AppServices.Dialogs.ToastText == L.T(message, BrokenPicker.Reason));
        }
    }

    /// <summary>복사한 글 — 앞선 것이 남아 있지 않게 비워 둔다.</summary>
    private static async Task<string> Copied(CheckContext c)
    {
        c.Pump(200);
        var text = await c.Window.Clipboard!.TryGetTextAsync() ?? "";
        await c.Window.Clipboard!.ClearAsync();
        return text.ReplaceLineEndings("\n");
    }

    /// <summary>위의 단추나 [더 보기]에 그 작업이 있는지.</summary>
    private static bool Offers(CheckContext c, string key) => HasButton(c, key) ||
        Visible<Button>(c).Any(b => b.Flyout is MenuFlyout menu && menu.Items.OfType<MenuItem>().Any(i => i.Header as string == L.T(key)));

    /// <summary>표의 줄(휴대폰은 카드)마다의 글.</summary>
    private static List<string> Listed(CheckContext c)
    {
        return [.. (c.Desktop ? Visible<DataGridRow>(c).Cast<Control>() : Visible<ListBoxItem>(c).Where(i => i.FindAncestorOfType<ListBox>()!.Classes.Contains("cards")))
            .Select(row => string.Join(" ", Texts(row)))];
    }

    /// <summary>화면에 보이는 상태 이름들의 색 — PC 는 줄의 점, 휴대폰은 칩.</summary>
    private static List<StatusLevel> Levels(CheckContext c, params string[] nameKeys)
    {
        return nameKeys.Select(key =>
        {
            var name = TextBlocks(c).First(t => t.Text == L.T(key) && (t.FindAncestorOfType<DataGridRow>() ?? (Control?)t.FindAncestorOfType<ListBoxItem>()) is not null);
            var brush = c.Desktop ? ((DockPanel)name.Parent!).Children.OfType<Avalonia.Controls.Shapes.Ellipse>().Single().Fill : name.Foreground;
            return Enum.GetValues<StatusLevel>().First(level => ((ISolidColorBrush)StatusChip.BrushOf(level)).Color == ((ISolidColorBrush)brush!).Color);
        }).ToList();
    }

    private static string Problems(CheckContext c) => string.Join(" · ", SheetErrors(c));
}

/// <summary>고른 파일이 열리지 않는 파일 고르기 창 흉내 — 안드로이드처럼 경로가 없고, 오류도 .NET 의 파일 예외가 아니다.</summary>
public class BrokenPicker : DispatchProxy
{
    public const string Reason = "ENOENT (No such file or directory)";

    private static int _opens;

    /// <summary>마지막으로 뜬 저장 창에 권한 것.</summary>
    public static FilePickerSaveOptions? Saving { get; private set; }

    /// <param name="opens">열리지 않기 전에 열 수 있는 횟수.</param>
    public static void Use(TopLevel top, int opens = 0)
    {
        _opens = opens;
        Set(top, Create<IStorageProvider, BrokenPicker>());
    }

    /// <summary>원래 창으로 — 비워 두면 다시 만든다.</summary>
    public static void Remove(TopLevel top) => Set(top, null);

    private static void Set(TopLevel top, IStorageProvider? provider) =>
        typeof(TopLevel).GetField("_storageProvider", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(top, provider);

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (args is [FilePickerSaveOptions options]) Saving = options;
        return method!.Name switch
        {
            "get_CanOpen" or "get_CanSave" or "get_CanPickFolder" => true,
            "get_Name" => "report.pdf",
            "get_Path" => new Uri("content://documents/1"),
            nameof(IStorageProvider.OpenFilePickerAsync) => Task.FromResult<IReadOnlyList<IStorageFile>>([Create<IStorageFile, BrokenPicker>()]),
            nameof(IStorageProvider.OpenFolderPickerAsync) => Task.FromResult<IReadOnlyList<IStorageFolder>>([Create<IStorageFolder, BrokenPicker>()]),
            nameof(IStorageFolder.GetItemsAsync) => throw new Exception(Reason),
            nameof(IStorageProvider.SaveFilePickerAsync) => Task.FromResult<IStorageFile?>(Create<IStorageFile, BrokenPicker>()),
            nameof(IStorageFile.OpenReadAsync) when _opens-- > 0 => Task.FromResult<Stream>(new MemoryStream([1])),
            nameof(IStorageFile.OpenReadAsync) or nameof(IStorageFile.OpenWriteAsync) => Task.FromException<Stream>(new Exception(Reason)),
            _ => null
        };
    }
}
