using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Vnc;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Datacenter;
using ProxmoxClient.UI.Views.Files;
using ProxmoxClient.UI.Views.Shared;
using ProxmoxClient.UI.Views.Storage;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>저장소와 Ceph — 지우기·편집이 데이터를 해치지 않는지는 가짜 서버가 받은 요청으로 본다.</summary>
public static class StorageChecks
{
    private static DialogService Dialogs => AppServices.Dialogs;

    /// <summary>ONLY=이름,이름 이면 그 묶음만.</summary>
    public static async Task RunAsync(CheckContext c)
    {
        var only = Environment.GetEnvironmentVariable("ONLY")?.Split(',');
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<CheckContext, Task>)[]
                 {
                     ("summary", SummaryAsync), ("images", DiskImagesAsync), ("files", FilesAsync), ("url", DownloadUrlAsync),
                     ("upload", UploadAsync), ("reader", ReaderAsync),
                     ("edit", EditSettingsAsync), ("types", StorageTypesAsync), ("scan", ScanAsync), ("ceph-safety", CephSafetyAsync),
                     ("ceph-install", CephInstallAsync), ("ceph-setup", CephSetupAsync), ("ceph-status", CephStatusAsync), ("ceph-osd", CephOsdAsync),
                     ("ceph-flags", CephFlagsAsync), ("ceph-restart", CephRestartAsync), ("ceph-pools", CephPoolsAsync),
                     ("broken-picks", BrokenPicksAsync), ("guest-files", GuestFilesAsync), ("sftp", SftpSettingsAsync)
                 })
        {
            if (only is not null && !only.Contains(name)) continue;

            try
            {
                await check(c);
            }
            catch (Exception ex) // 한 묶음이 막혀도 나머지는 본다
            {
                c.Shot("stuck-" + name);
                Console.WriteLine(ex.StackTrace);
                c.Check(name, "끝까지 진행", $"{ex.GetType().Name}: {ex.Message}", false);
                for (var i = 0; i < 5 && Dialogs.HandleBack(); i++) c.Pump(200);
            }

            await HomeAsync(c, home);
        }
    }

    /// <summary>저장소 요약 — 막대·상태·이름이 한 번씩, 그래프는 평균과 최대.</summary>
    private static async Task SummaryAsync(CheckContext c)
    {
        await OpenStorageAsync(c, "local", "GuestTab_Summary");
        c.WaitFor(() => HasText(c, "St_Used"));
        c.Pump(500);
        c.Shot("storage-summary");
        var tab = Visible<StorageSummaryTab>(c).First();
        var names = tab.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
        c.Check("저장소 요약", "40%, 유형·콘텐츠는 이름으로, 같은 글이 두 번 없음", string.Join(" / ", names),
            names.Contains("40%") && names.Contains(L.T("StorageType_Dir")) && !names.Exists(n => n.Contains("vztmpl"))
            && names.Distinct().Count() == names.Count);

        Click(c, "St_Maximum");
        c.Pump(500);
        var asked = ServerLog("REQ").Last(line => line.Contains("/storage/local/rrddata"));
        c.Check("그래프 최대", "cf=MAX", asked, asked.Contains("cf=MAX"));

        c.Fake("storage_status=fail");
        await ReloadAsync();
        c.Shot("storage-summary-fail");
        c.Check("잠깐 못 읽음", "까닭을 보이고 앞에서 읽은 값은 그대로", $"{HasTextPart(c, "is not online")}",
            HasTextPart(c, "is not online") && HasTextPart(c, "40%"));

        c.Fake("storage_status=off");
        await ReloadAsync();
        c.Shot("storage-summary-off");
        c.Check("연결이 끊긴 저장소", "막대는 없고 지난 그래프는 보임", string.Join(" / ", TextBlocks(c).Select(t => t.Text)),
            HasTextPart(c, L.T("St_StorageOffline")) && !HasText(c, "St_Used") && Visible<UsageGraphBox>(c).Any());

        c.Fake("storage_status=esxi");
        await ReloadAsync();
        c.Shot("storage-summary-esxi");
        c.Check("용량을 모르는 저장소", "막대·그래프 없음", string.Join(" / ", TextBlocks(c).Select(t => t.Text)),
            HasText(c, "StorageType_Esxi") && !HasText(c, "St_Used") && !Visible<UsageGraphBox>(c).Any());
        c.Fake("storage_status=ok");

        await BackAsync(c);
        await OpenDatacenterAsync(c, "DcTab_Storage");
        c.WaitFor(() => HasTextPart(c, "local-lvm"));
        c.Shot("storage-list");
        var raw = TextBlocks(c).Select(t => t.Text ?? "").Where(t => t.Contains("lvmthin") || t.Contains("vztmpl") || t == "dir").ToList();
        c.Check("저장소 목록", "유형·콘텐츠를 이름으로", string.Join(" / ", raw), raw.Count == 0 && HasTextPart(c, L.T("StorageType_LvmThin")));

        async Task ReloadAsync()
        {
            await c.Wait(tab.ReloadAsync());
            c.Pump(300);
        }
    }

    /// <summary>디스크 이미지 삭제 — 쓰는 게스트가 있으면 막고, 없으면 번호를 적어야 지운다.</summary>
    private static async Task DiskImagesAsync(CheckContext c)
    {
        await OpenStorageAsync(c, "local-lvm", "StorageContent_Images");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text?.Contains("vm-150-disk-0") == true));
        c.Shot("storage-images");
        var names = TextBlocks(c).Select(t => t.Text ?? "").ToList();
        c.Check("디스크 이미지의 게스트", "이름, 주인 없는 것은 '게스트 없음'",
            string.Join(" / ", names.Where(t => t.StartsWith("100 ·") || t.StartsWith("150 ·"))),
            names.Contains("100 · web-01") && names.Contains($"150 · {L.T("St_NoGuest")}"));
        ClearRequests(c);

        DeleteRow(c, "vm-100-disk-0");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("storage-disk-in-use");
        var asked = Dialogs.Current;
        c.Check("쓰는 디스크 삭제", "게스트 이름·자리와 [게스트 열기]", $"{asked?.Message.Replace('\n', ' ')} [{asked?.ConfirmText}]",
            asked?.Message.Contains("100 · web-01") == true && asked.Message.Contains("scsi0") && asked.ConfirmText == L.T("Phone_OpenGuest"));
        asked?.CancelCommand.Execute(null);
        c.Pump(300);

        DeleteRow(c, "vm-100-state-weekly");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("storage-disk-in-snapshot");
        asked = Dialogs.Current;
        c.Check("스냅숏이 쓰는 디스크 삭제", "스냅숏 이름", asked?.Message.Replace('\n', ' ') ?? "-",
            asked?.Message.Contains("weekly-2026-10") == true);
        asked?.CancelCommand.Execute(null);
        c.Pump(300);
        c.Check("쓰는 디스크", "삭제 요청을 보내지 않음", $"요청 {Requests(c).Count}개", Requests(c).Count == 0);

        DeleteRow(c, "vm-150-disk-0");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Shot("storage-disk-unused");
        Submit(c);
        c.Pump(300);
        var early = Requests(c).Count;
        Type(c, Visible<TextBox>(c).First(), "150");
        Submit(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.WaitFor(() => TextBlocks(c).All(t => t.Text?.Contains("vm-150-disk-0") != true));
        var sent = Requests(c).Select(Text).ToList();
        c.Check("주인 없는 디스크 삭제", "번호를 적은 뒤에만 한 번", $"적기 전 {early}개 · {string.Join(", ", sent)}",
            early == 0 && sent is [var only] && only.EndsWith("content/local-lvm:vm-150-disk-0", StringComparison.Ordinal)
            && only.StartsWith("DELETE", StringComparison.Ordinal) && Dialogs.Current is null);
        c.Pump(300);
        c.Shot("storage-disk-deleted");

        DeleteRow(c, "vm-200-disk-0");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Check("다른 노드로 옮긴 게스트의 디스크", "그 게스트가 다른 노드에 있다고 알림",
            string.Join(" / ", TextBlocks(c).Select(t => t.Text)), HasTextPart(c, "200 · dns") && HasTextPart(c, "pve2") && HasText(c, "St_DiskUnused"));
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        c.Fake("storage_config_fail=101");
        DeleteRow(c, "vm-101-disk-7");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Shot("storage-disk-unknown");
        c.Check("게스트 설정을 읽지 못함", "확인하지 못했다고 알리고 까닭을 보임", string.Join(" / ", TextBlocks(c).Select(t => t.Text)),
            HasText(c, "St_DiskUseUnknown") && HasTextPart(c, "unable to read config of guest 101"));
        Dialogs.TryCancelCurrent();
        c.Fake("storage_config_fail=0");
        c.Pump(300);

        RowAction(c, "vm-101-disk-0", "Phone_OpenGuest");
        c.WaitFor(() => !HasTextPart(c, "vm-101-disk-0"));
        c.Pump(500);
        c.Shot("storage-open-guest");
        c.Check("게스트 열기", "그 디스크의 게스트(db-01) 하드웨어", $"{c.Nav.CurrentPage?.Header}",
            c.Nav.CurrentPage?.Header?.ToString()?.Contains("db-01") == true || HasTextPart(c, "db-01"));

        // pve2 는 pve1 의 게스트 100 을 복제해 두는 노드다
        c.Fake("volid=local-zfs:vm-100-disk-0&content=images&format=raw&vmid=100&size=34359738368&ctime=1760000000", "volume");
        await DeleteOnTargetAsync("local-zfs", "zfspool");
        c.Shot("storage-disk-replica");
        c.Check("복제 대상 노드의 디스크", "쓰지 않는 디스크가 아니라 복제해 둔 사본이라고 알림", string.Join(" / ", TextBlocks(c).Select(t => t.Text)),
            HasText(c, "St_DiskReplica") && HasTextPart(c, L.T("St_ReplicaHint", 100, "web-01", "pve1")) && !HasText(c, "St_DiskUnused"));
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        await DeleteOnTargetAsync("local-lvm", "lvmthin");
        c.Check("복제할 수 없는 저장소에 남은 디스크", "사본이라고 하지 않음", string.Join(" / ", TextBlocks(c).Select(t => t.Text)),
            HasText(c, "St_DiskUnused") && HasTextPart(c, L.T("St_OwnerElsewhere", 100, "web-01", "pve1")) && !HasText(c, "St_DiskReplica"));
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        async Task DeleteOnTargetAsync(string storage, string type)
        {
            c.Fake($"node=pve2&storage={storage}&type={type}&content=images,rootdir", "storage");
            var place = new PveStorage { Id = $"storage/pve2/{storage}", Storage = storage, Node = "pve2", PluginType = type, Content = "images,rootdir" };
            await OpenWindowAsync(c, FeatureRegistry.Storage!(c.Session, place), "StorageContent_Images");
            c.WaitFor(() => HasTextPart(c, "vm-100-disk-0"));
            DeleteRow(c, "vm-100-disk-0");
            c.WaitFor(() => Dialogs.Sheet is not null);
        }
    }

    /// <summary>ISO 표는 파일 이름만, OCI 이미지는 붙여 넣은 태그를 나눠 보낸다.</summary>
    private static async Task FilesAsync(CheckContext c)
    {
        await OpenStorageAsync(c, "local", "StorageContent_Iso");
        c.WaitFor(() => HasTextPart(c, ".iso"));
        c.Shot("storage-iso");
        var shown = TextBlocks(c).Select(t => t.Text ?? "").Where(t => t.EndsWith(".iso", StringComparison.Ordinal)).ToList();
        c.Check("ISO 목록", "저장소:iso/ 없이 파일 이름만", string.Join(" / ", shown), shown.TrueForAll(t => !t.Contains(':')));
        if (!c.Desktop) await BackAsync(c);

        if (!c.Desktop) await OpenStorageAsync(c, "local", "StorageContent_Templates");
        else OpenTab(c, "StorageContent_Templates");
        c.Pump(500);
        c.Shot("storage-templates");
        Action(c, "OciPull_Action");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Type(c, Field(c, "OciPull_Repository"), "docker.io/library/nginx@sha256:0123");
        Click(c, "Common_Ok");
        c.Shot("storage-oci-digest");
        c.Check("sha256 으로 정한 이미지", "칸에서 막음", SheetError(c), HasText(c, "St_OciDigest") && Dialogs.Sheet is not null);
        Type(c, Field(c, "OciPull_Repository"), "docker.io/library/nginx:1.27");
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        var sent = Requests(c).Select(Text).FirstOrDefault() ?? "-";
        c.Check("이름:태그 붙여 넣기", "reference=docker.io/library/nginx:1.27", sent, sent.EndsWith("reference=docker.io/library/nginx:1.27", StringComparison.Ordinal));
        c.Pump(1500);
    }

    /// <summary>
    ///     권한이 적은 사용자 — 바꾸는 단추는 모자란 권한을 알리며 꺼진다. 서버가 볼 수 없는 것을 말없이 뺀 목록도 '없음'으로 알지 않게 권한을 알린다.
    /// </summary>
    private static async Task ReaderAsync(CheckContext c)
    {
        var home = c.Nav.CurrentPage;
        c.Fake("node=pve1&storage=files&type=dir&content=iso,snippets", "storage");
        c.Fake("volid=files:snippets/web-init.yaml&content=snippets&format=snippet&size=812&ctime=1790000000", "volume");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await Restore2Checks.UsePrivilegesAsync(c, "Sys.Audit,Datastore.Audit,VM.Audit");

        await OpenAsync("local", "StorageContent_Iso");
        c.Check("ISO 이미지", "목록은 보이고, 올리기·받기는 모자란 권한을 알리며 꺼짐", $"{NodeChecks.WhyOff(c, "StorageUpload_Button")} · {NodeChecks.WhyOff(c, "StorageDownload_Button")}",
            HasTextPart(c, ".iso") && NodeChecks.WhyOff(c, "StorageUpload_Button").StartsWith(Needs("Datastore.AllocateTemplate"))
            && NodeChecks.WhyOff(c, "StorageDownload_Button") == Needs("Datastore.AllocateTemplate, Sys.AccessNetwork"));
        if (c.Desktop) c.Check("ISO 지우기", "Datastore.Allocate", NodeChecks.WhyOff(c, "Action_Delete"), NodeChecks.WhyOff(c, "Action_Delete") == Needs("Datastore.Allocate"));

        foreach (var (storage, tab, privilege) in new[]
                 {
                     ("local-lvm", "StorageContent_Images", "VM.Config.Disk"), ("files", "StorageContent_snippets", "Datastore.Allocate"),
                     ("local", "GuestTab_Backup", "Datastore.AllocateSpace, VM.Backup")
                 })
        {
            await OpenAsync(storage, tab);
            c.Check($"볼 수 없는 {L.T(tab)}", "'없음'이 아니라 필요한 권한을 알림", NodeChecks.Notice(c), NodeChecks.Notice(c) == L.T("St_ListNeedsPrivilege", privilege));
        }

        await Restore2Checks.UsePrivilegesAsync(c, "Sys.Audit,Datastore.Audit,Datastore.AllocateSpace,VM.Audit,VM.Config.Disk");
        await OpenAsync("local-lvm", "StorageContent_Images");
        c.Check("디스크를 볼 수 있으면", "안내가 없고, 만들기는 되고 지우기만 꺼짐", $"{NodeChecks.Notice(c)} · {NodeChecks.WhyOff(c, "AllocDisk_Action")}",
            NodeChecks.Notice(c).Length == 0 && HasTextPart(c, "vm-101-disk-0") && NodeChecks.WhyOff(c, "AllocDisk_Action") == "켜짐"
            && (!c.Desktop || NodeChecks.WhyOff(c, "Action_Delete") == Needs("Datastore.Allocate")));

        // 저장소 관리자는 모든 백업을 보지만, 되돌리려면 게스트 권한이 있어야 한다
        await Restore2Checks.UsePrivilegesAsync(c, "Sys.Audit,Datastore.Audit,Datastore.Allocate,VM.Audit");
        await OpenAsync("local", "GuestTab_Backup");
        SelectRow(c, "web-01 주간");
        c.Pump(300);
        c.Shot("reader-restore");
        c.Check("저장소 관리자의 [복원]", "모자란 권한을 알리며 꺼짐", $"{NodeChecks.Notice(c)} · {NodeChecks.WhyOff(c, "BackupList_Restore")}",
            NodeChecks.Notice(c).Length == 0 && NodeChecks.WhyOff(c, "BackupList_Restore") == Needs("VM.Allocate / VM.Backup"));
        if (!c.Desktop) Dialogs.HandleBack();
        await Restore2Checks.UsePrivilegesAsync(c, "0");

        async Task OpenAsync(string storage, string tab)
        {
            await HomeAsync(c, home);
            await OpenStorageAsync(c, storage, tab);
            c.Pump(600);
            c.Shot($"reader-{storage}-{tab}");
        }

        static string Needs(string privilege) => NodeChecks.Needs(privilege);
    }

    /// <summary>URL 에서 받기 — 조회로 이름·크기·종류를 보고, 웹 페이지·사설 인증서·압축된 ISO 를 가린다.</summary>
    private static async Task DownloadUrlAsync(CheckContext c)
    {
        await OpenStorageAsync(c, "local", "StorageContent_Iso");
        c.Pump(500);
        Action(c, "StorageDownload_Button");
        c.WaitFor(() => Dialogs.Sheet is not null);

        AskUrl(c, "https://example.org/downloads/");
        c.Shot("storage-url-page");
        c.Check("웹 페이지 주소", "경고하고 이름은 비워 둠", $"이름 '{Field(c, "StorageDownload_FileName").Text}'",
            HasText(c, "St_UrlIsWebPage") && string.IsNullOrEmpty(Field(c, "StorageDownload_FileName").Text));

        AskUrl(c, "https://private.lan/debian-12.iso");
        c.Shot("storage-url-certificate");
        c.Check("사설 인증서", "끄는 곳을 알림", SheetError(c), HasTextPart(c, L.T("St_CertificateHelp")));

        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(200);
        CheckBoxOf(c, "St_VerifyCertificate").IsChecked = false;
        AskUrl(c, "https://private.lan/debian-12.iso.gz");
        c.Shot("storage-url-packed");
        var filled = $"{Field(c, "StorageDownload_FileName").Text} · {Combo(c, "St_Decompress").SelectedItem}";
        c.Check("압축된 ISO", "이름에서 .gz 를 떼고 GZIP", filled, filled == "debian-12.iso · GZIP (.gz)" && HasTextPart(c, "1.18 GiB"));

        Type(c, Field(c, "StorageDownload_Checksum"), "abc");
        Click(c, "Common_Ok");
        c.Check("짧은 체크섬", "칸에서 막음", SheetError(c), Dialogs.Sheet is not null && HasText(c, "St_BadChecksum", 3));
        var checksum = new string('a', 64);
        Type(c, Field(c, "StorageDownload_Checksum"), checksum);
        CheckSent(c, "받기 요청", "url=https://private.lan/debian-12.iso.gz filename=debian-12.iso " +
                                  $"checksum={checksum} verify-certificates=0 compression=gz content=iso checksum-algorithm=sha256");
        c.WaitFor(() => TextBlocks(c).Any(t => t.Text == "debian-12.iso"));
        c.Shot("storage-url-done");
    }

    /// <summary>올리기 — 한 창에서 이름·크기·남은 공간을 보고 한 번만 누르며, 보내는 동안 양과 속도가 보인다. 파일 선택기는 거치지 않는다.</summary>
    private static async Task UploadAsync(CheckContext c)
    {
        var storage = c.Cluster.Storages.First(s => s.Storage == "local");
        var imports = new PveStorage { Id = storage.Id, Storage = "local", Node = storage.Node, PluginType = "dir", Content = "iso,import" };
        await OpenWindowAsync(c, FeatureRegistry.Storage!(c.Session, imports), "StorageContent_ImportTab");
        c.WaitFor(() => HasTextPart(c, ".ova"));
        c.Shot("storage-import");
        var buttons = Visible<Button>(c).Select(LabelOf).ToList();
        c.Check("가져오기 탭", "올리기·URL 에서 받기", string.Join(" · ", buttons),
            buttons.Contains(L.T("StorageUpload_Button")) && buttons.Contains(L.T("StorageDownload_Button")));

        var target = new UploadTarget(c.Session.Api, "pve1", "local", "iso");
        var huge = UploadSheet.ShowAsync(target, new UploadFile("Windows Server 2025.iso.zip", 90L << 30, () => throw new InvalidOperationException()));
        c.WaitFor(() => Dialogs.Sheet is not null && Notices(c).Contains(L.T("St_UploadStorageFull", "local")));
        c.Shot("storage-upload-full");
        c.Check("올릴 수 없는 파일", "이름·저장소·서버 공간을 먼저 알림", $"{SheetError(c)} / {Notices(c)}",
            SheetError(c).Length > 0 && Notices(c).Contains(L.T("St_UploadStorageFull", "local")) && Notices(c).Contains('\n'));
        Click(c, "Common_Cancel");
        c.WaitFor(() => huge.IsCompleted);

        var upload = UploadSheet.ShowAsync(target, new UploadFile("proxmox-ve_9.0-1.iso", 2 << 20, () => Task.FromResult<Stream>(new SlowFile(2 << 20))));
        c.WaitFor(() => HasText(c, "St_UploadOverwrite"));
        c.Shot("storage-upload");
        c.Check("같은 이름", "덮어쓴다고 알림", Notices(c), HasText(c, "St_UploadOverwrite"));
        Type(c, Field(c, "StorageDownload_FileName"), "우분투 24.iso");
        c.Check("다른 이름", "경고가 사라짐", Notices(c), Notices(c).Length == 0);

        ClearRequests(c);
        Click(c, "StorageUpload_Button");
        c.WaitFor(() => HasTextPart(c, "/s"));
        c.Pump(700);
        c.Shot("storage-uploading");
        c.Check("올리는 중", "다시 묻지 않고 비율·양·속도·남은 시간", Progress(c),
            Dialogs.Current is null && System.Text.RegularExpressions.Regex.IsMatch(Progress(c), @"^\d.*% · .* / 2 MiB · .*/s · "));
        if (!c.Desktop)
        {
            c.Check("올리는 창 412px", "화면 안에 듦", $"{Dialogs.Sheet!.Bounds.Width}px", FitsWindow(c));
            c.Window.Width = 360;
            c.Pump(300);
            c.Shot("storage-uploading-360");
            c.Check("올리는 창 360px", "화면 안에 듦", $"{Dialogs.Sheet!.Bounds.Width}px", FitsWindow(c));
            c.Window.Width = 412;
            c.Pump(300);
        }

        c.WaitFor(() => upload.IsCompleted, 15000);
        var sent = string.Join(" / ", Requests(c).Select(Text));
        c.Check("올리기", "한 번, 바꾼 이름을 서버가 받는 글자로", $"{sent} → {upload.Result}",
            sent == "POST /nodes/pve1/storage/local/upload content=iso filename=____24.iso size=2097152" && upload.Result == L.T("StorageUpload_Done"));

        var cancelled = UploadSheet.ShowAsync(target, new UploadFile("tools.iso", 2 << 20, () => Task.FromResult<Stream>(new SlowFile(2 << 20))));
        c.WaitFor(() => Dialogs.Sheet is not null);
        Click(c, "StorageUpload_Button");
        c.WaitFor(() => HasTextPart(c, "/s"));
        Click(c, "Common_Cancel");
        c.WaitFor(() => cancelled.IsCompleted);
        c.Check("올리다 취소", "창이 닫히고 취소했다고 알림", cancelled.IsCompleted ? $"{cancelled.Result}" : "끝나지 않음",
            cancelled.IsCompleted && cancelled.Result == L.T("StorageUpload_Cancelled") && Dialogs.Sheet is null);

        c.Fake("upload=fail");
        var refused = UploadSheet.ShowAsync(target, new UploadFile("tools.iso", 4096, () => Task.FromResult<Stream>(new MemoryStream(new byte[4096]))));
        c.WaitFor(() => Dialogs.Sheet is not null);
        Click(c, "StorageUpload_Button");
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("storage-upload-refused");
        c.Check("서버가 거절", "까닭을 보이고 창은 그대로", SheetError(c), SheetError(c).Contains("No space left") && Dialogs.Sheet is not null);
        c.Fake("upload=ok");
        Click(c, "Common_Cancel");
        c.WaitFor(() => refused.IsCompleted);
    }

    /// <summary>느린 회선처럼 조금씩 읽히는 파일.</summary>
    private sealed class SlowFile(int length) : MemoryStream(new byte[length])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(200, cancellationToken);
            return await base.ReadAsync(buffer[..Math.Min(buffer.Length, 100_000)], cancellationToken);
        }
    }

    private static bool FitsWindow(CheckContext c) =>
        Dialogs.Sheet!.GetVisualDescendants().OfType<Control>().Where(part => part.IsEffectivelyVisible && part.Bounds.Width > 0)
            .All(part => part.TranslatePoint(default, c.Window) is { X: >= 0 } start && start.X + part.Bounds.Width <= c.Window.Width);

    private static string Notices(CheckContext c) => string.Join(" ", Visible<NoticeBar>(c).Select(bar => bar.Text));

    private static string Progress(CheckContext c) =>
        Dialogs.Sheet!.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text?.Contains("/s") == true)?.Text ?? "-";

    private static void AskUrl(CheckContext c, string url)
    {
        Type(c, Field(c, "StorageDownload_Url"), url);
        Click(c, "St_QueryUrl");
        c.WaitFor(() => !HasText(c, "FormDialog_Scanning"));
        c.Pump(200);
    }

    /// <summary>저장소 설정 수정 — 바꾼 것만 보내고, 만든 뒤 못 바꾸는 칸과 손으로 적은 마운트 옵션은 건드리지 않는다.</summary>
    private static async Task EditSettingsAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Storage");
        c.Pump(500);

        EditRow(c, "pbs-main");
        c.Shot("storage-edit-pbs");
        c.Check("PBS 수정 창", "서버는 글로만", $"입력 칸 {(FieldOrNull(c, "DcStorage_Server") is null ? "없음" : "있음")}",
            FieldOrNull(c, "DcStorage_Server") is null && HasTextPart(c, "pbs.lab.example"));
        c.Check("모두 보관", "켜져 있으면 보내지 않을 개수 칸은 숨김", "", FieldOrNull(c, "StorageField_keep_last") is null);
        CheckBoxOf(c, "StorageField_KeepAll").IsChecked = false;
        c.Pump(200);
        Type(c, Field(c, "StorageField_keep_last"), "7");
        CheckSent(c, "PBS 보존 규칙만 바꿈", "prune-backups=keep-last=7");

        EditRow(c, "nas");
        c.Shot("storage-edit-nfs");
        ClickAt(c, Visible<CheckBox>(c).First(b => b.Content as string == L.T("StorageContent_vztmpl")));
        CheckSent(c, "NFS 콘텐츠만 바꿈", "content=backup,iso");

        EditRow(c, "nas");
        Combo(c, "StorageField_NfsVersion").SelectedIndex = 1;
        c.Pump(200);
        c.Shot("storage-edit-nfs-version");
        CheckSent(c, "NFS 버전만 바꿈", "options=soft,vers=3,nconnect=4");
    }

    /// <summary>유형마다 다른 칸 — 볼륨 체인은 LVM 만 나중에도, 모니터 주소는 외부 Ceph 만, ESXi 는 계정과 포트를 고친다.</summary>
    private static async Task StorageTypesAsync(CheckContext c)
    {
        c.Fake("more_storages=1");
        await OpenDatacenterAsync(c, "DcTab_Storage");
        c.WaitFor(() => HasTextPart(c, "ceph-ext"));
        var hasChain = c.Session.Api.Storage.Feature(nameof(StorageApi.CreateAsync)).Accepts("snapshot-as-volume-chain"); // 9.0+

        AddStorage(c, "StorageType_Lvm");
        Type(c, Field(c, "Table_Id"), "san");
        Type(c, Field(c, "DcStorage_VolumeGroup"), "vg-san");
        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(300);
        if (hasChain) CheckBoxOf(c, "St_VolumeChain").IsChecked = true;
        CheckBoxOf(c, "St_VolumeChain").BringIntoView();
        c.Pump(300);
        c.Shot("storage-add-lvm");
        CheckSent(c, "볼륨 체인을 켠 LVM 추가", "storage=san vgname=vg-san snapshot-as-volume-chain=1 content=images,rootdir type=lvm");

        EditRow(c, "san");
        c.Shot("storage-edit-lvm");
        CheckBoxOf(c, "St_VolumeChain").IsChecked = false;
        CheckSent(c, "LVM 의 볼륨 체인 끄기", "delete=snapshot-as-volume-chain");

        EditRow(c, "nas");
        c.Shot("storage-edit-nfs-advanced");
        c.Check("NFS 의 볼륨 체인", "글로만", $"{HasTextPart(c, L.T("St_VolumeChain"))}",
            HasTextPart(c, $"{L.T("St_VolumeChain")}: {L.T("GuestOptions_No")}") && !Visible<CheckBox>(c).Any(b => LabelOf(b) == L.T("St_VolumeChain")));
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        EditRow(c, "ceph-ext");
        c.Shot("storage-edit-ceph-external");
        Type(c, Field(c, "StorageField_Monhost"), "10.0.0.9");
        CheckSent(c, "외부 Ceph 의 모니터만 바꿈", "monhost=10.0.0.9");

        EditRow(c, "ceph-vm");
        c.Shot("storage-edit-ceph-own");
        c.Check("이 클러스터의 Ceph", "주소 칸이 없음", $"{HasTextPart(c, L.T("St_OwnCeph"))}",
            HasTextPart(c, L.T("St_OwnCeph")) && FieldOrNull(c, "StorageField_Monhost") is null && FieldOrNull(c, "StorageField_Keyring") is null);
        CheckBoxOf(c, "StorageField_Krbd").IsChecked = false;
        CheckSent(c, "이 클러스터의 Ceph 수정", "krbd=0");

        EditRow(c, "esxi-old");
        Type(c, Field(c, "DcUsers_UserName"), "backup");
        Type(c, Field(c, "StorageField_Port"), "8443");
        c.Shot("storage-edit-esxi");
        CheckSent(c, "ESXi 사용자·포트", "username=backup port=8443");
    }

    /// <summary>찾아볼 노드 — 다른 노드의 볼륨 그룹을 크기까지 보고 고르고, 그 노드에서만 쓰게 한다.</summary>
    private static async Task ScanAsync(CheckContext c)
    {
        await OpenDatacenterAsync(c, "DcTab_Storage");
        c.WaitFor(() => HasTextPart(c, "local-lvm"));
        AddStorage(c, "StorageType_LvmThin");
        Type(c, Field(c, "Table_Id"), "fast");
        var nodes = Combo(c, "St_ScanNode");
        c.Check("찾아볼 노드", "접속한 노드가 기본", string.Join(" / ", nodes.Items), $"{nodes.SelectedItem}" == L.T("St_ScanHere", "pve1"));
        nodes.SelectedItem = "pve2";
        c.Pump(200);
        c.Check("다른 노드를 고름", "쓸 노드도 그 노드", $"pve1 {CheckBoxNamed(c, "pve1").IsChecked}, pve2 {CheckBoxNamed(c, "pve2").IsChecked}",
            CheckBoxNamed(c, "pve2").IsChecked == true && CheckBoxNamed(c, "pve1").IsChecked == false);

        var groups = Suggest(c, "DcStorage_VolumeGroup");
        c.Shot("storage-scan-lvm");
        var texts = c.Window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Inlines?.Text ?? "").Where(t => t.Contains("GiB")).ToList();
        groups.SelectedItem = groups.ItemsSource!.Cast<object>().Last();
        c.Pump(200);
        c.Check("볼륨 그룹 목록", "크기와 남은 공간이 보이고, 고르면 이름만", $"{string.Join(" / ", texts)} → {groups.Text}",
            texts.Count == 2 && groups.Text == "ssd-pve2" && ServerLog("REQ").Exists(line => line.Contains("/nodes/pve2/scan/lvm ")));
        groups.IsDropDownOpen = false;

        var pools = Suggest(c, "DcStorage_ThinPool");
        pools.SelectedItem = pools.ItemsSource!.Cast<object>().First();
        pools.IsDropDownOpen = false;
        c.Pump(200);
        c.Shot("storage-scan-picked");
        CheckSent(c, "찾아서 추가", "storage=fast vgname=ssd-pve2 thinpool=thin2 content=images,rootdir nodes=pve2 type=lvmthin");

        AddStorage(c, "StorageType_ZfsPool");
        Click(c, "pve2");
        c.Pump(200);
        c.Check("쓸 노드를 하나만 고름", "그 노드에서 찾음", $"{Combo(c, "St_ScanNode").SelectedItem}", $"{Combo(c, "St_ScanNode").SelectedItem}" == "pve2");
        Suggest(c, "DcStorage_Pool", opens: false);
        c.WaitFor(() => SheetError(c).Length > 0);
        c.Shot("storage-scan-failed");
        c.Check("찾지 못함", "어느 노드인지 알림", SheetError(c), SheetError(c).Contains("pve2 — "));
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        AddStorage(c, "StorageType_Nfs");
        c.Check("NFS", "노드 칸이 없음", "", !HasText(c, "St_ScanNode"));
        Type(c, Field(c, "DcStorage_Server"), "192.168.10.5");
        Suggest(c, "DcStorage_Export");
        c.Shot("storage-scan-nfs");
        Dialogs.TryCancelCurrent();
        c.Pump(300);
    }

    private static CheckBox CheckBoxNamed(CheckContext c, string name) => Visible<CheckBox>(c).First(box => box.Content as string == name);

    /// <summary>찾아보는 칸의 돋보기를 눌러 목록을 편다.</summary>
    private static AutoCompleteBox Suggest(CheckContext c, string labelKey, bool opens = true)
    {
        var field = TextBlocks(c).First(t => t.Text == L.T(labelKey)).GetVisualParent()!;
        var box = field.GetVisualDescendants().OfType<AutoCompleteBox>().First();
        ClickAt(c, field.GetVisualDescendants().OfType<Button>().First());
        if (opens) c.WaitFor(() => box.IsDropDownOpen);
        c.Pump(300);
        return box;
    }

    /// <summary>유형을 골라 추가 창을 연다.</summary>
    private static void AddStorage(CheckContext c, string typeKey)
    {
        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(200);
        Combo(c, "Table_Type").SelectedItem = L.T(typeKey);
        var chooser = Dialogs.Sheet;
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Sheet is not null && Dialogs.Sheet != chooser);
        c.Pump(300);
    }

    /// <summary>모니터 삭제·중지 — Ceph 이 안전하지 않다고 하면 까닭을 보이고 위험 확인, 거절하면 아무것도 보내지 않는다.</summary>
    private static async Task CephSafetyAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        OpenSubTab(c, "CephTab_Monitors");
        c.Fake("ceph_unsafe=1");
        ClearRequests(c);

        DeleteRow(c, "192.168.10.11");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("ceph-mon-unsafe");
        var asked = Dialogs.Current;
        c.Check("쿼럼이 깨지는 모니터 삭제", "까닭과 위험 단추", $"{asked?.Title} · {asked?.Message.Replace('\n', ' ')} [{asked?.ConfirmText}]",
            asked?.Message.Contains("mon.pve1 would break quorum") == true && asked.IsDestructive);
        asked?.CancelCommand.Execute(null);
        c.Pump(400);
        c.Check("모니터 삭제 취소", "이름을 묻지 않고 끝", $"입력 창 {(Dialogs.Sheet is null ? "없음" : "있음")} · 요청 {Requests(c).Count}개",
            Dialogs.Sheet is null && Requests(c).Count == 0);

        DeleteRow(c, "192.168.10.11");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is not null);
        Type(c, Visible<TextBox>(c).First(), "pve1");
        Submit(c);
        c.WaitFor(() => Dialogs.Sheet is null && Requests(c).Count > 0);
        var sent = Requests(c).Select(Text).ToList();
        c.Check("모니터 삭제 진행", "요청 한 번, 더 묻지 않음", string.Join(", ", sent),
            sent is ["DELETE /nodes/pve1/ceph/mon/pve1"] && Dialogs.Current is null);
        c.Pump(1500);

        c.Fake("ceph_unsafe=error");
        ClearRequests(c);
        RowAction(c, "192.168.10.11", "NodeServices_Stop");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("ceph-mon-unchecked");
        asked = Dialogs.Current;
        c.Check("안전 확인 실패", "확인하지 못했다고 알림", $"{asked?.Title} · {asked?.Message.Replace('\n', ' ')}",
            asked?.Title == L.T("St_CephUnchecked") && asked.Message.Contains("timed out"));
        asked?.CancelCommand.Execute(null);
        c.Pump(400);

        c.Fake("ceph_unsafe=0");
        RowAction(c, "192.168.10.11", "NodeServices_Stop");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("ceph-mon-stop");
        asked = Dialogs.Current;
        asked?.ConfirmCommand.Execute(null);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Pump(300);
        c.Check("안전한 중지", "한 번만 묻고 보냄", $"{asked?.Message} [{asked?.ConfirmText}] → {string.Join(", ", Requests(c).Select(Text))}",
            asked is { IsDestructive: false } && Dialogs.Current is null
            && Requests(c).Select(Text).SequenceEqual(["POST /nodes/pve1/ceph/stop service=mon.pve1"]));
        c.Pump(1500);
    }

    /// <summary>Ceph 설치 — 구독이 없으면 무료 저장소가 골라져 있고, 고른 버전·저장소를 셸 명령에 넘긴다.</summary>
    private static async Task CephInstallAsync(CheckContext c)
    {
        var hasReleases = c.Session.Api.Ceph.Feature(nameof(CephApi.ReleasesAsync)).IsAvailable; // 9.2+
        c.Fake("ceph=none");
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        c.WaitFor(() => HasText(c, "CephGate_NotInstalledRoot"));

        c.Fake("subscription=error");
        Action(c, "CephTab_Install");
        c.WaitFor(() => Dialogs.Sheet is not null);
        Click(c, "Common_Ok");
        c.Check("구독을 못 읽었을 때", "저장소를 고르기 전에는 진행하지 않음", $"'{SheetError(c)}'",
            Dialogs.Sheet is not null && SheetError(c).Length > 0);
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        c.Fake("subscription=none");
        Action(c, "CephTab_Install");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        c.Shot("ceph-install-free");
        var repository = Combo(c, "St_CephRepo");
        c.Check("구독 없는 노드", "무료 저장소가 기본, 운영에는 권하지 않는다고 적음", repository.SelectedItem as string ?? "-",
            repository.SelectedIndex == 1 && HasText(c, "St_CephRepoFreeNote"));
        repository.SelectedIndex = 0;
        c.Pump(300);
        c.Shot("ceph-install-enterprise");
        c.Check("구독 없이 유료 저장소", "받을 수 없다고 경고", $"경고 {HasText(c, "St_CephRepoNoSubscription")}",
            HasText(c, "St_CephRepoNoSubscription") && !HasText(c, "St_CephRepoFreeNote"));
        repository.SelectedIndex = 1;
        Click(c, "Common_Ok");
        c.WaitFor(() => c.Nav.CurrentPage?.DataContext is TerminalViewModel);
        c.Pump(1500);
        c.Shot("ceph-install-terminal");
        var expected = (hasReleases ? @"--version\x00squid\x00" : "") + @"--repository\x00no-subscription";
        var opened = ServerLog("TERM termproxy").LastOrDefault() ?? "-";
        c.Check("셸에 넘긴 값", expected, opened, opened.Contains("'cmd': 'ceph_install'") && opened.Contains($"'cmd-opts': '{expected}'"));

        var closing = AppServices.Navigator.PopAsync();
        c.Pump(500);
        Dialogs.Current?.ConfirmCommand.Execute(null);
        await c.Wait(closing);
        c.Pump(500);

        c.Fake("subscription=active");
        Action(c, "CephTab_Install");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        c.Check("구독 있는 노드", "유료 저장소가 기본, 경고 없음", Combo(c, "St_CephRepo").SelectedItem as string ?? "-",
            Combo(c, "St_CephRepo").SelectedIndex == 0 && !HasText(c, "St_CephRepoNoSubscription"));
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        foreach (var (version, count) in new[] { ("9.0.10", 3), ("9.1.1", 4) })
        {
            await SetVersionAsync(c, version);
            Action(c, "CephTab_Install");
            c.WaitFor(() => Dialogs.Sheet is not null);
            c.Pump(300);
            var offered = Combo(c, "St_CephRepo").Items.Select(item => $"{item}").ToList();
            c.Check($"{version} 의 저장소", "노드에 설정해 둔 저장소(manual)는 9.1 부터", string.Join(" / ", offered),
                offered.Count == count && offered.Contains(L.T("St_CephRepoManual")) == (count == 4));
            Dialogs.TryCancelCurrent();
            c.Pump(300);
        }

        await SetVersionAsync(c, "");
        c.Fake("ceph=ok");
    }

    /// <summary>Ceph 첫 설정 — 네트워크를 목록에서 고르고 첫 모니터까지 만든다. 모니터만 실패하면 설정은 됐다고 알린다.</summary>
    private static async Task CephSetupAsync(CheckContext c)
    {
        c.Fake("ceph=new");
        await OpenDatacenterAsync(c, "DcTab_Ceph");
        c.WaitFor(() => HasText(c, "St_CephNotSetUp"));
        c.Shot("ceph-setup-datacenter");
        await BackAsync(c);
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        c.WaitFor(() => HasText(c, "St_CephSetupOffer"));
        c.Shot("ceph-setup-offer");
        Open();
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Check("네트워크를 고르지 않음", "보내지 않음", $"'{SheetError(c)}'", SheetError(c).Length > 0 && Requests(c).Count == 0);
        var network = Suggest(c, "CephInit_Network");
        c.Shot("ceph-setup-networks");
        var found = network.ItemsSource!.Cast<object>().Select(item => $"{item}").ToList();
        c.Check("네트워크 목록", "켜진 인터페이스의 네트워크만", string.Join(" / ", found),
            found.SequenceEqual(["192.168.10.0/24", "10.10.10.0/24", "fd00:10::/64"]));
        network.IsDropDownOpen = false;
        Dialogs.TryCancelCurrent();
        c.Pump(300);
        c.Check("첫 설정 취소", "보내지 않고 안내가 그대로", $"요청 {Requests(c).Count}개", Requests(c).Count == 0 && HasText(c, "St_CephSetupOffer"));

        Open();
        Pick(1);
        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(300);
        c.Shot("ceph-setup-form");
        c.Fake("ceph_mon=slow");
        Send();
        c.WaitFor(() => HasText(c, "St_CephSetupRunning"));
        c.Shot("ceph-setup-running");
        c.WaitFor(() => Dialogs.Current?.HasCancel == false);
        c.Pump(300);
        c.Shot("ceph-setup-next");
        c.Check("첫 모니터까지 만듦", "설정부터 보내고 다음 할 일을 알림", Sent(), Dialogs.Current!.Message == L.T("St_CephSetupNext")
            && Sent() == "POST /nodes/pve1/ceph/init network=10.10.10.0/24 size=3 min_size=2, POST /nodes/pve1/ceph/mon/pve1");
        Dialogs.Current.ConfirmCommand.Execute(null);
        OpenSubTab(c, "CephTab_Monitors");
        c.WaitFor(() => HasTextPart(c, "192.168.10.11"));
        c.Check("설정한 뒤의 모니터 탭", "첫 설정을 권하지 않음", "", !HasText(c, "Cm_CephNoMonitor") && !HasText(c, "CephInit_Action"));
        await BackAsync(c);

        c.Fake("ceph=new3");
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        c.WaitFor(() => HasText(c, "St_CephSetupOffer"));
        c.Fake("ceph=ok"); // 그사이 다른 사람이 설정했다
        Action(c, "CephInit_Action");
        c.WaitFor(() => Dialogs.Current is not null || Dialogs.Sheet is not null);
        c.Pump(300);
        c.Shot("ceph-setup-exists");
        c.Check("이미 설정한 Ceph", "창을 열지 않고 알림", Dialogs.Current?.Message ?? "-", Dialogs.Current?.Message == L.T("St_CephSetupExists"));
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        await BackAsync(c);
        c.Fake("ceph=new2");
        c.Fake("ceph_mon=no-ip");
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        c.WaitFor(() => HasText(c, "St_CephSetupOffer"));
        Open();
        Pick(1);
        Send();
        c.WaitFor(() => Dialogs.Current?.HasCancel == false);
        c.Pump(300);
        c.Shot("ceph-setup-no-monitor");
        var told = Dialogs.Current!.Message;
        c.Check("모니터를 거절함", "설정은 됐다고 까닭과 함께 알림", told.Replace('\n', ' '),
            told == L.T("St_CephSetupNoMonitor", "No active IP found for the requested ceph public network '10.10.10.0/24' on node 'pve1'"));
        Dialogs.Current.ConfirmCommand.Execute(null);

        OpenSubTab(c, "CephTab_Monitors");
        c.WaitFor(() => HasText(c, "Cm_CephNoMonitor"));
        c.Shot("ceph-setup-no-monitor-tab");
        c.Fake("ceph_mon=broken");
        Open();
        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(300);
        c.Shot("ceph-setup-again");
        c.Check("다시 설정", "앞에서 고른 네트워크가 있고 복제 수는 묻지 않음", Field(c, "CephInit_Network").Text ?? "-",
            Field(c, "CephInit_Network").Text == "10.10.10.0/24" && FieldOrNull(c, "CephTab_Size") is null);
        Pick(0);
        Send();
        c.WaitFor(() => HasTextPart(c, "ceph-mon --mkfs"));
        c.Pump(300);
        c.Shot("ceph-setup-broken");
        c.Check("모니터 작업 실패", "작업이 적은 까닭", Sent(), Sent() == "POST /nodes/pve1/ceph/init network=192.168.10.0/24, POST /nodes/pve1/ceph/mon/pve1");
        c.Fake("ceph_mon=ok");
        c.Fake("ceph=ok");

        void Open()
        {
            Action(c, "CephInit_Action");
            c.WaitFor(() => Dialogs.Sheet is not null);
            c.Pump(300);
        }

        void Pick(int index)
        {
            var box = Suggest(c, "CephInit_Network");
            box.SelectedItem = box.ItemsSource!.Cast<object>().ElementAt(index);
            box.IsDropDownOpen = false;
            c.Pump(200);
        }

        void Send()
        {
            ClearRequests(c);
            Click(c, "Common_Ok");
            Confirm(c);
            c.WaitFor(() => Dialogs.Sheet is null);
        }

        string Sent() => string.Join(", ", Requests(c).Select(Text));
    }

    /// <summary>Ceph 상태 — 심각한 경고부터, 누르면 자세한 내용. 9.2 부터는 그 자리에서 음소거한다.</summary>
    private static async Task CephStatusAsync(CheckContext c)
    {
        const string damaged = "Possible data damage: 2 pgs inconsistent", detail = "pg 2.1a is active+clean+inconsistent";
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        c.WaitFor(() => HasTextPart(c, "1 osds down") && HasText(c, "St_CephOutdated", 1));
        c.Shot("ceph-status-warn");
        c.Check("업데이트 뒤 재시작하지 않은 OSD", "몇 개인지", $"{HasText(c, "St_CephOutdated", 1)}", HasText(c, "St_CephOutdated", 1));
        c.Fake("ceph=err");
        await c.Wait(ReloadAsync());
        c.Shot("ceph-status-err");
        var texts = TextBlocks(c).Select(t => t.Text ?? "").ToList();
        c.Check("Ceph 경고", "심각한 것부터, 음소거한 것은 접힘",
            string.Join(" / ", texts.Where(t => t.Contains("pgs") || t.Contains("osds down") || t.Contains("clock skew"))),
            texts.IndexOf(damaged) is >= 0 and var first && first < texts.IndexOf("1 osds down")
            && !HasTextPart(c, "clock skew") && HasText(c, "St_CephMuted", 1));
        c.Check("Ceph 요약", "모니터·매니저·PG·속도·복구",
            string.Join(" / ", texts.SkipWhile(t => t != L.T("St_CephServices"))),
            HasText(c, "St_CephQuorum", 2, 3) && HasText(c, "St_CephDaemons", 1, 1) && texts.Contains($"{L.T("St_CephPg_Critical")} 2")
            && HasText(c, "St_CephRate", Format.Bytes(52_428_800), 812) && HasText(c, "St_CephDegraded", 2150));

        SelectRow(c, damaged);
        c.Shot("ceph-status-detail");
        c.Check("경고 펼치기", "어느 PG 인지", $"{HasTextPart(c, detail)}", HasTextPart(c, detail));
        var reading = TextBlocks(c).First(t => t.Text == damaged);
        await c.Wait(ReloadAsync());
        c.Check("같은 상태를 다시 읽음", "읽던 경고를 새로 그리지 않음", $"{reading.IsEffectivelyVisible}", TextBlocks(c).Contains(reading));

        if (c.Session.Api.Ceph.Feature(nameof(CephApi.SetHealthMuteAsync)).IsAvailable)
        {
            ClearRequests(c);
            Click(c, "St_CephMute");
            c.WaitFor(() => Dialogs.Sheet is not null);
            Combo(c, "St_CephMuteFor").SelectedIndex = 3;
            CheckBoxOf(c, "St_CephMuteSticky").IsChecked = true;
            c.Pump(200);
            c.Shot("ceph-status-mute");
            Click(c, "Common_Ok");
            c.WaitFor(() => HasText(c, "St_CephMuted", 2));
            c.Check("음소거", "기간·계속을 담아 한 번, 더 묻지 않음", string.Join(", ", Requests(c).Select(Text)),
                Dialogs.Current is null && Requests(c).Select(Text).SequenceEqual(
                    ["PUT /cluster/ceph/health-mute/PG_DAMAGED value=1 ttl=1w sticky=1"]));

            ClearRequests(c);
            SelectRow(c, L.T("St_CephMuted", 2));
            c.Shot("ceph-status-muted");
            Click(c, "St_CephUnmute");
            Confirm(c);
            c.WaitFor(() => HasText(c, "St_CephMuted", 1));
            c.Check("음소거 풀기", "한 번", string.Join(", ", Requests(c).Select(Text)),
                Requests(c).Select(Text).SequenceEqual(["PUT /cluster/ceph/health-mute/PG_DAMAGED value=0"]));
        }
        else
        {
            c.Check("9.2 보다 낮은 서버", "음소거 단추가 없음", "-", Visible<Button>(c).All(b => LabelOf(b) != L.T("St_CephMute")));
        }

        c.Fake("ceph=fail");
        await c.Wait(ReloadAsync());
        c.Shot("ceph-status-fail");
        c.Check("잠깐 못 읽음", "까닭을 보이고 앞에서 읽은 값은 그대로", $"{HasTextPart(c, "timed out")} · {HasTextPart(c, damaged)}",
            HasTextPart(c, "timed out") && HasTextPart(c, damaged));
        c.Fake("ceph=ok");

        async Task ReloadAsync()
        {
            await Visible<CephStatusTab>(c).First().ReloadAsync();
            c.Pump(300);
        }
    }

    /// <summary>OSD — 상태에 맞는 작업만 할 수 있고, 딥 스크럽은 확인을 받는다. 자세한 정보는 카드로.</summary>
    private static async Task CephOsdAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        OpenSubTab(c, "CephTab_Osd");
        c.WaitFor(() => HasTextPart(c, "osd.3"));
        c.Shot("ceph-osd");

        SelectRow(c, "osd.3");
        c.Shot("ceph-osd-down");
        c.Check("내려간 OSD", "시작만 켜짐, 삭제는 뺀 뒤에", Enabled("NodeServices_Start", "NodeServices_Stop", "NodeServices_Restart", "Action_Delete"),
            CanDo("NodeServices_Start") && !CanDo("NodeServices_Stop") && !CanDo("NodeServices_Restart"));
        if (!c.Desktop) Dialogs.TryCancelCurrent();
        c.Pump(300);

        SelectRow(c, "osd.0");
        c.Check("도는 OSD", "중지·재시작만 켜짐", Enabled("NodeServices_Start", "NodeServices_Stop", "NodeServices_Restart", "Action_Delete"),
            !CanDo("NodeServices_Start") && CanDo("NodeServices_Stop") && CanDo("NodeServices_Restart") && !CanDo("Action_Delete"));
        if (!c.Desktop) Dialogs.TryCancelCurrent();
        c.Pump(300);

        ClearRequests(c);
        RowAction(c, "osd.0", "St_DeepScrub");
        c.WaitFor(() => Dialogs.Current is not null);
        c.Shot("ceph-osd-deep-scrub");
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0);
        c.Check("딥 스크럽", "확인 뒤 deep=1", string.Join(", ", Requests(c).Select(Text)),
            Requests(c).Select(Text).SequenceEqual(["POST /nodes/pve1/ceph/osd/0/scrub deep=1"]));

        c.Fake("ceph_unsafe=1");
        ClearRequests(c);
        RowAction(c, "osd.0", "NodeServices_Stop");
        CancelUnsafe("위험한 OSD 중지", "St_StopAnyway");
        DeleteRow(c, "osd.3");
        CancelUnsafe("위험한 OSD 삭제", "St_DeleteAnyway");
        c.Fake("ceph_unsafe=0");

        RowAction(c, "osd.1", "CephOsd_Details");
        c.WaitFor(() => HasText(c, "St_OsdNetwork"));
        c.Pump(300);
        c.Shot("ceph-osd-details");
        c.Check("OSD 자세한 정보", "일반·네트워크·장치 카드, 볼륨을 못 읽은 장치는 까닭",
            string.Join(" / ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("192.168") == true || t?.Contains("device") == true)),
            HasText(c, "St_OsdGeneral") && HasText(c, "St_OsdBlock") && HasText(c, "St_OsdDb") && HasTextPart(c, "no \"db\" device"));

        await BackAsync(c);
        foreach (var (version, osd, answer) in new[] { ("9.0.10", "osd.1", null), ("9.2.0", "osd.1", "GuestOptions_Yes"), ("9.2.0", "osd.0", "GuestOptions_No") })
        {
            await SetVersionAsync(c, version);
            RowAction(c, osd, "CephOsd_Details");
            c.WaitFor(() => HasText(c, "St_OsdNetwork"));
            c.Pump(300);
            c.Shot($"ceph-osd-encrypted-{version}-{osd}");
            c.Check($"{version} 의 {osd} 암호화", answer is null ? "알려 주지 않는 서버면 줄이 없음" : L.T(answer),
                string.Join(" / ", TextBlocks(c).Select(t => t.Text).SkipWhile(t => t != L.T("CephTab_Encrypted")).Take(2)),
                HasText(c, "CephTab_Encrypted") == answer is not null && (answer is null || HasText(c, answer)));
            await BackAsync(c);
        }

        await SetVersionAsync(c, "");

        void CancelUnsafe(string name, string confirmKey)
        {
            c.WaitFor(() => Dialogs.Current is not null);
            var asked = Dialogs.Current;
            asked?.CancelCommand.Execute(null);
            c.Pump(400);
            c.Check(name, "까닭과 위험 단추, 취소하면 보내지 않음", $"{asked?.Message.Replace('\n', ' ')} [{asked?.ConfirmText}] · 요청 {Requests(c).Count}개",
                asked is { IsDestructive: true } && asked.Message.Contains("would become offline") && asked.ConfirmText == L.T(confirmKey)
                && Dialogs.Sheet is null && Requests(c).Count == 0);
        }

        bool CanDo(string labelKey)
        {
            if (Visible<Button>(c).FirstOrDefault(b => LabelOf(b) == L.T(labelKey)) is { } button) return button.IsEffectivelyEnabled;

            foreach (var more in Visible<Button>(c).Where(b => b.Flyout is MenuFlyout).ToList())
            {
                var menu = (MenuFlyout)more.Flyout!;
                if (menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == L.T(labelKey)) is not { } item) continue;

                menu.ShowAt(more); // 메뉴는 열 때 켜고 끈다
                c.Pump(100);
                var enabled = item.IsEnabled;
                menu.Hide();
                return enabled;
            }

            return false; // 휴대폰의 시트에는 할 수 있는 작업만 있다
        }

        string Enabled(params string[] keys) => string.Join(", ", keys.Select(k => $"{L.T(k)} {(CanDo(k) ? "켜짐" : "꺼짐")}"));
    }

    /// <summary>플래그 — 하는 일을 읽고 켜며, 바꾼 것만 보낸다.</summary>
    private static async Task CephFlagsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        OpenSubTab(c, "CephFlags_Tab");
        c.WaitFor(() => HasTextPart(c, "noout"));
        c.Shot("ceph-flags");

        Click(c, "CephFlags_Change");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        CheckBoxOf(c, "noout").IsChecked = true;
        c.Pump(200);
        c.Shot("ceph-flags-change");
        c.Check("플래그 설명", "이름 아래에 하는 일", $"{HasText(c, "St_CephFlag_noout")}", HasText(c, "St_CephFlag_noout"));
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.WaitFor(() => Dialogs.Current is not null);
        Confirm(c);
        c.WaitFor(() => Requests(c).Count > 0 && Dialogs.Sheet is null);
        c.Check("플래그 바꾸기", "바꾼 noout 만", string.Join(", ", Requests(c).Select(Text)),
            Requests(c).Select(Text).SequenceEqual(["PUT /cluster/ceph/flags noout=1"]));
    }

    /// <summary>순차 재시작 — 막는 경고와 대상 수를 먼저 보이고, 강제는 켰을 때만. 심각한 문제면 보낼 수 없다.</summary>
    private static async Task CephRestartAsync(CheckContext c)
    {
        if (!c.Session.Api.Ceph.Feature(nameof(CephApi.ClusterRestartBulkAsync)).IsAvailable) return; // 9.2+

        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        OpenSubTab(c, "CephFlags_Tab");
        c.WaitFor(() => HasTextPart(c, "noout"));
        Open();
        c.Shot("ceph-restart-warn");
        c.Check("재시작을 막는 경고", "경고와 옛 버전 OSD 수·시간", string.Join(" / ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("OSD") == true)),
            HasTextPart(c, "1 osds down") && HasText(c, "St_RestartOutdated", 1, 4, 2) && CheckBoxOf(c, "St_RestartForce").IsChecked == false);

        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Shot("ceph-restart-refused");
        c.Check("강제를 켜지 않고 확인", "보내지 않고 까닭", $"'{SheetError(c)}' 요청 {Requests(c).Count}",
            SheetError(c) == L.T("St_RestartNeedsForce") && Requests(c).Count == 0);
        CheckBoxOf(c, "St_RestartForce").IsChecked = true;
        Send();
        c.Check("강제로 재시작", "force=1", string.Join(", ", Requests(c).Select(Text)),
            Requests(c).Select(Text).SequenceEqual(
                ["POST /cluster/ceph/restart-bulk service-type=osd only-outdated=1 dry-run=0 force=1"]));

        Open();
        Combo(c, "Table_Type").SelectedIndex = 1;
        CheckBoxOf(c, "St_RestartForce").IsChecked = true;
        c.Pump(200);
        c.Shot("ceph-restart-mon");
        c.Check("모니터 재시작", "OSD 만의 칸은 없음", $"{HasText(c, "CephRestart_OnlyOutdated")}",
            !HasText(c, "St_RestartOutdated", 1, 4, 2) && !Visible<CheckBox>(c).Any(b => LabelOf(b) == L.T("CephRestart_OnlyOutdated")));
        ClearRequests(c);
        Send();
        c.Check("모니터 재시작 요청", "only-outdated 를 켜지 않음", string.Join(", ", Requests(c).Select(Text)),
            Requests(c).Select(Text).SequenceEqual(
                ["POST /cluster/ceph/restart-bulk service-type=mon only-outdated=0 dry-run=0 force=1"]));

        c.Fake("ceph=err");
        c.Fake("ceph_versions=fail");
        Open();
        c.Shot("ceph-restart-blocked");
        c.Check("심각한 문제", "확인이 꺼지고 강제 칸도 없음, 버전을 모르면 최대 수", $"확인 {Ok().IsEffectivelyEnabled}",
            !Ok().IsEffectivelyEnabled && HasText(c, "St_RestartAtMost", 4, 8)
            && !Visible<CheckBox>(c).Any(b => LabelOf(b) == L.T("St_RestartForce")));
        CheckBoxOf(c, "CephRestart_DryRun").IsChecked = true;
        c.Pump(200);
        c.Check("시험 실행", "상태와 상관없이 할 수 있음", $"확인 {Ok().IsEffectivelyEnabled}", Ok().IsEffectivelyEnabled);
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        c.Fake("ceph=fail");
        Open();
        c.Shot("ceph-restart-unread");
        c.Check("상태를 못 읽음", "까닭을 알리고 막지 않음", $"확인 {Ok().IsEffectivelyEnabled}",
            HasTextPart(c, "rados_connect failed") && Ok().IsEffectivelyEnabled);
        Dialogs.TryCancelCurrent();
        c.Pump(300);
        c.Fake("ceph=ok");
        c.Fake("ceph_versions=ok");

        void Open()
        {
            Action(c, "CephRestart_Cluster");
            c.WaitFor(() => Dialogs.Sheet is not null);
            c.Pump(400);
        }

        void Send()
        {
            Click(c, "Common_Ok");
            c.WaitFor(() => Dialogs.Current is not null);
            Confirm(c);
            c.WaitFor(() => Dialogs.Sheet is null && Requests(c).Count > 0);
            c.Pump(800);
        }

        Button Ok() => Visible<Button>(c).Last(b => LabelOf(b) == L.T("Common_Ok"));
    }

    /// <summary>풀 — 규칙·PG 를 정해 만들고, 위험한 최소 복제 수를 알리며, 바꾼 칸만 보낸다.</summary>
    private static async Task CephPoolsAsync(CheckContext c)
    {
        await OpenNodeAsync(c, "pve1", "DcTab_Ceph");
        OpenSubTab(c, "CephTab_Pools");
        c.WaitFor(() => HasTextPart(c, "vm-pool"));
        c.Shot("ceph-pools");
        c.Check("풀 목록", "사용률과 복제 수/최소", string.Join(" / ", TextBlocks(c).Select(t => t.Text).Where(t => t?.Contains("41.2") == true || t?.Contains("3/2") == true)),
            HasTextPart(c, "41.2") && HasTextPart(c, "3/2"));

        Click(c, "Action_Add");
        c.WaitFor(() => Dialogs.Sheet is not null);
        c.Pump(300);
        Type(c, Field(c, "Table_Name"), "ssd pool");
        Type(c, Field(c, "CephTab_MinSize"), "1");
        c.Pump(200);
        c.Shot("ceph-pool-risky");
        c.Check("최소 복제 수 1", "데이터를 잃을 수 있다고 알림", $"{HasTextPart(c, L.T("St_PoolRisky"))}", HasTextPart(c, L.T("St_PoolRisky")));
        Type(c, Field(c, "CephTab_MinSize"), "2");
        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(300);
        c.Shot("ceph-pool-add");
        ClearRequests(c);
        Click(c, "Common_Ok");
        c.Pump(300);
        c.Check("이름에 공백", "보내지 않고 까닭", $"'{SheetError(c)}'", SheetError(c) == L.T("St_PoolBadName") && Requests(c).Count == 0);
        Type(c, Field(c, "Table_Name"), "ssd-pool");
        c.Check("CRUSH 규칙", "고르지 않으면 서버 기본값", Combo(c, "CephTab_CrushRule").SelectedItem as string ?? "-",
            Combo(c, "CephTab_CrushRule").SelectedItem as string == L.T("St_PoolRuleDefault"));
        Combo(c, "CephTab_CrushRule").SelectedItem = "only-ssd";
        Type(c, Field(c, "CephTab_PgNum"), "32");
        Type(c, Field(c, "St_PoolTargetSize"), "500");
        Send();
        c.Check("규칙·PG 를 정해 만들기", "crush_rule=only-ssd pg_num=32 target_size=500G", string.Join(", ", Requests(c).Select(Text)),
            Requests(c).Select(Text).SequenceEqual(
            [
                "POST /nodes/pve1/ceph/pool name=ssd-pool size=3 min_size=2 pg_autoscale_mode=on add_storages=1 crush_rule=only-ssd pg_num=32 target_size=500G"
            ]) && !HasText(c, "St_PoolRisky"));

        RowAction(c, "vm-pool", "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is not null);
        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(300);
        c.Shot("ceph-pool-edit");
        Field(c, "CephPool_TargetRatio").Text = "";
        ClearRequests(c);
        Send();
        c.Check("목표 비율 비우기", "0 을 보내고 나머지 칸은 보내지 않음", string.Join(", ", Requests(c).Select(Text)),
            Requests(c).Select(Text).SequenceEqual(["PUT /nodes/pve1/ceph/pool/vm-pool target_size_ratio=0"]));

        RowAction(c, "archive-data", "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is not null);
        CheckBoxOf(c, "FormDialog_Advanced").IsChecked = true;
        c.Pump(300);
        c.Shot("ceph-pool-erasure");
        c.Check("이레이저 코딩 풀", "복제 수·규칙 칸이 없고 까닭을 적음", $"{HasText(c, "St_PoolErasure")}",
            HasText(c, "St_PoolErasure") && FieldOrNull(c, "CephTab_Size") is null && !Visible<ComboBox>(c).Any(b => b.SelectedItem as string == "archive-data"));
        Dialogs.TryCancelCurrent();
        c.Pump(300);

        void Send()
        {
            Click(c, "Common_Ok");
            c.WaitFor(() => Dialogs.Current is not null);
            Confirm(c);
            c.WaitFor(() => Dialogs.Sheet is null && Requests(c).Count > 0);
            c.Pump(1200);
        }
    }

    // ---------------------------------------------------------------- 게스트 파일

    /// <summary>게스트 파일 — 연결을 끊으면 앞의 목록과 안내가 남지 않고, 도구 줄 단추에서 누른 키는 그 단추가 받는다.</summary>
    private static async Task GuestFilesAsync(CheckContext c)
    {
        await OpenGuestFilesAsync(c, 100);
        c.WaitFor(() => Listed(c));
        if (c.Desktop)
        {
            var panel = Visible<GuestFilesPanel>(c).Single();
            var other = new Window { Content = new DialogLayer() };
            other.Show();
            var answer = Drop(c, panel, await DraggedAsync(c, "a.txt"));
            c.WaitFor(() => Dialogs.IsDialogOpen);
            c.Check("다른 창을 쓰다가 파일을 놓기", "놓은 창에서 올릴지 묻고, 원본에는 복사했다고만 알린다", $"놓은 창 {DialogLayer.IsOpenIn(c.Window)} · 다른 창 {DialogLayer.IsOpenIn(other)} · {answer}",
                DialogLayer.IsOpenIn(c.Window) && answer == DragDropEffects.Copy);
            Dialogs.TryCancelCurrent();
            other.Close();
            Drop(c, panel, await DraggedAsync(c, "사진/"));
            c.Pump(500);
            c.Check("폴더만 놓기", "0개를 올릴지 묻지 않고, 폴더는 올릴 수 없다고 알린다", $"묻는 창 {Dialogs.IsDialogOpen} · {Dialogs.ToastText}",
                !Dialogs.IsDialogOpen && Dialogs.ToastText == L.T("Transfer_NoFolders"));
            if (Dialogs.IsDialogOpen) Dialogs.TryCancelCurrent();
            c.Pump(300);
            FileKeys(c);
        }

        ClickMenuItem(c, Tip(c, "Guest2_FilesMethod"), L.T("Files_Ftp"));
        c.WaitFor(() => Dialogs.Sheet is not null);
        Click(c, "Common_Cancel");
        c.WaitFor(() => HasText(c, "Guest2_FilesNotConnected"));
        ToggleHidden(c);
        c.Shot("files-disconnected");
        c.Check("연결을 끊고 [숨김 파일]", "앞에서 읽은 목록이 되살아나지 않음", $"옛 목록 {Listed(c)}",
            !Listed(c) && HasText(c, "Guest2_FilesNotConnected"));
        ToggleHidden(c);
        if (c.Desktop)
        {
            c.Window.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
            c.Pump(300);
            var path = Visible<TextBox>(c).FirstOrDefault(box => box.Text?.StartsWith('/') == true)?.Text;
            c.Check("연결을 끊고 Ctrl+L", "앞 연결의 경로가 적힌 칸이 열리지 않음", path ?? "없음", path is null);
        }

        await BackAsync(c);

        c.Fake("exec_blocked=1");
        await OpenGuestFilesAsync(c, 101);
        c.WaitFor(() => HasText(c, "GuestFiles_ExecBlockedTitle"));
        c.Shot("files-blocked");
        ClickMenuItem(c, Tip(c, "Guest2_FilesMethod"), "SFTP");
        c.WaitFor(() => HasText(c, "Sftp_UseForGuest"));
        await BackAsync(c);
        c.Shot("files-blocked-sftp");
        c.Check("막힌 게스트에서 SFTP 를 고르다 그만둠", "에이전트 안내가 남지 않음", $"안내 {HasText(c, "GuestFiles_ExecBlockedTitle")}",
            !HasText(c, "GuestFiles_ExecBlockedTitle") && HasText(c, "Guest2_FilesNotConnected"));
        c.Fake("exec_blocked=0");
    }

    /// <summary>고른 파일이나 폴더를 열지 못함(오프라인인 클라우드 파일 등) — 화면은 그대로 있고 까닭을 알린다.</summary>
    private static async Task BrokenPicksAsync(CheckContext c)
    {
        BrokenPicker.Use(c.Window);
        await OpenGuestFilesAsync(c, 100);
        c.WaitFor(() => Listed(c));
        ClickAt(c, Tip(c, "GuestFiles_Upload"));
        c.WaitFor(() => AppServices.Dialogs.ToastText is not null, 3000);
        c.Shot("파일 — 올리기");
        c.Check("파일 — 올리기", "까닭을 알림", $"{AppServices.Dialogs.ToastText}", AppServices.Dialogs.ToastText == L.T("FormDialog_FileReadFailed", BrokenPicker.Reason));
        if (c.Desktop)
        {
            Refresh();
            SelectRow(c, "README.txt");
            c.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            c.Pump(300);
            ClickAt(c, Tip(c, "GuestFiles_Download"));
            Told("파일 — 여러 개 받기");
        }

        Refresh();
        c.Fake("exec_empty=1"); // 받기는 곧 끝나고, 고른 곳에 쓰는 데서 실패한다
        SelectRow(c, "notes.md");
        ClickAt(c, Tip(c, "GuestFiles_Download"));
        Told("파일 — 하나 받기");
        if (c.Desktop) // 폴더는 tar 로 받는다
        {
            SelectRow(c, "etc");
            ClickAt(c, Tip(c, "GuestFiles_Download"));
            c.Pump(500);
            var saving = $"{BrokenPicker.Saving?.SuggestedFileName} · {BrokenPicker.Saving?.DefaultExtension}";
            c.Check("파일 — 폴더 받기", "권하는 이름과 형식이 모두 tar", saving, saving == "etc.tar · tar");
        }

        c.Fake("exec_empty=0");
        await BackAsync(c);

        _ = (Task)typeof(AppServices).Assembly.GetType("ProxmoxClient.UI.Views.Files.SftpProfilesWindow")!.GetMethod("ShowAsync")!.Invoke(null, [null, AppServices.Navigator])!;
        c.Pump(800);
        ClickAt(c, SubTab(c, "Sftp_Accounts"));
        Click(c, "Sftp_Add");
        Combo(c, "Sftp_Authentication").SelectedIndex = 1;
        c.Pump(300);
        Click(c, "Sftp_Browse");
        Told("SFTP 설정 — 키 찾아보기");
        BrokenPicker.Use(c.Window, opens: 2);
        var picked = Enumerable.Range(0, 2).Select(_ =>
        {
            Click(c, "Sftp_Browse");
            c.Pump(500);
            return Visible<TextBox>(c).First(box => box.Text?.EndsWith("report.pdf") == true).Text!;
        }).ToList();
        c.Check("이름이 같은 키를 두 번 고르기", "앞에 고른 파일을 덮지 않음", string.Join(" · ", picked), picked.Distinct().Count() == 2 && picked.All(File.Exists));
        BrokenPicker.Use(c.Window);
        Click(c, "Sftp_KeySetup");
        c.WaitFor(() => HasText(c, "SshSetup_GenerationTab"));
        c.Pump(500);
        ClickAt(c, SubTab(c, "SshSetup_RegistrationTab"));
        c.Pump(300);
        Click(c, "Sftp_Browse");
        Told("SSH 키 설정 — 찾아보기");
        BrokenPicker.Remove(c.Window);

        void Refresh()
        {
            ClickAt(c, Tip(c, "GuestFiles_Refresh"));
            c.WaitFor(() => !Shows(c, BrokenPicker.Reason));
            c.Pump(500);
        }

        void Told(string name)
        {
            c.WaitFor(() => Shows(c, BrokenPicker.Reason), 3000);
            c.Shot(name);
            c.Check(name, "까닭을 알림", Shows(c, BrokenPicker.Reason) ? "알림" : "알리지 않음", Shows(c, BrokenPicker.Reason));
        }
    }

    private static bool Listed(CheckContext c) => TextBlocks(c).Any(t => t.Text == "etc");

    private static void ToggleHidden(CheckContext c)
    {
        if (c.Desktop) ClickAt(c, Tip(c, "GuestFiles_ShowHidden"));
        else ClickMenuItem(c, Tip(c, "Common_More"), L.T("GuestFiles_ShowHidden"));
    }

    private static void FileKeys(CheckContext c)
    {
        SelectRow(c, "etc");
        var hidden = Tip(c, "GuestFiles_ShowHidden");
        Press(c, PhysicalKey.Space, hidden);
        c.Check("폴더를 고른 채 [숨김 파일]에서 Space", "숨김만 바뀌고 폴더는 그대로", $"{Folder(c)} · .bashrc {HasTextPart(c, ".bashrc")}",
            Folder(c) == "/" && !HasTextPart(c, ".bashrc"));
        Press(c, PhysicalKey.Space, hidden);

        SelectRow(c, "etc");
        var method = Tip(c, "Guest2_FilesMethod");
        Press(c, PhysicalKey.Enter, method);
        c.Shot("files-method-key");
        c.Check("폴더를 고른 채 연결 방식에서 Enter", "메뉴가 열리고 폴더는 그대로", $"{Folder(c)} · 메뉴 {method.Flyout!.IsOpen}", Folder(c) == "/" && method.Flyout.IsOpen);
        method.Flyout.Hide();
        c.Pump(300);

        SelectRow(c, "etc");
        Press(c, PhysicalKey.Enter);
        c.WaitFor(() => Folder(c) == "/etc");
        c.Pump(500);
        Press(c, PhysicalKey.ArrowDown);
        Press(c, PhysicalKey.Space);
        c.WaitFor(() => Folder(c).StartsWith("/etc/"));
        c.Check("목록에서 Enter·Space", "고른 폴더로, 이어서 그 아래로", Folder(c), Folder(c).StartsWith("/etc/"));
    }

    private static void Press(CheckContext c, PhysicalKey key, Control? on = null)
    {
        on?.Focus();
        c.Window.KeyPressQwerty(key, RawInputModifiers.None);
        c.Window.KeyReleaseQwerty(key, RawInputModifiers.None);
        c.Pump(500);
    }

    /// <summary>주소 표시줄의 마지막 조각 — 풍선 도움말이 그 폴더의 전체 경로다.</summary>
    private static string Folder(CheckContext c) =>
        Visible<Button>(c).Select(b => ToolTip.GetTip(b) as string).LastOrDefault(tip => tip?.StartsWith('/') == true) ?? "-";

    private static Button Tip(CheckContext c, string key) => Visible<Button>(c).First(b => ToolTip.GetTip(b) as string == L.T(key));

    /// <summary>파일 화면을 열고 에이전트로 읽는 것을 허락한다.</summary>
    private static async Task OpenGuestFilesAsync(CheckContext c, int vmid)
    {
        await OpenAsync(c, vmid, c.Desktop ? "summary" : "files");
        if (c.Desktop) OpenTab(c, "GuestFiles_Toggle");
        Confirm(c);
    }

    /// <summary>SFTP 설정 — SSH 키 설정을 다녀와도 적던 계정이 남고, 새 키로 저장해 연결을 고를 수 있다.</summary>
    private static async Task SftpSettingsAsync(CheckContext c)
    {
        var before = c.Nav.CurrentPage;
        var key = Path.Combine(AppServices.ProfilesDirectory!, "id_check"); // 검사가 끝나면 함께 지우는 폴더
        var chosen = OpenSettings();
        ClickAt(c, SubTab(c, "Sftp_Accounts"));
        Click(c, "Sftp_Add");
        Fill("Sftp_ProfileName", "배포 계정");
        Fill("Sftp_User", "deploy");
        Click(c, "Sftp_KeySetup");
        c.WaitFor(() => HasText(c, "SshSetup_GenerationTab"));
        c.Pump(300);

        // 작업 알림에서 연 로그처럼 위에 다른 화면이 떴다 가도 닫힌 것이 아니다
        await c.Wait(AppServices.Navigator.PushViewAsync("다른 화면", new Border()));
        await BackAsync(c);
        ClickAt(c, SubTab(c, "SshSetup_GenerationTab"));
        Type(c, Visible<TextBox>(c).First(box => box.Text?.Contains("id_") == true), key);
        Click(c, "SshSetup_Generate");
        c.WaitFor(() => HasText(c, "SshSetup_Generated", key), 30000);
        c.Shot("sftp-key-made");
        if (c.Desktop) Click(c, "Sftp_Close");
        else await BackAsync(c);
        c.WaitFor(() => HasText(c, "Sftp_UseForGuest"));
        c.Pump(500);
        c.Shot("sftp-key-back");
        var kept = Visible<TextBox>(c).Select(box => box.Text ?? "").ToList();
        c.Check("SSH 키를 만들고 돌아옴", "적던 이름·사용자와 새 키 경로", string.Join(" / ", kept),
            !chosen.IsCompleted && kept.Contains("배포 계정") && kept.Contains("deploy") && kept.Contains(key));

        Click(c, "Sftp_SaveProfile");
        c.WaitFor(() => HasText(c, "Sftp_Saved"));
        ClickAt(c, SubTab(c, "Sftp_Connections"));
        Click(c, "Sftp_Add");
        Fill("Sftp_ProfileName", "web-01");
        Fill("Sftp_Host", "192.168.10.21");
        c.Shot("sftp-connection");
        Click(c, "Sftp_UseForGuest");
        c.WaitFor(() => c.Nav.CurrentPage == before);
        c.Pump(500);
        var result = $"{chosen.GetType().GetProperty("Result")!.GetValue(chosen)}";
        var saved = new ConsoleSettingsStore().LoadAsync().GetAwaiter().GetResult().SftpAccounts.Values.Single(a => a.Name == "배포 계정");
        c.Check("[이 게스트에 연결]", "새 키로 저장한 계정의 접속을 돌려주고 닫힘", $"{result} · {saved.UserName} {saved.PrivateKeyPath}",
            c.Nav.CurrentPage == before && result.Contains("배포 계정") && saved.PrivateKeyPath == key);

        if (!c.Desktop) return; // 휴대폰은 [닫기]가 없다 — 뒤로 가기로 닫는다

        // 키 설정의 [닫기]를 두 번 누르면 두 번째는 넘어오는 화면의 [닫기]에 닿는다
        chosen = OpenSettings();
        ClickAt(c, SubTab(c, "Sftp_Accounts"));
        var close = CloseButton();
        Click(c, "Sftp_KeySetup");
        c.WaitFor(() => HasText(c, "SshSetup_GenerationTab"));
        c.Pump(500);
        foreach (var button in new[] { CloseButton(), close }) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        c.WaitFor(() => HasText(c, "Sftp_KeySetup"));
        c.Pump(500);
        var stays = !chosen.IsCompleted;
        Click(c, "Sftp_Close");
        c.WaitFor(() => c.Nav.CurrentPage == before);
        c.Check("[닫기]를 두 번 누름", "화면이 넘어가는 동안 누른 것은 버리고, 다시 누르면 닫힘", $"남음 {stays} · 닫힘 {c.Nav.CurrentPage == before}",
            stays && c.Nav.CurrentPage == before && chosen.IsCompleted);

        // 앱 안에서만 여는(internal) 화면이라 이름으로 찾아 연다
        Task OpenSettings()
        {
            var shown = (Task)typeof(AppServices).Assembly.GetType("ProxmoxClient.UI.Views.Files.SftpProfilesWindow")!.GetMethod("ShowAsync")!.Invoke(null, [null, AppServices.Navigator])!;
            c.Pump(800);
            return shown;
        }

        Button CloseButton() => Visible<Button>(c).First(b => LabelOf(b) == L.T("Sftp_Close"));

        // 이름표와 칸이 한 줄로 놓여 있다 — 이름표 바로 다음 칸
        void Fill(string label, string text)
        {
            var name = TextBlocks(c).First(t => t.Text == L.T(label));
            var parts = ((Panel)name.Parent!).Children;
            Type(c, (TextBox)parts[parts.IndexOf(name) + 1], text);
        }
    }

    // ---------------------------------------------------------------- 도우미

    /// <summary>그 버전의 서버처럼 답하게 한다 — 비우면 원래 버전.</summary>
    private static async Task SetVersionAsync(CheckContext c, string version)
    {
        c.Fake("pve_version=" + version);
        await c.Wait(c.Session.Api.GetVersionAsync());
    }

    private static List<string> ServerLog(string prefix)
    {
        var args = Environment.GetCommandLineArgs();
        using var file = new FileStream(args[Array.IndexOf(args, "--serverlog") + 1], FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return [.. new StreamReader(file).ReadToEnd().Split('\n').Where(line => line.StartsWith(prefix, StringComparison.Ordinal))];
    }

    private static void EditRow(CheckContext c, string storage)
    {
        SelectRow(c, storage);
        Click(c, "Action_Edit");
        c.WaitFor(() => Dialogs.Sheet is not null && HasText(c, "DcStorage_EditTitle", storage));
        if (Visible<CheckBox>(c).FirstOrDefault(b => b.Content as string == L.T("FormDialog_Advanced")) is { } advanced)
            advanced.IsChecked = true;
        c.Pump(200);
    }

    private static void CheckSent(CheckContext c, string name, string expected)
    {
        ClearRequests(c);
        Click(c, "Common_Ok");
        Confirm(c);
        c.WaitFor(() => Dialogs.Sheet is null);
        var sent = string.Join(" / ", Requests(c).Select(r =>
            string.Join(" ", r.Where(p => p.Key is not ("method" or "path" or "digest")).Select(p => $"{p.Key}={p.Value}"))));
        c.Check(name, $"{expected} 만", sent, sent == expected);
        c.Pump(300);
    }

    private static bool HasTextPart(CheckContext c, string part) => TextBlocks(c).Any(t => t.Text?.Contains(part) == true);

    internal static void DeleteRow(CheckContext c, string text) => RowAction(c, text, "Action_Delete");

    /// <summary>줄을 골라 작업을 누른다 — 휴대폰은 카드의 상세 시트에, PC 에서 자리가 모자라면 [더보기]에 있다.</summary>
    private static void RowAction(CheckContext c, string text, string labelKey)
    {
        SelectRow(c, text);
        Action(c, labelKey);
    }

    private static void Action(CheckContext c, string labelKey)
    {
        if (Visible<Button>(c).Any(b => LabelOf(b) == L.T(labelKey))) Click(c, labelKey);
        else ClickMenu(c, "GuestLife_MoreMenu", labelKey);
    }

    private static void OpenSubTab(CheckContext c, string tabKey)
    {
        c.WaitFor(() => SubTabs(c).Any(tab => LabelOf(tab) == L.T(tabKey)));
        ClickAt(c, SubTab(c, tabKey));
        c.Pump(800);
    }
}
