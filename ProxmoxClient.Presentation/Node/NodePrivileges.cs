using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Presentation.Node;

/// <summary>노드를 바꾸는 작업 — Sys.Modify 가 없으면 감추지 않고, 까닭과 함께 끈다.</summary>
internal static class NodePrivileges
{
    public static TableAction NeedingModify(this TableAction action, bool canModify) =>
        canModify ? action : action with { Lacks = _ => "Sys.Modify" };

    public static IReadOnlyList<TableAction> NeedingModify(this IReadOnlyList<TableAction> actions, bool canModify) =>
        actions.Select(action => action.NeedingModify(canModify)).ToList();
}
