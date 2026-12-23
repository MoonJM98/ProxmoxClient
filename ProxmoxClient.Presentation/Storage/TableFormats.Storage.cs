using ProxmoxClient.Presentation.Datacenter;

// 표의 형식 함수는 한 클래스에 모은다
namespace ProxmoxClient.Presentation.Shared;

public static partial class TableFormats
{
    /// <summary>저장소 유형(lvmthin) → 이름. 모르는 유형은 그대로.</summary>
    public static string StorageType(string type)
    {
        return Datacenter.StorageType.All.FirstOrDefault(t => t.Type == type) is { } known ? UiText.T(known.LabelKey) : type;
    }

    /// <summary>저장소가 담는 콘텐츠(backup,iso) → "VZDump 백업, ISO 이미지".</summary>
    public static string StorageContent(string content)
    {
        return string.Join(", ", content.Split(',').Select(kind => UiText.T(StorageActions.ContentLabel(kind.Trim()))));
    }
}
