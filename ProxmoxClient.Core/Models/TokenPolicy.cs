namespace ProxmoxClient.Core.Models;

/// <summary>데이터센터의 API 토큰 정책(token-policy) — 어기면 서버가 거절하므로, 고르기 전에 알려 주는 데 쓴다.</summary>
/// <param name="MaxLifetime">만료까지의 최대 시간(초). 0 이면 제한 없음.</param>
/// <param name="NoExtension">이미 정한 만료를 늦추거나 지울 수 없다.</param>
/// <param name="ExtendsOnRegenerate">비밀 값을 함께 새로 발급하면 늦출 수 있다.</param>
public sealed record TokenPolicy(
    long MaxLifetime = 0, bool RequiresExpiry = false, bool RequiresPrivsep = false, bool NoExtension = false, bool ExtendsOnRegenerate = false)
{
    public static TokenPolicy Parse(string text)
    {
        var policy = PropertyString.Parse(PropertyString.FromJsonObject(text));
        _ = long.TryParse(policy["max-lifetime"], out var max);
        return new TokenPolicy(max, max > 0 || policy.IsOn("require-expiry"), policy.IsOn("require-privilege-separation"),
            policy.IsOn("disallow-expiry-extension"), policy.IsOn("allow-extension-on-regenerate"));
    }

    /// <summary>지금 정할 수 있는 가장 늦은 만료. 제한이 없으면 null.</summary>
    public DateTime? Latest(DateTime now)
    {
        return MaxLifetime > 0 ? now.AddSeconds(MaxLifetime) : null;
    }

    /// <summary>지금부터 <paramref name="seconds" />초 뒤. 이 기기의 시계가 조금 빨라도 거절되지 않게, 최대 시간에서는 1분을 남긴다.</summary>
    public long End(long seconds, DateTimeOffset now)
    {
        return now.ToUnixTimeSeconds() + Math.Max(1, Math.Min(seconds, MaxLifetime - 60));
    }

    /// <summary>만료는 그날 0시라서, 최대 시간이 짧으면 고를 수 있는 날짜가 없다.</summary>
    public bool HasNoDate(DateTime now)
    {
        return Latest(now) is { } latest && latest.Date <= now.Date;
    }
}
