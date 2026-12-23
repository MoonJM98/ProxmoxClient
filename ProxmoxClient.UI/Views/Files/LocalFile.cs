using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ProxmoxClient.UI.Views.Storage;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>원격으로 보낼 이 기기의 파일 하나 — 끌어다 놓거나 고른 파일, 클립보드의 그림(PNG 로 보낸다).</summary>
internal sealed class LocalFile : IAsyncDisposable
{
    private readonly Func<Task<Stream>> _open;
    private readonly IAsyncDisposable? _source;

    private LocalFile(string name, long length, Func<Task<Stream>> open, IAsyncDisposable? source = null)
    {
        Name = name;
        Length = length;
        _open = open;
        _source = source;
    }

    public string Name { get; }

    public long Length { get; }

    /// <summary>클립보드의 그림 — 보내기 전에 보여 준다.</summary>
    public Bitmap? Picture { get; private init; }

    /// <summary>처음부터 읽는 새 스트림 — 받은 쪽이 닫는다.</summary>
    public Task<Stream> OpenAsync() => _open();

    /// <summary>그림은 버리지 않는다 — 클립보드가 가진 것일 수 있다.</summary>
    public ValueTask DisposeAsync() => _source?.DisposeAsync() ?? ValueTask.CompletedTask;

    /// <summary>파일들 — 폴더는 뺀다.</summary>
    public static async Task<IReadOnlyList<LocalFile>> FromAsync(IEnumerable<IStorageItem> items)
    {
        var files = new List<LocalFile>();
        foreach (var file in items.OfType<IStorageFile>())
        {
            var source = await UploadSource.OfAsync(file);
            files.Add(new LocalFile(file.Name, source.Length, source.OpenAsync, source));
        }

        return files;
    }

    public static async Task<LocalFile> FromAsync(Bitmap picture)
    {
        var png = await Task.Run(() =>
        {
            using var stream = new MemoryStream();
            picture.Save(stream, PngBitmapEncoderOptions.Default);
            return stream.ToArray();
        });
        return new LocalFile($"paste-{DateTime.Now:yyyyMMdd-HHmmss}.png", png.Length,
            () => Task.FromResult<Stream>(new MemoryStream(png))) { Picture = picture };
    }

    /// <summary>클립보드의 파일들.</summary>
    public static async Task<IReadOnlyList<LocalFile>> CopiedFilesAsync(IClipboard clipboard)
    {
        return await FromAsync(await clipboard.TryGetFilesAsync() ?? []);
    }

    /// <summary>클립보드의 그림(화면 캡처 등).</summary>
    public static async Task<IReadOnlyList<LocalFile>> CopiedPictureAsync(IClipboard clipboard)
    {
        return await clipboard.TryGetBitmapAsync() is { } picture ? [await FromAsync(picture)] : [];
    }

    /// <summary>파일 선택기에서 고른 파일들.</summary>
    public static async Task<IReadOnlyList<LocalFile>> PickAsync(Control owner, string title)
    {
        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { CanOpen: true } provider) return [];

        return await FromAsync(await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = true
        }));
    }
}
