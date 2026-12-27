using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ProxmoxClient.Core.Files;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

namespace ProxmoxClient.UI.Views.Files;

/// <summary>원격으로 보내기 전에 묻는 창 — 무엇을 어디에 올리는지 보이고, 올리는 동안 보낸 양을 보인다.</summary>
internal sealed class SendFilesSheet : FormSheet
{
    private const int MaxListed = 5;

    private readonly RemoteUploads _uploads;
    private readonly IReadOnlyList<LocalFile> _files;
    private readonly long _total;
    private readonly FormInput _folder;
    private readonly CheckBox _skip = new() { Content = L.T("Transfer_SkipAsking") };

    public SendFilesSheet(RemoteUploads uploads, IReadOnlyList<LocalFile> files, string folder)
        : base(L.T(files is [{ Picture: not null }] ? "Transfer_TitlePicture" : "Transfer_Title"), "Transfer_Send")
    {
        _uploads = uploads;
        _files = files;
        _total = files.Sum(f => f.Length);
        _folder = new FormInput(new FormField
        {
            Key = "folder", LabelKey = "Transfer_Folder", Initial = folder, Required = true,
            Check = path => GuestPaths.IsFull(path) ? null : L.T("Transfer_FullPath", folder)
        }, () => new Dictionary<string, string>());

        if (files is [{ Picture: { } picture }])
            Body.Add(new Border
            {
                Background = Brushes.Black, CornerRadius = new CornerRadius(6), ClipToBounds = true,
                Child = new Image { Source = picture, MaxHeight = 220, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }
            });
        Body.Add(new TextBlock { Text = Describe(files), TextWrapping = TextWrapping.Wrap });
        Body.Add(new TextBlock
        {
            Text = L.T("Transfer_To", uploads.Place), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        Body.Add(_folder);
        Body.Add(new TextBlock { Text = uploads.Hint, Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap });
        Body.Add(_skip);
    }

    /// <summary>올린 파일들의 원격 경로 — 올리지 않았으면 비어 있다.</summary>
    public IReadOnlyList<string> Paths { get; private set; } = [];

    public string Folder => _folder.Value.Trim();

    public bool SkipAsking => _skip.IsChecked == true;

    public Task ShowAsync() => RunAsync();

    protected override bool Check() => _folder.Check();

    protected override async Task SendAsync()
    {
        using var cancel = new FileTransfer([.. _files.Select(f => f.Name)], Navigator.For(this).Window);
        CancelSending = cancel.Cancel;
        var progress = new Progress<long>(sent => ShowProgress((double)sent / Math.Max(1, _total), Format.UsedOf(sent, _total)));
        try
        {
            Paths = await _uploads.UploadAsync(_files, Folder, progress, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // 취소 — 아무것도 넣지 않고 닫는다
        }
    }

    private static string Describe(IReadOnlyList<LocalFile> files)
    {
        var lines = files.Take(MaxListed).Select(f => $"{f.Name} · {Format.Bytes(f.Length)}");
        return string.Join('\n', files.Count > MaxListed ? lines.Append(L.T("Transfer_More", files.Count - MaxListed)) : lines);
    }
}
