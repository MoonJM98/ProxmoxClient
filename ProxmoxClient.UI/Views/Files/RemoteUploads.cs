using Avalonia.Threading;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Files;
using ProxmoxClient.Core.Models;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>
///     터미널·콘솔에서 파일 보내기 — 지금 보는 곳(노드·CT·VM)에 올리고 그곳에서의 경로를 돌려준다.
///     원격에서 도는 프로그램(Claude Code 등)은 이 기기의 클립보드를 볼 수 없어, 그림도 파일로 올려 경로를 넘긴다.
///     통로는 파일 화면과 같다(노드·CT 는 노드 셸, VM 은 게스트 에이전트, 게스트마다 정해 둔 SFTP 등).
/// </summary>
/// <param name="guest">노드 셸이면 null.</param>
internal sealed class RemoteUploads(ProxmoxApiClient api, string node, PveResource? guest) : IDisposable
{
    /// <summary>묻지 않기로 했어도 이보다 크면 다시 묻는다 — /tmp 는 메모리에 있을 수 있다(Debian 13).</summary>
    private const long AlwaysAskBytes = 100 * 1024 * 1024;

    /// <summary>이만큼 쓰지 않으면 연결을 끊는다 — 보이지 않는 셸을 서버에 오래 남기지 않는다.</summary>
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(2);

    private readonly GuestFileConnections _connections = Connections(api, node, guest);
    private IGuestFileSystem? _remote;
    private int _uses;
    private bool _skipAsking;
    private bool _disposed;

    /// <summary>받는 곳.</summary>
    public string Place { get; } = guest is null ? L.T("Transfer_Node", node) : $"{guest.VmId} · {guest.Name}";

    /// <summary>올린 뒤 어떻게 되는지 — 묻는 창에 보인다. 처음 값은 터미널의 것.</summary>
    public string Hint { get; init; } = L.T("Transfer_Hint");

    /// <summary>올릴 폴더 — 묻는 창에서 바꾸면 이어서 쓴다. 처음에는 null.</summary>
    public string? Folder { get; private set; }

    private static GuestFileConnections Connections(ProxmoxApiClient api, string node, PveResource? guest)
    {
        guest ??= new PveResource { Kind = ResourceKind.Lxc, VmId = ContainerFileSystem.NodeItself, Name = node, Node = node };
        return new GuestFileConnections(api, guest, FilesModule.DefaultSftp(api, guest));
    }

