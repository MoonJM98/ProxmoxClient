using System.Globalization;
using ProxmoxClient.Core.Formatting;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Presentation.Guest;

/// <summary>설정의 meta — 만든 때와 그때의 QEMU 버전, 고유 ID. 옛 서버에서 만든 게스트에는 없다(빈 글).</summary>
internal sealed record GuestMeta(string Created, string Uid)
{
    public static GuestMeta Of(IReadOnlyDictionary<string, string> config)
    {
        var meta = PropertyString.Parse(config.GetValueOrDefault("meta"));
        var created = new List<string>();
        if (long.TryParse(meta["ctime"], CultureInfo.InvariantCulture, out var seconds))
            created.Add(TimeFormatter.Minutes(DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime));
        if (meta["creation-qemu"] is { Length: > 0 } version) created.Add("QEMU " + version);
        return new GuestMeta(string.Join(" · ", created), meta.Get("uid"));
    }
}
