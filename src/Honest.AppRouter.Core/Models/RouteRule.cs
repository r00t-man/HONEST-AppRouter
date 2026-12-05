namespace Honest.AppRouter.Core.Models;

/// <summary>Расширенное правило маршрутизации (компилируется в запись .pbprofile).</summary>
public sealed class RouteRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = string.Empty;

    /// <summary>Меньшее значение — выше приоритет.</summary>
    public int Priority { get; set; } = 100;

    /// <summary>Имя процесса или маска (*.exe, chrome*).</summary>
    public string ProcessName { get; set; } = "*";

    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>Домены через ';', поддерживаются маски *.example.com.</summary>
    public string Domains { get; set; } = string.Empty;

    /// <summary>IP, CIDR и диапазоны через ';'.</summary>
    public string Addresses { get; set; } = string.Empty;

    /// <summary>Порты и диапазоны через ';', пусто = все.</summary>
    public string Ports { get; set; } = string.Empty;

    public RuleProtocol Protocol { get; set; } = RuleProtocol.Both;

    public RouteAction Action { get; set; } = RouteAction.Proxy;

    public string TargetId { get; set; } = string.Empty;

    /// <summary>Проксировать также loopback-трафик правила (LocalhostViaProxy).</summary>
    public bool LocalhostViaProxy { get; set; }

    public bool IsEnabled { get; set; } = true;

    public string ConditionSummary
    {
        get
        {
            var process = string.IsNullOrWhiteSpace(ProcessName) ? "*" : ProcessName;
            var hosts = string.IsNullOrWhiteSpace(Domains) ? string.Empty : $" · {Domains}";
            var ports = string.IsNullOrWhiteSpace(Ports) ? string.Empty : $" · :{Ports}";
            return $"{process}{hosts}{ports}";
        }
    }
}
