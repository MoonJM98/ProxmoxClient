using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드 옵션 가운데 형식이 정해진 것 — Wake-on-LAN 과 위치.</summary>
internal static class NodeOptionEditors
{
    private static readonly NumberRange Latitudes = new(-90, 90, Decimals: true);
    private static readonly NumberRange Longitudes = new(-180, 180, Decimals: true);

    /// <summary>MAC 하나, 또는 mac=…,bind-interface=…,broadcast-address=… — MAC 만 보고 나머지는 서버에 맡긴다.</summary>
    public static OptionEditor WakeOnLan()
    {
        return DatacenterOptionEditors.Checked("wakeonlan", "NodeOptions_WakeOnLan",
            value => PropertyString.Parse(value, "mac")["mac"] is { Length: > 0 } mac && GuestInputChecks.IsMacOrEmpty(mac),
            "Wz_BadMac", "Lk_WakeOnLanHint");
    }

    /// <summary>위치 — latitude=…,longitude=…,name=…. 지도에서 복사한 좌표를 그대로 붙여 넣게 좌표는 한 칸이다.</summary>
    public static OptionEditor Location()
    {
        return new OptionEditor
        {
            Fields = (raw, _) =>
            [
                new FormField
                {
                    Key = "coordinates", LabelKey = "Lk_Coordinates", Initial = Coordinates(raw), Trim = true, Hint = UiText.T("Lk_LocationHint"),
                    Check = text => Split(text) is null ? UiText.T("Lk_CoordinatesBad") : null
                },
                new FormField
                {
                    Key = "place", LabelKey = "Table_Name", Initial = PropertyString.Parse(raw).Get("name"), Trim = true,
                    Check = text => text.IndexOfAny([',', '=']) < 0 ? null : UiText.T("Lk_LocationNameBad")
                }
            ],
            Validate = values => values["place"].Length > 0 && values["coordinates"].Length == 0
                ? UiText.T("FormDialog_Required", UiText.T("Lk_Coordinates"))
                : null,
            Build = (values, raw) => new Dictionary<string, string>
            {
                ["location"] = Split(values["coordinates"]) is { } at
                    ? PropertyString.Parse(raw).With([new("latitude", at.Latitude), new("longitude", at.Longitude), new("name", values["place"])]).Format()
                    : string.Empty
            },
            Display = raw => PropertyString.Parse(raw)["name"] is { Length: > 0 } name ? $"{name} ({Coordinates(raw)})" : Coordinates(raw)
        };
    }

    private static string Coordinates(string raw)
    {
        var location = PropertyString.Parse(raw);
        return location.Has("latitude") ? $"{location["latitude"]}, {location["longitude"]}" : string.Empty;
    }

    private static (string Latitude, string Longitude)? Split(string text)
    {
        return text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries) is [var latitude, var longitude]
               && Latitudes.Problem(latitude) is null && Longitudes.Problem(longitude) is null
            ? (latitude, longitude)
            : null;
    }
}
