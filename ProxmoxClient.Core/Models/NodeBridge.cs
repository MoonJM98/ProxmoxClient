namespace ProxmoxClient.Core.Models;

/// <summary>노드의 브리지 — 켜져 있는지와 관리자가 적은 메모(없으면 빈 글자).</summary>
public sealed record NodeBridge(string Name, bool IsActive, string Comments);
