using System.Globalization;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest.Hardware;

/// <summary>
///     디스크 작업 메뉴(웹 UI HardwareView 의 Disk Action) — 저장소 이동·소유자 변경·크기 늘리기·EFI 인증서 갱신.
///     편집 창과 같은 형식(<see cref="HardwareEdit" />)으로 만들고, 보낼 곳·방식은 <see cref="DiskRequest" /> 가 정한다.
///     요청에는 자리(scsi0) 이름만 들어가므로, 읽은 뒤 그 자리의 디스크가 바뀌었으면 서버가 거절하도록 digest 를 함께 보낸다.
/// </summary>
internal static class DiskActions
{
    private const int MaxResizeGib = 131072;
    private const int MaxVolumes = 256; // mpN·unusedN
    private static readonly string[] Buses = ["scsi", "virtio", "sata", "ide"];

    /// <summary>디스크 작업 요청 — 설정 변경이 아니라 별도 요청(move_disk·resize)으로 보낸다(작업 UPID).</summary>
    internal sealed record DiskRequest(Func<ProxmoxApiClient, Task<string>> Send);

    /// <summary>디스크 작업 창 — 입력 칸과, 입력을 요청으로 바꾸는 함수.</summary>
    internal sealed record DiskDialog(
        HardwareEdit Edit, Func<IReadOnlyDictionary<string, string>, DiskRequest> Request);

    private static string V(IReadOnlyDictionary<string, string> values, string key)
    {
        return values.TryGetValue(key, out var v) ? v.Trim() : string.Empty;
    }

