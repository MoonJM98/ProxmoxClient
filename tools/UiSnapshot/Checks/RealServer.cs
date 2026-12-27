using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.ViewModels;
using ProxmoxClient.UI.Views.Console;
using ProxmoxClient.UI.Views.Controls;
using ProxmoxClient.UI.Views.Terminal;
using static UiSnapshot.Checks.Screen;

namespace UiSnapshot.Checks;

/// <summary>
///     실제 PVE 에 저장해 본다 — 하나만 고쳤을 때 나머지 설정이, 셸로 올린 파일이 그대로인지 서버에서 읽어 본다.
///     Program.cs 의 RealPveCheck 가 부른다(이름이 Checks 로 끝나면 가짜 서버로 돌리는 run-checks.sh 가 고른다).
/// </summary>
public sealed partial class RealServer(CheckContext c, string node, bool hasCt, Func<string, string> exec)
{
    private const string Comment = "e2e 설명";

    /// <summary>두 배치가 같은 서버를 차례로 쓴다 — 만드는 것의 이름을 나눈다.</summary>
    private readonly string _mode = c.Desktop ? "desktop" : "mobile";

    public async Task RunAsync()
    {
        var home = c.Nav.CurrentPage;
        foreach (var (name, check) in new (string, Func<Task>)[]
                 {
                     ("dns", DnsAsync), ("bridge", BridgeAsync), ("acme", AcmeAsync), ("token", TokenAsync), ("realm", RealmAsync),
                     ("disk", DiskInUseAsync), ("restore", RestoreAsync), ("upload", UploadsAsync), ("cpulimit", CpuLimitAsync),
                     ("clipboard", ClipboardAsync)
                 })
        {
            try
            {
                await check();
            }
            catch (Exception ex)
            {
                c.Shot($"real-{name}-stuck");
                Console.WriteLine(ex.StackTrace);
                c.Check(name, "끝까지 진행", $"{ex.GetType().Name}: {ex.Message}", false);
                for (var i = 0; i < 5 && AppServices.Dialogs.HandleBack(); i++)
                {
                    c.Pump(300);
                    AppServices.Dialogs.Current?.ConfirmCommand.Execute(null); // 적던 것을 버릴지 물으면 버린다
                    c.Pump(300);
                }
            }

            await HomeAsync(c, home);
        }
    }

    // ---------------------------------------------------------------- 설정

