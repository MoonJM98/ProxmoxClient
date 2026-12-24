using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation.Guest.Hardware;
using ProxmoxClient.Presentation.Shared;
using static ProxmoxClient.Presentation.Shared.FormHelpers;

namespace ProxmoxClient.Presentation.Datacenter;

/// <summary>매핑 창에서 노드와 장치를 고르면 '노드별 설정'에 그 줄을 적는다 — 형식을 외우지 않아도 된다. 고른 값은 서버로 보내지 않는다.</summary>
internal static class MappingPicker
{
    private const string NodeKey = "_node";
    private const string DeviceKey = "_device";

    public static async Task<IReadOnlyList<FormField>> FieldsAsync(ProxmoxApiClient api, string kind)
    {
        var isDir = kind == "dir";
        var node = new FormField
        {
            Key = NodeKey, LabelKey = "Table_Node", Kind = FormFieldKind.Choice, OnlyFills = true,
            Choices = [("", "FormDialog_Pick"), .. await StorageActions.NodeChoicesAsync(api)],
            Hint = isDir ? UiText.T("Dc2_MapPickDirHint") : null, FillOthers = isDir ? Write : null
        };
        if (isDir) return [node];

        return
        [
            node,
            new FormField
            {
                Key = DeviceKey, LabelKey = "Table_Device", Kind = FormFieldKind.Choice, OnlyFills = true, Hint = UiText.T("Dc2_MapPickHint"),
                ChoicesFrom = new ChoiceSource(NodeKey, name => DevicesAsync(api, kind, name)), FillOthers = Write
            }
        ];

        // 적은 뒤에는 고른 것을 비워 다음 노드를 고르게 한다
        IReadOnlyDictionary<string, string> Write(IReadOnlyDictionary<string, string> values)
        {
            var (name, device) = (values[NodeKey], Value(values, DeviceKey));
            return name.Length == 0 || !isDir && device.Length == 0
                ? new Dictionary<string, string>()
                : new Dictionary<string, string> { ["map"] = AddLine(kind, values["map"], name, device), [NodeKey] = string.Empty };
        }
    }

    /// <summary>PCI 는 노드마다 여럿을 적을 수 있다. USB 와 디렉터리는 하나뿐이라, USB 는 그 노드의 줄을 바꾸고 디렉터리는 적어 둔 경로를 둔다.</summary>
    internal static string AddLine(string kind, string map, string node, string device)
    {
        var lines = LinePicker.Lines(map);
        var same = lines.FindIndex(line => PropertyString.Parse(line) is var item && item.Get("node") == node
                                           && (kind != "pci" || item.Get("path") == device));
        var added = $"node={node},{(kind == "usb" ? "id" : "path")}={device}";
        if (same < 0) lines.Add(added);
        else if (kind == "usb") lines[same] = added;
        return string.Join('\n', lines);
    }

    /// <summary>첫 항목은 '골라 주세요' — 장치가 하나뿐인 노드에서 저절로 적히지 않는다.</summary>
    private static async Task<IReadOnlyList<(string Value, string Label)>> DevicesAsync(ProxmoxApiClient api, string kind, string node)
    {
        var rows = await api.Guests.HostDevicesAsync(node, kind, allClasses: kind == "pci");
        var devices = kind == "usb" ? PassthroughEditors.UsbChoices(rows) : PciChoices(PassthroughEditors.PciChoices(rows));
        return devices.Count == 0 ? [] : [("", "FormDialog_Pick"), .. devices];
    }

    /// <summary>기능이 여럿인 장치(그래픽과 소리 등)는 통째로도 고를 수 있다 — 경로에 기능 번호가 없다.</summary>
    internal static List<(string Value, string Label)> PciChoices(IEnumerable<(string Value, string Label)> functions)
    {
        return functions.GroupBy(f => f.Value.Split('.')[0])
            .SelectMany(device => device.Count() == 1 ? device
                : device.Prepend((device.Key, $"{device.First().Label.Replace(device.First().Value, device.Key)} · {UiText.T("HwEd_AllFunctions")}")))
            .ToList();
    }
}