    /// <summary>
    ///     보낸다 — 무엇을 어디에 올리는지 묻고(묻지 않기로 했으면 바로) 올린 파일들의 경로를 돌려준다.
    ///     취소했거나 실패했으면 빈 목록(실패는 알린 뒤다). 넘긴 파일은 여기서 닫는다.
    /// </summary>
    public async Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<LocalFile> files, Navigator navigator)
    {
        _connections.Navigator = navigator;
        try
        {
            if (files.Count == 0 || !await PrepareAsync()) return [];
            if (_skipAsking && files.Sum(f => f.Length) <= AlwaysAskBytes)
            {
                var sent = await RunAsync(L.T("Transfer_Sending", Place), new FileTransfer([.. files.Select(f => f.Name)], navigator.Window),
                    ct => UploadAsync(files, Folder!, null, ct));
                _skipAsking = sent is not null; // 안 됐으면 다음에는 묻는다 — 폴더를 고칠 수 있게
                return sent ?? [];
            }

            if ((Folder ?? await DefaultFolderAsync()) is not { } folder) return [];

            var sheet = new SendFilesSheet(this, files, folder);
            await sheet.ShowAsync();
            if (sheet.Paths.Count > 0) (Folder, _skipAsking) = (sheet.Folder, sheet.SkipAsking);
            return sheet.Paths;
        }
        finally
        {
            foreach (var file in files) await file.DisposeAsync();
        }
    }

    /// <summary>노드 셸을 쓸 수 없는 계정은 SFTP 로 올린다 — 접속을 정한 적이 없으면 먼저 고르게 한다.</summary>
    private async Task<bool> PrepareAsync()
    {
        return !await _connections.NeedsSftpProfileAsync()
               || await AppServices.Dialogs.ConfirmAsync(L.T("Transfer_Title"), L.T("Transfer_NeedsSftp", Place), L.T("Transfer_ChooseSftp"))
               && await _connections.SelectAsync(GuestFileTransport.Sftp, configure: true);
    }

    /// <summary>진행을 보이며 한다. 취소했거나 실패했으면 null(실패는 알린 뒤다).</summary>
    private async Task<T?> RunAsync<T>(string doing, CancellationTokenSource source, Func<CancellationToken, Task<T>> work) where T : class
    {
        using var cancel = source;
        using var busy = AppServices.Dialogs.ShowBusy(doing, cancel.Cancel);
        try
        {
            return await work(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) // 고른 파일의 오류까지 — 안드로이드에서는 IOException 이 아니다
        {
            await Ask.ErrorAsync(L.T("Transfer_Failed", Place, ErrorText.Describe(ex)));
            return null;
        }
    }

    /// <summary>폴더에 올리고 경로를 돌려준다. 이미 있는 이름은 덮어쓰지 않고 번호를 붙인다.</summary>
    internal async Task<IReadOnlyList<string>> UploadAsync(IReadOnlyList<LocalFile> files, string folder,
        IProgress<long>? progress, CancellationToken ct)
    {
        using var flow = WriteConfirmation.Begin(L.T("Transfer_Title"), confirmed: true);
        try
        {
            var remote = await ConnectAsync(ct);
            var taken = (await remote.ListAsync(folder, ct)).Select(e => e.Name).ToHashSet(remote.NameComparer);
            var paths = new List<string>();
            long sent = 0;
            foreach (var file in files)
            {
                var name = GuestPaths.FreeName(file.Name, taken);
                taken.Add(name);
                var before = sent;
                await using var stream = await file.OpenAsync();
                await remote.UploadAsync(folder, name, stream, file.Length,
                    progress is null ? null : new Progress<long>(bytes => progress.Report(before + bytes)), ct);
                sent += file.Length;
                paths.Add(GuestPaths.Native(remote.Combine(folder, name)));
            }

            CloseWhenIdle();
            return paths;
        }
        catch
        {
            Close(); // 끊긴 연결일 수 있다 — 다음에는 새로 연다
            throw;
        }
    }

    private async Task<IGuestFileSystem> ConnectAsync(CancellationToken ct)
    {
        _uses++;
        _remote ??= await _connections.OpenAsync(ct);
        if (!_disposed) return _remote;

        Close(); // 연결하는 사이 화면을 닫았다
        throw new OperationCanceledException();
    }

    /// <summary>처음 올릴 폴더 — 연결해 봐야 아는 곳에 연결하지 못했으면 null.</summary>
    private async Task<string?> DefaultFolderAsync()
    {
        var windows = await IsWindowsAsync();
        var transport = (await _connections.LoadAsync()).EffectiveTransport;
        // 게스트에서 쓰는 경로와 다르다 — SMB 는 \\서버\공유, FTP 는 계정마다 다른 뿌리, Windows 의 SFTP 는 /C:/…
        if (transport is GuestFileTransport.Smb or GuestFileTransport.Ftp || transport == GuestFileTransport.Sftp && windows)
            return await RunAsync(L.T("GuestFiles_Connecting"), new CancellationTokenSource(), async ct =>
            {
                var home = (await ConnectAsync(ct)).HomePath;
                CloseWhenIdle();
                return home;
            });

        return windows ? @"C:\Users\Public\Downloads" : "/tmp"; // Windows 의 임시 폴더는 쓰는 사람이 열어 볼 수 없다
    }

    /// <summary>모르면 아니라고 보고, 틀리면 묻는 창에서 고친다.</summary>
    private async Task<bool> IsWindowsAsync()
    {
        if (guest is not { Kind: ResourceKind.Qemu }) return false;

        try
        {
            var config = await api.GetGuestConfigAsync(guest.Node, guest.Kind, guest.VmId);
            return config.GetValueOrDefault("ostype")?.StartsWith('w') == true;
        }
        catch (Exception ex) when (GuestFilesPanel.IsExpected(ex))
        {
            return false;
        }
    }

    private void CloseWhenIdle()
    {
        var used = _uses;
        _ = Task.Delay(IdleTime).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (used == _uses) Close();
        }), TaskScheduler.Default);
    }

    private void Close()
    {
        _remote?.Dispose();
        _remote = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Close();
    }
}