    private async Task DnsAsync()
    {
        var before = Servers();
        await OpenNodeAsync(c, node, "NodeTab_Dns");
        c.WaitFor(() => Shows(c, before[0]));
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "NodeDns_Server3") is not null);
        Type(c, Field(c, "GuestSettingsWindow_25"), _mode + ".example.com");
        c.Shot("real-dns");
        Save();
        var file = exec("cat /etc/resolv.conf");
        c.Check("dns-search-only", "검색 도메인만 바뀌고 DNS 서버는 남는다", file,
            file.Contains($"search {_mode}.example.com") && Servers().SequenceEqual(before));

        List<string> Servers() => [.. Regex.Matches(exec("cat /etc/resolv.conf"), @"^nameserver\s+(\S+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value)];
    }

    /// <summary>적용은 하지 않는다 — 서버가 적용 전에 적어 두는 파일로 본다.</summary>
    private async Task BridgeAsync()
    {
        await OpenNodeAsync(c, node, "NodeTab_Network");
        c.WaitFor(() => Shows(c, "vmbr0"));
        NodeChecks.EditInterface(c, "vmbr0");
        Type(c, Field(c, "Table_Comment"), Comment);
        c.Shot("real-bridge");
        Save();
        var file = Pending();
        c.Check("bridge-comment-only", "VLAN 인식이 켜지지 않고 나머지 줄은 그대로", file,
            file.Contains("#" + Comment) && file.Contains("bridge-ports none") && file.Contains("bridge-fd 0") && !file.Contains("vlan"));

        ToggleVlan();
        var on = Pending();
        ToggleVlan();
        var off = Pending();
        c.Check("bridge-vlan-aware", "켜고 끌 수 있다", $"켬: {on} · 끔: {off}", on.Contains("bridge-vlan-aware yes") && !off.Contains("vlan"));
        exec($"pvesh delete /nodes/{node}/network");

        string Pending() => exec("sed -n '/vmbr0/,$p' /etc/network/interfaces.new");

        void ToggleVlan()
        {
            NodeChecks.EditInterface(c, "vmbr0");
            ClickAt(c, CheckBoxOf(c, "NodeNetwork_VlanAware"));
            Save();
        }
    }

    private async Task AcmeAsync()
    {
        exec("pvenode config set --acme domains=a.example.com --acmedomain0 domain=b.example.com --acmedomain1 domain=c.example.com");
        await OpenNodeAsync(c, node, "NodeTab_Certificates");
        c.WaitFor(() => Shows(c, "pve-ssl.pem"));
        NodeChecks.OpenAcme(c);
        Type(c, Field(c, L.T("Nh_AcmeDomain", 1)), _mode + ".example.com");
        c.Shot("real-acme");
        Save();
        var config = exec("pvenode config get");
        c.Check("acme-one-domain", "고친 도메인만 바뀐다", config,
            config.Contains("domains=a.example.com") && config.Contains($"{_mode}.example.com") && config.Contains("c.example.com") && !config.Contains("b.example.com"));
    }

    private async Task TokenAsync()
    {
        var id = "keep-" + _mode;
        var expire = DateTimeOffset.UtcNow.AddDays(40).ToUnixTimeSeconds() / 86400 * 86400 + 12345; // 0시가 아닌 때
        exec($"pveum user token add root@pam {id} --expire {expire} --comment before");
        await OpenDatacenterAsync(c, "DcTab_Users");
        c.WaitFor(() => Shows(c, "root@pam"));
        SelectRow(c, "root@pam");
        SecurityChecks.Act(c, "DcTokens_Button");
        c.WaitFor(() => Shows(c, id));
        c.Pump(300);
        EditComment(id);
        var token = Get($"/access/users/root@pam/token/{id}");
        c.Check("token-comment-only", $"만료 {expire} 이 그대로", $"{token}",
            token.GetProperty("comment").GetString() == Comment && token.GetProperty("expire").GetRawText().Trim('"') == $"{expire}");
    }

    /// <summary>옛 방식(secure 1)으로 적힌 LDAPS 영역.</summary>
    private async Task RealmAsync()
    {
        var id = "old-" + _mode;
        exec($"pveum realm add {id} --type ldap --server1 ldap.example.com --base_dn dc=example,dc=com --user_attr uid --secure 1");
        var before = Get("/access/domains/" + id);
        await OpenDatacenterAsync(c, "DcTab_Realms");
        c.WaitFor(() => Shows(c, id));
        EditComment(id);
        var after = Get("/access/domains/" + id);
        c.Check("realm-comment-only", "암호화와 나머지 설정이 그대로", $"{Rest(before)} → {Rest(after)}",
            Rest(before) == Rest(after) && Rest(after).Contains("secure=1") && after.GetProperty("comment").GetString() == Comment);

        static string Rest(JsonElement realm) => string.Join(' ', realm.EnumerateObject().Where(p => p.Name is not ("comment" or "digest"))
            .OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}={p.Value}"));
    }

    private async Task DiskInUseAsync()
    {
        await OpenStorageAsync(c, "local", "StorageContent_Images");
        c.WaitFor(() => Shows(c, "vm-100-disk-0"));
        StorageChecks.DeleteRow(c, "vm-100-disk-0");
        c.WaitFor(() => AppServices.Dialogs.Current is not null);
        c.Shot("real-disk-in-use");
        var asked = AppServices.Dialogs.Current;
        c.Check("disk-in-use", "쓰는 게스트를 알리고 지우지 않는다", $"{asked?.Message}",
            asked?.Message.Contains("scsi0") == true && asked.ConfirmText == L.T("Phone_OpenGuest") && exec("qm config 100").Contains("vm-100-disk-0"));
        asked?.CancelCommand.Execute(null);
        c.Pump(300);
    }

    // ---------------------------------------------------------------- 복원

    private async Task RestoreAsync()
    {
        var note = "e2e-vm-" + _mode;
        exec($"vzdump 100 --storage local --mode stop --compress 0 --notes-template {note}");
        var original = exec("qm config 100");
        await c.Wait(c.Cluster.RefreshAsync(false));
        await OpenAsync(c, 100, "backup");
        Click(c, "BackupList_Tab");
        var vmid = OpenRestore(note);
        c.Shot("real-restore");
        Save(closes: false);
        var ended = Ended();
        c.Check("restore-new-id", "새 번호로 복원되고 원본은 그대로", $"{vmid} · {ended}",
            ended == "TASK OK" && vmid != "100" && exec($"qm config {vmid}").Contains("name: e2e-vm") && exec("qm config 100") == original);
        await BackAsync(c);

        // 방금 만든 것 위에 덮어쓴다 — 이름을 적어야 하고, 9.3 은 고유 ID 가 다르다고 한 번 더 묻는다
        exec($"qm set {vmid} --name e2e-old --memory 128");
        for (var i = 0; i < 30 && c.Cluster.Guests.All(g => g.Name != "e2e-old"); i++) // 목록의 이름은 서버에서 조금 늦게 바뀐다
        {
            c.Pump(1000);
            await c.Wait(c.Cluster.RefreshAsync(false));
        }

        OpenRestore(note);
        Type(c, Field(c, "BackupList_TargetId"), vmid);
        Click(c, "Common_Ok");
        c.WaitFor(() => FieldOrNull(c, AskName("e2e-old")) is not null);
        var allow = Visible<CheckBox>(c).FirstOrDefault(b => b.Content as string == L.T("Bk_AllowOtherGuest"));
        if (allow is not null) ClickAt(c, allow);
        Type(c, Field(c, AskName("e2e-old")), "e2e-old");
        c.Shot("real-restore-overwrite");
        Submit(c);
        ended = Ended();
        var restored = exec($"qm config {vmid}");
        c.Check("restore-overwrite", "백업 때의 설정으로 돌아가고 원본은 그대로", $"다른 게스트인지 {(allow is null ? "묻지 않음" : "물음")} · {ended}",
            ended == "TASK OK" && restored.Contains("name: e2e-vm") && restored.Contains("memory: 256") && exec("qm config 100") == original);
        exec($"qm destroy {vmid} --purge");
        await BackAsync(c);
        await BackAsync(c);
        if (!hasCt) return;

        note = "e2e-ct-" + _mode;
        exec($"vzdump 200 --storage local --mode suspend --compress 0 --notes-template {note}");
        original = exec("pct config 200");
        await OpenAsync(c, 200, "backup");
        Click(c, "BackupList_Tab");
        vmid = OpenRestore(note);
        Save(closes: false);
        ended = Ended();
        c.Check("restore-ct-new-id", "새 번호로 복원되고 원본은 그대로", $"{vmid} · {ended}",
            ended.StartsWith("TASK") && !ended.Contains("ERROR") && vmid != "200" && exec($"pct config {vmid}").Contains("hostname: e2e-ct") && exec("pct config 200") == original);
        exec($"pct destroy {vmid} --purge");
    }

    private string OpenRestore(string note)
    {
        c.WaitFor(() => Shows(c, note));
        SelectRow(c, note);
        if (NodeChecks.HasButton(c, "BackupList_Restore")) Click(c, "BackupList_Restore");
        else ClickMenu(c, "GuestLife_MoreMenu", "BackupList_Restore");
        c.WaitFor(() => FieldOrNull(c, "BackupList_TargetId") is not null);
        return Field(c, "BackupList_TargetId").Text!;
    }

    /// <summary>열린 작업 로그가 끝날 때까지 — 마지막 줄을 돌려준다.</summary>
    private string Ended()
    {
        string? last = null;
        for (var i = 0; i < 240 && last is null; i++)
        {
            TablesChecks.RunTimers(c, 1000); // 로그는 타이머로 이어 읽는다
            last = (c.Nav.CurrentPage?.DataContext as TaskLogViewModel)?.Lines.LastOrDefault(l => l.StartsWith("TASK "));
            if (AppServices.Dialogs.Sheet is not null && SheetErrors(c).Count > 0) break;
        }

        return last ?? "끝나지 않음: " + string.Join(" / ", SheetErrors(c));
    }

    // ---------------------------------------------------------------- 셸로 올리기

    private async Task UploadsAsync()
    {
        await UploadAsync("node", ConsoleTarget.ForNode(node), null, "cat");
        if (hasCt) await UploadAsync("ct", ConsoleTarget.ForGuest(node, ResourceKind.Lxc, 200), Guest(c, 200), "pct exec 200 -- cat");
    }

    /// <summary>그림을 Alt+V 로, 파일을 끌어다 놓아 올린다 — 서버의 파일이 보낸 것과 같아야 한다.</summary>
    private async Task UploadAsync(string name, ConsoleTarget target, PveResource? guest, string cat)
    {
        var terminal = new TerminalViewModel(c.Session.Api, target, name, guest, c.Session);
        await c.Wait(AppServices.Navigator.PushAsync(terminal));
        var page = (TerminalPage)c.Nav.CurrentPage!;
        c.WaitFor(() => terminal.IsConnected, 20000);
        c.Pump(1500);
        page.Terminal.Send("\r", false); // CT 콘솔은 무엇이든 눌러야 프롬프트를 다시 그린다
        c.WaitFor(() => Written().EndsWith('#') || Written().EndsWith("login:"), 15000);
        page.Terminal.FocusInput();

        await c.Window.Clipboard!.SetBitmapAsync(UploadsChecks.Picture());
        c.Window.KeyPress(Key.V, RawInputModifiers.Alt, PhysicalKey.None, null);
        c.Window.KeyRelease(Key.V, RawInputModifiers.Alt, PhysicalKey.None, null);
        var path = Sent(PastedImage(), $"real-upload-{name}");
        using var picture = new Bitmap(new MemoryStream(Convert.FromBase64String(exec($"{cat} {path} | base64 -w0"))));
        c.Check($"upload-image-{name}", "붙여넣은 240×120 그림", $"{path} · {picture.PixelSize}", picture.PixelSize is { Width: 240, Height: 120 });

        var file = Path.Combine(AppServices.ProfilesDirectory!, $"e2e-{_mode}-{name}.bin");
        File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(3_000_000));
        var dragged = c.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(file));
        await c.Wait(dragged);
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(dragged.Result!));
        Drop(c, page.Terminal, data);
        path = Sent(new Regex($@"/tmp/{Regex.Escape(Path.GetFileName(file))}"), $"real-drop-{name}");
        var (sent, got) = (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))), exec($"{cat} {path} | sha256sum"));
        c.Check($"upload-file-{name}", "끌어다 놓은 3MB 파일의 해시가 같다", $"{path} · {got}", got.StartsWith(sent));
        page.Terminal.Send("\u0015", false); // 입력 줄을 비운다
        c.Pump(300);

        string Sent(Regex path, string shot)
        {
            c.WaitFor(() => AppServices.Dialogs.Sheet is not null);
            c.Pump(300);
            c.Shot(shot + "-ask");
            Click(c, "Transfer_Send");
            c.WaitFor(() => path.IsMatch(Written()) || SheetErrors(c).Count > 0, 120000);
            c.Shot(shot);
            return path.Match(Written()) is { Success: true } found
                ? found.Value
                : throw new InvalidOperationException($"경로가 들어오지 않음: {SheetError(c)} · 화면 {Written()}");
        }

        // 화면 폭을 넘어 접힌 줄을 이어 붙인다
        string Written()
        {
            var buffer = page.Terminal.Buffer;
            lock (buffer.Gate)
                return string.Concat(Enumerable.Range(0, buffer.Rows).Select(r => string.Concat(buffer.GetVisibleLine(r, 0).Cells.Where(cell => cell.Width != 0)
                    .Select(cell => char.ConvertFromUtf32(cell.Rune == 0 ? ' ' : cell.Rune))).TrimEnd()));
        }
    }

    [GeneratedRegex(@"/tmp/paste-[\w.-]+?\.png")]
    private static partial Regex PastedImage();

    // ---------------------------------------------------------------- CPU 제한·클립보드

    /// <summary>코어 수 없이 CPU 제한만 둔 CT — 서버는 코어 수를 1.5 로 준다.</summary>
    private async Task CpuLimitAsync()
    {
        if (!hasCt) return;

        exec("pct set 200 --delete cores --cpulimit 1.5");
        var given = "";
        for (var i = 0; i < 40 && given != "1.5"; i++) // 서버가 목록에 옮길 때까지
        {
            c.Pump(1000);
            given = Get("/cluster/resources --type vm").EnumerateArray().First(g => g.GetProperty("vmid").GetInt32() == 200).GetProperty("maxcpu").GetRawText();
        }

        await c.Wait(c.Cluster.RefreshAsync(false));
        c.Check("ct-cpu-limit", "목록이 읽히고 2코어로 보인다", $"서버 {given} · 앱 {Guest(c, 200).CpuCount}", given == "1.5" && Guest(c, 200).CpuCount == 2);
        exec("pct set 200 --cores 1 --delete cpulimit");
    }

    /// <summary>VNC 콘솔의 [클립보드 켜기] — 디스플레이의 종류는 그대로 두고 클립보드만 바꾼다. 껐다 켜면 이어진 것으로 안다.</summary>
    private async Task ClipboardAsync()
    {
        exec("qm start 100");
        try
        {
            await c.Wait(c.Cluster.RefreshAsync(false));
            var console = await ConnectAsync();
            await StateAsync(console); // 메뉴가 물어보는 것과 같다 — 다 물은 뒤라야 상태 줄이 바로 나온다
            ClickAt(c, Visible<FloatingBubble>(c).Single());
            c.Shot("real-clipboard-menu");
            ClickMenu(c, "Con_Clipboard", "Rem_ClipNotLinked");
            c.WaitFor(() => AppServices.Dialogs.Current is not null);
            c.Shot("real-clipboard-ask");
            Confirm(c);
            c.WaitFor(() => Shows(c, L.T("Rem_ClipShareSet")), 20000);
            c.Shot("real-clipboard");
            var config = exec("qm config 100");
            var pending = await StateAsync(console);
            await BackAsync(c);

            exec("qm stop 100");
            exec("qm start 100");
            await c.Wait(c.Cluster.RefreshAsync(false));
            var linked = await StateAsync(await ConnectAsync());
            await BackAsync(c);
            c.Check("vnc-clipboard", "디스플레이는 std 그대로, 껐다 켠 뒤에 이어진다", $"{Regex.Match(config, "vga: .*")} · 켠 직후 {pending} · 껐다 켠 뒤 {linked}",
                config.Contains("vga: std,clipboard=vnc") && pending == ClipboardLink.NeedsRestart && linked == ClipboardLink.Linked);
        }
        finally // 다음 검사는 꺼진 VM 에서 시작한다
        {
            exec("qm stop 100");
            exec("qm set 100 --vga std");
        }

        async Task<ConsoleViewModel> ConnectAsync()
        {
            await c.Wait(ConsoleLauncher.OpenGuestAsync(c.Session, Guest(c, 100)));
            var vm = (ConsoleViewModel)((ConsolePage)c.Nav.CurrentPage!).DataContext!;
            c.WaitFor(() => vm.IsConnected, 30000);
            c.Pump(1000);
            if (AppServices.Dialogs.IsSheetOpen) AppServices.Dialogs.HandleBack(); // 처음 여는 손가락 화면의 안내
            c.Pump(300);
            return vm;
        }

        async Task<ClipboardLink> StateAsync(ConsoleViewModel vm)
        {
            await c.Wait(vm.Clipboard);
            return vm.Clipboard.Result;
        }
    }

    // ---------------------------------------------------------------- 도우미

    private JsonElement Get(string path) => JsonDocument.Parse(exec($"pvesh get {path} --output-format json").Split("\nSTDERR")[0]).RootElement;

    private void EditComment(string row)
    {
        SelectRow(c, row);
        Click(c, "Action_Edit");
        c.WaitFor(() => FieldOrNull(c, "Table_Comment") is not null);
        c.Pump(300);
        Type(c, Field(c, "Table_Comment"), Comment);
        Save();
    }

    /// <summary>[확인]을 누르고, 물으면 진행한다.</summary>
    /// <param name="closes">창이 닫히면 끝 — 아니면 화면이 넘어가는 작업이다.</param>
    private void Save(bool closes = true)
    {
        var dialogs = AppServices.Dialogs;
        Submit(c);
        c.WaitFor(() => dialogs.Current is not null || dialogs.Sheet is null || SheetErrors(c).Count > 0, 20000);
        if (dialogs.Current is not null) Confirm(c);
        c.WaitFor(() => dialogs.Sheet is null || SheetErrors(c).Count > 0, 20000);
        if (dialogs.Sheet is not null) throw new InvalidOperationException("저장되지 않음: " + SheetError(c));
        if (closes) c.Pump(1000);
    }
}
