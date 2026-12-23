using System.Windows.Input;

namespace ProxmoxClient.UI.ViewModels;

/// <summary>관리 목록의 한 줄(데이터센터·노드 관리·게스트 관리 항목)이나 전원 단추 하나.</summary>
/// <param name="IsDanger">되돌릴 수 없거나 강제로 하는 작업 — 빨갛게.</param>
/// <param name="IsPrimary">지금 가장 먼저 할 작업 — 강조색으로.</param>
public sealed record MenuEntry(string Label, string IconKey, ICommand Command, object? Parameter = null,
    bool IsDanger = false, bool IsPrimary = false);
