using Avalonia.Controls;
using ProxmoxClient.Core.Api.Versioning;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>
///     탐색 창 탭 목록 — 권한(visible)이 없으면 넣지 않고, 쓰는 API 기능(requires)은 탭에 적어 두어 서버가 못 쓰면
///     탐색 창이 뺀다. 노드·데이터센터 창이 탭을 묶음별로 나눠 넣을 때 쓴다.
/// </summary>
public sealed class NavTabList : List<NavTab>
{
    /// <summary>이제부터 넣는 탭의 묶음(<see cref="NavTab.GroupKey" />).</summary>
    public string? GroupKey { get; set; }

    public void Add(string id, string labelKey, string iconKey, bool visible, Func<Control> create,
        ApiFeature? requires = null)
    {
        if (visible)
            Add(new NavTab
            {
                Id = id, LabelKey = labelKey, IconKey = iconKey, GroupKey = GroupKey, Create = create,
                Requires = requires
            });
    }

    /// <summary>누르면 바로 하는 항목(<see cref="NavTab.Run" />).</summary>
    public void AddRun(string id, string labelKey, string iconKey, bool visible, Func<Task> run)
    {
        if (visible) Add(new NavTab { Id = id, LabelKey = labelKey, IconKey = iconKey, GroupKey = GroupKey, Run = run });
    }

    /// <summary>공용 화면 설계도(<see cref="ViewSpec" />)로 만드는 탭.</summary>
    public void Add(string id, string labelKey, string iconKey, bool visible, Func<ViewSpec> create,
        ApiFeature? requires = null)
    {
        Add(id, labelKey, iconKey, visible, () => ViewSpecs.Build(create()), requires);
    }
}
