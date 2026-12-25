using System.Text.Json;

namespace ProxmoxClient.Core.Api;

/// <summary>객체 안 객체로 온 응답을 모델로 풀 때 — 없는 이름이나 다른 모양은 빈 것으로 본다.</summary>
internal static class JsonFields
{
    public static string Text(this JsonElement parent, string name)
    {
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            ? ProxmoxApiClient.ToText(value)
            : string.Empty;
    }

    public static bool Flag(this JsonElement parent, string name)
    {
        return parent.Text(name) is "1" or "true";
    }

    public static IEnumerable<JsonProperty> Fields(this JsonElement parent, string name)
    {
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.Object
            ? found.EnumerateObject()
            : [];
    }

    public static IEnumerable<JsonElement> Items(this JsonElement parent, string name)
    {
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.Array
            ? found.EnumerateArray()
            : [];
    }
}
