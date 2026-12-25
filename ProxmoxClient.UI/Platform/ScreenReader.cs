namespace ProxmoxClient.UI.Platform;

/// <summary>
///     화면 낭독기로 바로 읽어 주기 — Android·iOS 의 Avalonia 는 <c>LiveSetting</c> 을 쓰지 않아서 헤드가 OS 에 직접 알린다.
///     데스크톱은 비어 있다(<see cref="Views.DialogLayer" /> 의 LiveSetting 칸이 읽힌다).
/// </summary>
public static class ScreenReader
{
    public static Action<string>? Announce { get; set; }
}
