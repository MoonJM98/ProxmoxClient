namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>NFS 저장소의 마운트 옵션(options) — 창에서는 버전과 나머지를 따로 고친다.</summary>
internal static class NfsOptions
{
    public const string VersionKey = "nfs-version";
    public const string OthersKey = "nfs-options";

    public static (string Version, string Others) Split(string options)
    {
        var parts = Parts(options);
        var version = parts.Find(IsVersion) ?? string.Empty;
        parts.Remove(version);
        return (version[(version.IndexOf('=') + 1)..], string.Join(',', parts));
    }

    /// <summary>버전은 <paramref name="original" /> 에서 있던 자리에 넣는다 — 버전만 바꾸면 나머지는 그대로다.</summary>
    public static string Join(string original, string version, string others)
    {
        var parts = Parts(others);
        var place = Parts(original).FindIndex(IsVersion);
        if (version.Length > 0) parts.Insert(place >= 0 && place < parts.Count ? place : parts.Count, $"vers={version}");
        return string.Join(',', parts);
    }

    private static List<string> Parts(string options)
    {
        return [.. options.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    /// <summary>mount 는 vers= 와 nfsvers= 를 같게 본다.</summary>
    private static bool IsVersion(string option)
    {
        return option.StartsWith("vers=", StringComparison.Ordinal) || option.StartsWith("nfsvers=", StringComparison.Ordinal);
    }
}
