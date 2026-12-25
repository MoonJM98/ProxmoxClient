using Avalonia.Controls;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>[저장]을 눌러야 저장되는 화면 — 뒤로 가거나 다른 대상으로 바꾸기 전에 고친 것을 버릴지 묻는다.</summary>
public interface IUnsavedChanges
{
    bool HasUnsavedChanges { get; }

    /// <summary>고친 것을 버리고 서버의 값으로 되돌린다.</summary>
    void DiscardChanges();
}

internal static class UnsavedChanges
{
    /// <summary>떠나도 되면 true — 고친 것이 있으면 버릴지 묻고, 버리면 되돌린다.</summary>
    public static async Task<bool> MayLeaveAsync(IUnsavedChanges view, string title)
    {
        if (!view.HasUnsavedChanges) return true;
        if (!await Ask.DiscardAsync(title)) return false;

        view.DiscardChanges();
        return true;
    }

    /// <summary>여러 화면을 담은 화면 — 그 가운데 고친 것이 있는가.</summary>
    public static bool Any(IEnumerable<Control?> views) => views.OfType<IUnsavedChanges>().Any(view => view.HasUnsavedChanges);

    /// <inheritdoc cref="IUnsavedChanges.DiscardChanges" />
    public static void Discard(IEnumerable<Control?> views)
    {
        foreach (var view in views.OfType<IUnsavedChanges>().Where(view => view.HasUnsavedChanges)) view.DiscardChanges();
    }
}
