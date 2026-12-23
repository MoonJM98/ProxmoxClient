using System.Runtime.InteropServices;

namespace ProxmoxClient.UI.Platform;

/// <summary>
///     Linux — 앱에 든 HarfBuzz 가 시스템 HarfBuzz 와 섞이지 않게 먼저 불러 둔다.
///     FreeType 2.14 부터는(Ubuntu 26.04 등) 글꼴을 훑을 때 시스템 것을 전역으로 불러와, 글꼴 캐시가 없으면 앱이 켜지다 죽는다.
/// </summary>
public static class LinuxHarfBuzz
{
    private const int Now = 2;
    private const int DeepBind = 8;

    /// <summary>글꼴을 쓰기 전(앱 시작 맨 앞)에 부른다. Linux 가 아니면 아무것도 하지 않는다.</summary>
    public static void Load()
    {
        if (!OperatingSystem.IsLinux()) return;

        var folders = AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? AppContext.BaseDirectory;
        var file = folders.Split(':').Select(f => Path.Combine(f, "libHarfBuzzSharp.so")).FirstOrDefault(File.Exists);
        if (file is null) return;

        try
        {
            _ = dlopen(file, Now | DeepBind); // 자기 함수부터 찾아 바로 잇는다
        }
        catch (DllNotFoundException)
        {
            // libdl 이 없는 배포판(musl) — 하던 대로 둔다
        }
    }

    [DllImport("libdl.so.2")]
    private static extern IntPtr dlopen(string file, int flags);
}
