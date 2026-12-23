namespace ProxmoxClient.UI.Views.Shared;

/// <summary>[저장]을 눌러야 저장되는 화면 — 다른 대상으로 바꾸기 전에 고친 것을 버릴지 묻는다.</summary>
public interface IUnsavedChanges
{
    bool HasUnsavedChanges { get; }
}
