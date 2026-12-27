using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ProxmoxClient.Core.Settings;

/// <summary>
///     %APPDATA%\ProxmoxClient 아래 JSON 설정 파일 공통 저장소.
///     읽기 실패(없음·권한) 시 기본값을 돌려주며 예외를 던지지 않는다. 손상 파일은 사본을 남긴 뒤 .bak 이 멀쩡하면 그것으로 되살리고 아니면 기본값을 돌려주며,
///     원본은 사용자가 저장할 때까지 건드리지 않는다. 저장은 <see cref="AtomicFile" /> 로 원자적으로(.bak 백업 유지) 수행한다.
///     읽기·저장 모두 <c>normalize</c> 를 거쳐 범위를 벗어난 값이 앱으로 들어오거나 디스크에 남지 않는다.
/// </summary>
public abstract class JsonSettingsStore<T> where T : class, new()
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly SemaphoreSlim Updates = new(1, 1);

    private readonly Func<T, T> _normalize;

    private readonly string _path;

    protected JsonSettingsStore(string path, Func<T, T> normalize)
    {
        _path = path;
        _normalize = normalize;
    }

    /// <summary>%APPDATA%\ProxmoxClient\{fileName}</summary>
    public static string InAppData(string fileName)
    {
        return Path.Combine(
            // 리눅스에는 ~/.config 가 아직 없을 수 있는데, 확인하게 두면 빈 경로가 온다 — 폴더는 저장할 때 만든다
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "ProxmoxClient",
            fileName);
    }

    public async Task<T> LoadAsync(CancellationToken ct = default)
    {
        string raw;
        try
        {
            if (!File.Exists(_path)) return _normalize(new T());

            raw = await File.ReadAllTextAsync(_path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return _normalize(new T()); // 일시적 읽기 실패 — 파일은 그대로 둔다
        }

        if (TryParse(raw) is { } settings) return _normalize(settings);

        // 손상 파일 사본 보존 — 사용자가 기본값 화면에서 저장해 원본이 교체돼도 내용을 복구할 수 있다.
        // 직전 저장본(.bak)이 멀쩡하면 그것으로 되살린다
        AtomicFile.PreserveCorrupt(_path);
        var restored = await AtomicFile.TryRestoreBackupAsync(_path, text => TryParse(text) is not null, ct)
            .ConfigureAwait(false);
        return _normalize(restored is not null && TryParse(restored) is { } backup ? backup : new T());
    }

    private static T? TryParse(string raw)
    {
        try
        {
            lock (CoreJson.Gate)
            {
                // 빌드 때 만든 직렬화는 파일에 없는 값(그 뒤에 생긴 설정)을 기본값이 아니라 0·false 로 읽는다 — 기본값 위에 얹어 읽는다
                var type = CoreJson.Settings<T>(SerializerOptions);
                var values = JsonSerializer.SerializeToNode(new T(), type)!.AsObject();
                using var file = JsonDocument.Parse(raw);
                foreach (var property in file.RootElement.EnumerateObject())
                    values[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                return values.Deserialize(type);
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null; // 깨진 파일({ } 가 아닌 JSON 포함)
        }
    }

    /// <summary>파일의 지금 값에서 일부만 바꿔 저장한다 — 여러 화면이 서로의 값을 덮어쓰지 않게.</summary>
    public async Task<T> UpdateAsync(Func<T, T> update, CancellationToken ct = default)
    {
        await Updates.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = _normalize(update(await LoadAsync(ct).ConfigureAwait(false)));
            await SaveAsync(settings, ct).ConfigureAwait(false);
            return settings;
        }
        finally
        {
            Updates.Release();
        }
    }

    public Task SaveAsync(T settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings = _normalize(settings);
        string json;
        lock (CoreJson.Gate) json = JsonSerializer.Serialize(settings, CoreJson.Settings<T>(SerializerOptions));
        return AtomicFile.WriteAllTextAsync(_path, json, ct: ct);
    }
}