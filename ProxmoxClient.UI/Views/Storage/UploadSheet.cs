using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Storage;
using ProxmoxClient.UI.Localization;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.UI.Views.Storage;

/// <summary>올릴 파일 — 보낼 때마다 새로 연다(취소하거나 실패한 뒤 다시 올릴 수 있게).</summary>
public sealed record UploadFile(string Name, long Length, Func<Task<Stream>> OpenAsync);

/// <summary>저장소의 한 콘텐츠(iso·vztmpl·import) 자리.</summary>
public sealed record UploadTarget(ProxmoxApiClient Api, string Node, string Storage, string Content);

/// <summary>
///     올리기 창 — 저장할 이름과 크기, 남은 공간을 보고 [올리기]를 누르면 그 자리에서 보낸 양과 속도를 보인다.
///     [올리기]가 곧 확인이라 다시 묻지 않는다.
/// </summary>
public sealed class UploadSheet : FormSheet
{
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TextInterval = TimeSpan.FromMilliseconds(500);

    private readonly UploadTarget _target;
    private readonly UploadFile _file;
    private readonly FormInput _name;
    private readonly FormInput _checksum;
    private readonly AdvancedToggle _advanced = new();
    private readonly NoticeBar _warning = new();
    private readonly TextBlock _space = new() { Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap };
    private readonly Queue<(TimeSpan At, long Sent)> _recent = new();
    private HashSet<string> _existing = [];
    private readonly List<string> _shortages = [];
    private TimeSpan _shownAt;
    private string? _upid;

    private UploadSheet(UploadTarget target, UploadFile file) : base(L.T("StorageUpload_Button"), "StorageUpload_Button")
    {
        _target = target;
        _file = file;
        _name = new FormInput(TransferFields.Name(target.Api, target.Content, file.Name), () => new Dictionary<string, string>());
        _checksum = new FormInput(TransferFields.Checksum(), () => new Dictionary<string, string>());
        _name.Changed += ShowWarnings;
        _advanced.IsCheckedChanged += (_, _) => _checksum.IsVisible = _advanced.IsChecked == true;
        _checksum.IsVisible = _advanced.IsChecked == true;
        _space.Text = L.T("St_UploadSize", Format.Bytes(file.Length));
        Body.AddRange([
            _name, _space, new TextBlock { Text = L.T("St_UploadVia"), Classes = { "subtle" }, TextWrapping = TextWrapping.Wrap },
            _warning, _checksum
        ]);
        Options.Add(_advanced);
        // 올릴 수 없는 형식이면 바로 알린다 — 글자 칸이 처음 값을 알린(문제를 지우는) 다음에
        Dispatcher.UIThread.Post(() => _name.Check());
    }

    /// <summary>창을 띄우고, 올리면 서버가 저장소로 옮기는 작업까지 기다린다. 올리지 않고 닫으면 null.</summary>
    public static async Task<string?> ShowAsync(UploadTarget target, UploadFile file)
    {
        var sheet = new UploadSheet(target, file);
        _ = sheet.LoadSpaceAsync();
        if (!await sheet.RunAsync()) return null;

        return sheet._upid is { } upid
            ? await RunTaskAsync(target.Api, Task.FromResult(upid), "StorageUpload_Done")
            : L.T("StorageUpload_Cancelled");
    }

    protected override bool Check()
    {
        var checksumOk = _checksum.Check();
        if (!checksumOk) _advanced.IsChecked = true;
        return _name.Check() && checksumOk;
    }

    protected override async Task SendAsync()
    {
        using var cancel = new CancellationTokenSource();
        CancelSending = cancel.Cancel;
        _recent.Clear();
        _shownAt = TimeSpan.Zero;
        var clock = Stopwatch.StartNew();
        (string, string)? checksum = _checksum.Value is { Length: > 0 } text ? (text, TransferFields.Algorithm(text)!) : null;
        using var flow = WriteConfirmation.Begin(L.T("StorageUpload_Button"), confirmed: true);
        try
        {
            _upid = await _target.Api.UploadToStorageAsync(_target.Node, _target.Storage, _target.Content, await _file.OpenAsync(),
                _file.Length, _name.Value, checksum, new Progress<double>(sent => ShowSent(clock.Elapsed, sent)), cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _upid = null;
        }
    }

    /// <summary>비율 · 보낸 양 · 최근 몇 초의 속도 · 남은 시간.</summary>
    private void ShowSent(TimeSpan at, double fraction)
    {
        var sent = (long)(fraction * _file.Length);
        if (sent >= _file.Length)
        {
            ShowProgress(1, L.T("St_UploadFinishing"));
            return;
        }

        if (_recent.Count > 0 && at - _shownAt < TextInterval) return;

        _shownAt = at;
        _recent.Enqueue((at, sent));
        while (at - _recent.Peek().At > SpeedWindow) _recent.Dequeue();
        var (since, before) = _recent.Peek();
        var speed = at > since ? (sent - before) / (at - since).TotalSeconds : 0;
        var text = $"{Format.Percent(fraction * 100)} · {Format.UsedOf(sent, _file.Length)}";
        if (speed > 0)
            text += $" · {L.T("St_PerSecond", Format.Bytes((long)speed))} · {L.T("St_TimeLeft", TimeLeft((_file.Length - sent) / speed))}";
        ShowProgress(fraction, text);
    }

    /// <summary>5초·1분 단위로 올린다 — 속도가 조금 흔들려도 글자가 따라 흔들리지 않게.</summary>
    private static string TimeLeft(double seconds)
    {
        var rounded = (long)Math.Ceiling(seconds / 5) * 5;
        return rounded < 60 ? Format.Duration(TimeSpan.FromSeconds(rounded)) : Format.Uptime(rounded + 59);
    }

    /// <summary>올린 뒤에야 알게 될 것을 먼저 본다 — 저장소와 서버의 남은 공간, 같은 이름의 파일. 못 읽은 것은 건너뛴다.</summary>
    private async Task LoadSpaceAsync()
    {
        var (api, node, storage, content) = _target;
        await TryAsync(async () =>
        {
            var free = long.Parse(Value(await api.Storage.StatusAsync(node, storage), "avail"));
            _space.Text = L.T("St_UploadSizeAndFree", Format.Bytes(_file.Length), storage, Format.Bytes(free));
            if (free < _file.Length) _shortages.Add(L.T("St_UploadStorageFull", storage));
        });
        await TryAsync(async () =>
        {
            var free = (await api.GetNodeStatusAsync("localhost")).RootFsAvailableBytes;
            if (free > 0 && free < _file.Length) _shortages.Add(L.T("St_UploadServerFull", Format.Bytes(free)));
        });
        await TryAsync(async () => _existing = (await api.Storage.ContentAsync(node, storage, content))
            .Select(file => Value(file, "volid")).Select(volid => volid[(volid.LastIndexOf('/') + 1)..]).ToHashSet());
        ShowWarnings();
    }

    private static async Task TryAsync(Func<Task> read)
    {
        try
        {
            await read();
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException or FormatException)
        {
            PresentationLog.Warn($"[올리기] 남은 공간·파일 목록 읽기 실패: {ex.Message}");
        }
    }

    private void ShowWarnings()
    {
        var exists = _existing.Contains(TransferFields.SafeName(_name.Value));
        _warning.Text = string.Join('\n', exists ? [.._shortages, L.T("St_UploadOverwrite")] : _shortages);
    }
}
