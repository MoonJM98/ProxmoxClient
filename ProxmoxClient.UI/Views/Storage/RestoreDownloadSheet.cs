using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ProxmoxClient.Core.Api;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Platform;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Storage;

/// <summary>백업 속의 받을 것.</summary>
/// <param name="Size">바이트 수. 폴더처럼 모르면 0.</param>
/// <param name="CanTar">폴더를 tar.zst 로도 받을 수 있는 서버인가.</param>
/// <param name="Download">첫 인자는 tar.zst 로 받을지.</param>
internal sealed record RestoreEntry(
    string Name, bool IsFolder, long Size, bool CanTar, Func<bool, Stream, IProgress<long>, CancellationToken, Task> Download);

/// <summary>
///     백업 속 파일·폴더 받기 — 폴더는 묶는 형식을 고르고, 받을 곳을 정하면 그 자리에서 받은 양과 속도를 보인다.
///     고를 형식이 없으면 받을 곳만 묻고 바로 받는다.
/// </summary>
internal sealed class RestoreDownloadSheet : FormSheet
{
    private const string Zip = "zip";
    private const string Tar = "tar.zst";

    private readonly object? _owner;
    private readonly RestoreEntry _entry;
    private readonly FormInput? _format;
    private IStorageFile? _target;
    private string? _saved;

    private RestoreDownloadSheet(object? owner, RestoreEntry entry) : base(L.T("Rs_DownloadTitle", entry.Name), "FileRestore_Download")
    {
        _owner = owner;
        _entry = entry;
        if (entry.IsFolder && entry.CanTar)
        {
            _format = new FormInput(new FormField
            {
                Key = "tar", LabelKey = "Rs_ArchiveFormat", Kind = FormFieldKind.Choice, Initial = Zip,
                Choices = [(Zip, "Rs_ArchiveZip"), (Tar, "Rs_ArchiveTar")]
            }, () => new Dictionary<string, string>());
            Body.Add(_format);
        }
        else if (entry.Size > 0)
        {
            Body.Add(new TextBlock { Text = L.T("St_UploadSize", Format.Bytes(entry.Size)), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap });
        }
    }

    /// <summary>폴더를 묶을 형식 — 파일이면 null.</summary>
    private string? Archive => _format?.Value ?? (_entry.IsFolder ? Zip : null);

    /// <summary>받아 저장하고 결과 글을 돌려준다. 그만두면 null.</summary>
    public static async Task<string?> ShowAsync(object? owner, RestoreEntry entry)
    {
        var sheet = new RestoreDownloadSheet(owner, entry);
        if (sheet._format is null && (sheet._target = await sheet.PickAsync()) is null) return null;

        var closed = sheet.RunAsync();
        if (sheet._target is not null) await sheet.SubmitAsync();
        await closed;
        return sheet._saved;
    }

    protected override bool Check() => true;

    protected override async Task SendAsync()
    {
        var target = _target ?? await PickAsync() ?? throw new WriteCancelledException("GET", _entry.Name);
        _target = null; // 실패한 뒤 다시 받을 때는 받을 곳도 다시 고른다

        using var cancel = new FileTransfer([_entry.Name], Navigator.For(this).Window);
        CancelSending = cancel.Cancel;
        long? size = _entry.Size > 0 ? _entry.Size : null;
        var meter = new TransferMeter(size);
        var progress = new Progress<long>(received =>
        {
            if (meter.Describe(received) is { } text) ShowProgress((double)received / size, text);
        });
        try
        {
            var bytes = await SaveAsync(target, file => _entry.Download(Archive == Tar, file, progress, cancel.Token));
            _saved = L.T("FileRestore_Saved", LocalPath(target) ?? target.Name,
                TableFormats.Bytes(bytes.ToString(CultureInfo.InvariantCulture)));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 멈춘 것이라 알릴 결과가 없다
        }
    }

    private Task<IStorageFile?> PickAsync()
    {
        var name = Archive is { } archive ? $"{_entry.Name}.{archive}" : _entry.Name;
        return StorageFiles.PickSaveAsync(_owner, StorageFiles.SafeFileName(name), Archive);
    }

    /// <summary>다 받은 뒤에만 고른 파일이 된다 — 받다 실패하거나 멈추면 있던 파일은 그대로다. 돌려주는 것은 크기.</summary>
    private async Task<long> SaveAsync(IStorageFile target, Func<Stream, Task> download)
    {
        // 폴더는 몇십 GB 일 수도 있다 — 임시 폴더보다 넉넉한, 고른 자리에 받는다
        var local = LocalPath(target);
        using var temp = local is null ? new TempFolder() : null;
        var partial = local is null ? Path.Combine(temp!.Folder, "part") : local + ".part";
        try
        {
            await using (var file = File.Create(partial))
            {
                await download(file);
                if (IsCutShort(file))
                    throw new InvalidOperationException(L.T("Rs_DownloadShort", Format.Bytes(file.Length), L.T("TaskType_pbs-download")));
            }

            var size = new FileInfo(partial).Length;
            if (local is not null)
            {
                File.Move(partial, local, overwrite: true);
                return size;
            }

            await using var input = File.OpenRead(partial);
            await using var output = await target.OpenWriteAsync();
            await input.CopyToAsync(output);
            return size;
        }
        finally
        {
            File.Delete(partial);
        }
    }

    /// <summary>서버는 꺼내다 실패해도 알리지 않고 보내다 만다. tar.zst 는 끝을 알아볼 수 없어 빈 것만 가린다.</summary>
    private bool IsCutShort(Stream file)
    {
        if (!_entry.IsFolder) return file.Length < _entry.Size;
        if (file.Length < 32) return true; // 폴더 이름 하나만 담아도 이보다 크다
        if (Archive == Tar) return false;

        var end = new byte[22]; // zip 은 목차가 끝났다는 기록으로 끝난다
        file.Seek(-end.Length, SeekOrigin.End);
        file.ReadExactly(end);
        return !end.AsSpan().StartsWith("PK\u0005\u0006"u8);
    }

    private static string? LocalPath(IStorageFile target) => PlatformInfo.WritesPickedFilesOnly ? null : target.TryGetLocalPath();
}