    /// <summary>저장소 이동 — move_disk disk·storage[·format][·delete=1]. 형식은 그대로 둘 때는 적지 않고, 원본 삭제는 기본으로 끈다(웹 UI 와 같이).</summary>
    public static async Task<DiskDialog> MoveAsync(HardwareContext ctx, string key)
    {
        var storages = await ctx.StoragesAsync(ctx.IsCt ? "rootdir" : "images");
        var volume = Volume(ctx, key);
        var format = Path.GetExtension(volume) is ".qcow2" or ".vmdk" ? Path.GetExtension(volume)[1..] : "raw";
        var edit = new HardwareEdit
        {
            Title = UiText.T("HwDisk_MoveTitle", key),
            Fields =
            [
                new FormField { Key = "storage", LabelKey = "HwEd_TargetStorage", Kind = FormFieldKind.Choice,
                    Choices = PlaceChoices.ForNewVolume(storages), Required = true,
                    Hint = PlaceChoices.NewVolumeHint(storages, UiText.T("HwDisk_MoveFrom", volume.Split(':')[0])) },
                .. ctx.IsCt ? Array.Empty<FormField>() : [DiskEditors.FormatField(storages, format)],
                new FormField { Key = "delete", LabelKey = "DeviceTable_DeleteSource", Kind = FormFieldKind.Bool,
                    Initial = "0" }
            ],
            Build = _ => new Dictionary<string, string>()
        };
        return new DiskDialog(edit, values =>
        {
            var form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ctx.IsCt ? "volume" : "disk"] = key, ["storage"] = V(values, "storage")
            };
            if (V(values, "format") is { Length: > 0 } chosen && chosen != format) form["format"] = chosen;
            if (V(values, "delete") == "1") form["delete"] = "1";
            ctx.Config.AddDigest(form);
            return new DiskRequest(api => api.Guests.MoveDiskAsync(ctx.Guest, form));
        });
    }

    /// <summary>
    ///     소유자 변경 — 같은 노드의 다른 게스트(템플릿 제외)로 디스크를 넘긴다. 받을 게스트를 고르면 그 게스트의 설정을 읽어
    ///     빈 자리만 고르게 한다. 읽은 뒤 그 게스트의 설정이 바뀌었으면 서버가 거절한다(target-digest).
    /// </summary>
    public static async Task<DiskDialog> ReassignAsync(HardwareContext ctx, string key)
    {
        var guests = (await ctx.Api.GetClusterResourcesAsync())
            .Where(g => g.Kind == ctx.Guest.Kind && g.Node == ctx.Guest.Node && !g.IsTemplate && g.VmId != ctx.Guest.VmId)
            .OrderBy(g => g.VmId).ToList();
        var receivers = new Dictionary<string, HardwareContext>(); // 빨리 바꿔 고르면 앞서 고른 게스트의 답이 나중에 올 수 있다
        PveResource Target(IReadOnlyDictionary<string, string> values) =>
            guests.First(g => V(values, "target") == Id(g));

        var edit = new HardwareEdit
        {
            Title = UiText.T("HwDisk_ReassignTitle", key),
            Fields =
            [
                new FormField { Key = "target", LabelKey = "HwDisk_TargetGuest", Kind = FormFieldKind.Choice, Required = true,
                    Choices = guests.Select(g => (Id(g), UiText.T("Gs_GuestChoice", Id(g), g.Name, UiText.T(StatusKey(g))))).ToList() },
                new FormField { Key = "slot", LabelKey = "Gs_TargetSlot", Kind = FormFieldKind.Choice, Required = true,
                    Hint = UiText.T("Gs_TargetSlotHint"), ChoicesFrom = new ChoiceSource("target", async id =>
                    {
                        var guest = guests.First(g => Id(g) == id);
                        receivers[id] = new HardwareContext(ctx.Api, guest,
                            await ctx.Api.GetGuestPendingAsync(guest.Node, guest.Kind, guest.VmId), PveResource.IsOn(guest.Status));
                        return FreeSlots(receivers[id], DiskOptions.BusOf(key));
                    }) }
            ],
            Summary = values => UiText.T("Gs_ReassignSummary", key, Volume(ctx, key), Name(ctx.Guest), Name(Target(values)), V(values, "slot")),
            Build = _ => new Dictionary<string, string>()
        };
        return new DiskDialog(edit, values =>
        {
            var form = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["vmid"] = Id(ctx.Guest), [ctx.IsCt ? "volume" : "disk"] = key,
                ["target-vmid"] = V(values, "target"), [ctx.IsCt ? "target-volume" : "target-disk"] = V(values, "slot")
            };
            ctx.Config.AddDigest(form);
            if (receivers[V(values, "target")].Config.Digest is { Length: > 0 } digest) form["target-digest"] = digest;
            return new DiskRequest(api => api.Guests.MoveDiskAsync(ctx.Guest, form));
        });

        static string Id(PveResource guest) => guest.VmId.ToString(CultureInfo.InvariantCulture);
        static string Name(PveResource guest) => $"{guest.Kind.Label()} {guest.VmId} {guest.Name}";
        static string StatusKey(PveResource guest) => PveResource.IsOn(guest.Status) ? "Status_Running" : "Status_Stopped";
    }

    /// <summary>받을 게스트의 빈 자리 — 원래 버스를 앞에, 연결하지 않고 넘기는 자리(unusedN)를 맨 뒤에 둔다.</summary>
    private static List<(string Value, string Label)> FreeSlots(HardwareContext receiver, string bus)
    {
        List<(string Value, string Label)> slots = [];
        if (receiver.IsCt && bus != "unused") slots.Add((receiver.FreeSlot("mp", MaxVolumes)!, receiver.FreeSlot("mp", MaxVolumes)!));
        else if (bus != "unused") slots.AddRange(DiskOptions.FreeSlots(receiver, Buses.OrderBy(b => b != bus)));

        var unused = receiver.FreeSlot("unused", MaxVolumes)!;
        slots.Add((unused, UiText.T("Gs_SlotUnused", unused)));
        return slots;
    }

    private static string Volume(HardwareContext ctx, string key)
    {
        var name = ctx.IsCt ? "volume" : "file";
        return PropertyString.Parse(ctx.Get(key), name).Get(name);
    }

    /// <summary>크기 늘리기 — resize disk·size=+NG (소수 셋째 자리까지).</summary>
    public static DiskDialog Resize(HardwareContext ctx, string key)
    {
        var now = Gib(PropertyString.Parse(ctx.Get(key), ctx.IsCt ? "volume" : "file").Get("size"));
        var hint = UiText.T("HwDisk_SizeIncrementHint");
        var edit = new HardwareEdit
        {
            Title = UiText.T("DeviceTable_ResizeTitle", key),
            Fields =
            [
                new FormField { Key = "size", LabelKey = "HwDisk_SizeIncrement", Initial = "0", Required = true,
                    Hint = hint, Number = new NumberRange(0, MaxResizeGib, Decimals: true),
                    LiveHint = now is null ? null : values => $"{Sizes(values)}\n{hint}" }
            ],
            Summary = now is null ? null : Sizes,
            // 받는 숫자 형식은 앱마다 다르다(IAppParts.ResizeSize)
            Validate = values => AppParts.Current.ResizeSize(V(values, "size"), MaxResizeGib) is not null
                ? null
                : UiText.T("DeviceTable_SizeInvalid"),
            Build = _ => new Dictionary<string, string>()
        };
        return new DiskDialog(edit, values => new DiskRequest(api => api.Guests.ResizeDiskAsync(ctx.Guest,
            ctx.Config.AddDigest(new Dictionary<string, string>
            {
                ["disk"] = key, ["size"] = AppParts.Current.ResizeSize(V(values, "size"), MaxResizeGib)!
            }))));

        string Sizes(IReadOnlyDictionary<string, string> values)
        {
            return Gib(AppParts.Current.ResizeSize(V(values, "size"), MaxResizeGib)) is { } added
                ? UiText.T("HwDisk_SizeAfter", now, Math.Round(now!.Value + added, 3))
                : UiText.T("HwDisk_SizeNow", now);
        }
    }

    /// <summary>설정의 크기("32G" · "528K" · "+8G")를 GiB 로 — 읽을 수 없으면 null.</summary>
    private static double? Gib(string? size)
    {
        if (size is not { Length: > 1 } || !double.TryParse(size[..^1], CultureInfo.InvariantCulture, out var value)) return null;
        return size[^1] switch
        {
            'K' => Math.Round(value / 1024 / 1024, 3),
            'M' => Math.Round(value / 1024, 3),
            'G' => value,
            'T' => value * 1024,
            _ => null
        };
    }

    /// <summary>EFI 디스크에 새 인증서(Microsoft 2023)를 넣을 수 있는가 — 미리 등록된 키가 있고 아직 2023k 가 아닐 때(PVE 9).</summary>
    public static bool CanEnrollCertificates(HardwareContext ctx)
    {
        var efi = PropertyString.Parse(ctx.Get("efidisk0"), "file");
        return efi.IsOn("pre-enrolled-keys") && efi.Get("ms-cert") != "2023k";
    }

    /// <summary>EFI 새 인증서 등록 — efidisk0 에 ms-cert=2023k 를 넣는다(웹 UI 처럼 키 이름순으로 다시 쓴다).</summary>
    public static IReadOnlyDictionary<string, string> EnrollCertificates(HardwareContext ctx)
    {
        var efi = PropertyString.Parse(ctx.Get("efidisk0"), "file").With("ms-cert", "2023k");
        var rest = efi.Items.Where(kv => kv.Key != "file").OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key}={kv.Value}");
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["efidisk0"] = string.Join(',', new[] { efi.Get("file") }.Concat(rest))
        };
    }
}
