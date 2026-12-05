namespace Honest.AppRouter.Core.Models;

/// <summary>
/// Приложение, для которого задан маршрут. Привязка хранится по стабильному идентификатору
/// цели (профиль/группа/прокси), а не по порту, чтобы обновление подписки не ломало правила.
/// </summary>
public sealed class AppRoute
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string DisplayName { get; set; } = string.Empty;

    public string ProcessName { get; set; } = string.Empty;

    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>Точное совпадение по полному пути (иначе — по имени процесса).</summary>
    public bool MatchFullPath { get; set; }

    public bool IncludeChildren { get; set; }

    public bool IsEnabled { get; set; } = true;

    public RouteTargetKind TargetKind { get; set; } = RouteTargetKind.Direct;

    /// <summary>Id профиля, группы или локального прокси — в зависимости от <see cref="TargetKind"/>.</summary>
    public string TargetId { get; set; } = string.Empty;

    public RouteAction Action { get; set; } = RouteAction.Direct;

    public string Notes { get; set; } = string.Empty;

    /// <summary>Правило создано автоматически при импорте профиля (локальный прокси по умолчанию).</summary>
    public bool IsAutoCreated { get; set; }
}
