using System.Collections;
using System.Globalization;
using System.Resources;
using ProxmoxClient.Core.Settings;
using ProxmoxClient.UI.Platform;

namespace ProxmoxClient.UI.Localization;

/// <summary>
///     화면 문구. 기본(중립) 리소스가 한국어, *.en.resx 가 영어다.
///     Localization 폴더의 resx 를 모두 찾아 차례로 본다 — Strings(앱 고유) → App(WPF 앱에서 옮긴 문구) → 기능별 파일.
///     기능을 옮길 때는 그 기능의 resx 를 새로 만들면 되고, 다른 파일을 고칠 필요가 없다(병렬 작업 충돌 방지).
///     한국어가 아니면 영어로 보여 준다(다른 언어 번역이 없으므로 한국어보다 영어가 낫다).
/// </summary>
public static class L
{
    private const string Prefix = "ProxmoxClient.UI.Localization.";
    private const string Suffix = ".resources";

    private static readonly ResourceManager[] Managers = typeof(L).Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal) &&
                       name.EndsWith(Suffix, StringComparison.Ordinal))
        .Select(name => name[..^Suffix.Length])
        .OrderBy(name => name switch
        {
            Prefix + "Strings" => 0,
            Prefix + "App" => 1,
            _ => 2
        })
        .ThenBy(name => name, StringComparer.Ordinal)
        .Select(name => new ResourceManager(name, typeof(L).Assembly))
        .ToArray();

    /// <summary>기기에 맞춘 문구가 따로 있는 키(예: Gs_CtNetHint_Mobile) — 없는 키를 문구마다 찾아보지 않게 모아 둔다.</summary>
    private static readonly Lazy<HashSet<string>> DeviceKeys = new(() => Keys(string.Empty)
        .Where(key => key.EndsWith("_Mobile", StringComparison.Ordinal) || key.EndsWith("_Mac", StringComparison.Ordinal))
        .ToHashSet());

    /// <summary>
    ///     앱 시작 시 한 번 — 설정의 표시 언어(<see cref="AppSettings.Language" />, "auto" 는 시스템 언어)를 적용한다.
    ///     Core 메시지도 같은 문화권을 따른다.
    /// </summary>
    public static void InitializeCulture(string language)
    {
        var system = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (language == AppSettings.AutoLanguage) language = system;
        var ui = CultureInfo.GetCultureInfo(language == "ko" ? "ko-KR" : "en");
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = ui;

        // 시스템과 다른 언어를 골랐으면 날짜·시각도 그 언어의 형식으로
        if (language != system) CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = ui;
    }

    public static bool Has(string key)
    {
        return Managers.Any(m => m.GetString(key, CultureInfo.InvariantCulture) is not null);
    }

    /// <summary>이 말로 시작하는 키들(예: 이름을 아는 작업 유형).</summary>
    public static IEnumerable<string> Keys(string prefix)
    {
        return Managers.SelectMany(m => m.GetResourceSet(CultureInfo.InvariantCulture, true, true)!.Cast<DictionaryEntry>())
            .Select(entry => (string)entry.Key).Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).Distinct();
    }

    public static string T(string key)
    {
        if (PlatformInfo.TextSuffix is { } suffix && DeviceKeys.Value.Contains(key + suffix)) key += suffix;
        foreach (var manager in Managers)
            if (manager.GetString(key, CultureInfo.CurrentUICulture) is { } text)
                return text;

        return key;
    }

    public static string T(string key, params object?[] args)
    {
        return string.Format(CultureInfo.CurrentUICulture, T(key), args);
    }
}

/// <summary>WPF 앱의 Loc 와 같은 모양 — 옮겨 온 코드의 Loc.T(...) 를 그대로 쓸 수 있게 한다.</summary>
public static class Loc
{
    public static CultureInfo Culture => CultureInfo.CurrentUICulture;

    public static string T(string key)
    {
        return L.T(key);
    }

    public static string T(string key, params object?[] args)
    {
        return L.T(key, args);
    }
}
