namespace ProxmoxClient.Core.Models;

/// <summary>백업 안의 게스트 설정(GET vzdump/extractconfig 의 글) — 복원 창이 무엇을 되살리는지 알리는 데 쓴다.</summary>
public sealed class BackupConfig
{
    private const string DiskMap = "#qmdump#map:"; // 디스크:장치:저장소:형식:

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly List<string> _diskStorages = [];

    /// <summary>설정 값 — 없으면 빈 글.</summary>
    public string this[string key] => _values.GetValueOrDefault(key, string.Empty);

    /// <summary>VM 디스크들이 있던 저장소. 저장소가 아닌 장치(/dev/…)였으면 빈 글이다. CT 는 비어 있다.</summary>
    public IReadOnlyList<string> DiskStorages => _diskStorages;

    /// <summary>CT 의 루트 디스크가 있던 저장소 — 없으면 빈 글.</summary>
    public string RootStorage => PropertyString.Parse(this["rootfs"], "volume").Get("volume").Split(':') is [var storage, _] ? storage : string.Empty;

    /// <summary>백업한 게스트의 고유 ID — 9.3 전의 백업이면 빈 글.</summary>
    public string Uid => PropertyString.Parse(this["meta"], "uid").Get("uid");

    /// <summary>메모리(MiB) — VM 은 current=4096 으로도 적힌다.</summary>
    public string Memory => PropertyString.Parse(this["memory"], "current").Get("current");

    public static BackupConfig Parse(string text)
    {
        var config = new BackupConfig();
        foreach (var line in text.Split('\n').Select(line => line.Trim()).TakeWhile(line => !line.StartsWith('['))) // [이름] 부터는 스냅숏
            if (line.StartsWith(DiskMap, StringComparison.Ordinal))
                config._diskStorages.Add(line[DiskMap.Length..].Split(':') is [_, _, var storage, ..] ? storage : string.Empty);
            else if (!line.StartsWith('#') && line.Split(':', 2) is [var key, var value]) // # 은 설명
                config._values[key] = value.Trim();
        return config;
    }
}
