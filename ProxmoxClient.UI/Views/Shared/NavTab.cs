using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ProxmoxClient.Core.Api.Versioning;

namespace ProxmoxClient.UI.Views.Shared;

/// <summary>탐색 창 왼쪽 목록의 한 항목 — 이름·아이콘과 내용을 만드는 방법(<see cref="Create" />)이나 할 일(<see cref="Run" />).</summary>
public sealed class NavTab
{
    public required string Id { get; init; }

    /// <summary>탭 이름 리소스 키 — 현재 언어로 조회한다.</summary>
    public required string LabelKey { get; init; }

    /// <summary>Icons.xaml 의 Geometry 키.</summary>
    public required string IconKey { get; init; }

    /// <summary>묶음 이름 리소스 키 — 앞 탭과 다르면 목록에 묶음 제목이 붙는다. 없으면 제목 없이 이어진다.</summary>
    public string? GroupKey { get; init; }

    /// <summary>처음 고를 때 한 번만 부른다. 이후에는 만든 내용을 다시 쓴다.</summary>
    public Func<Control>? Create { get; init; }

    /// <summary>누르면 내용을 바꾸지 않고 바로 할 일(콘솔·셸 열기).</summary>
    public Func<Task>? Run { get; init; }

    /// <summary><see cref="Run" /> 을 다른 방식으로 하는 메뉴(콘솔 종류) — 항목 오른쪽 ▾ 로 연다.</summary>
    public Func<FlyoutBase>? Choices { get; init; }

    /// <summary>이 탭이 쓰는 API 기능 — 서버가 못 쓰면 탐색 창이 탭을 두지 않는다.</summary>
    public ApiFeature? Requires { get; init; }
}
