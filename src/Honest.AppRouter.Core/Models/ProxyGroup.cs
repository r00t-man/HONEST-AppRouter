namespace Honest.AppRouter.Core.Models;

/// <summary>Группа балансировки/failover над профилями.</summary>
public sealed class ProxyGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = "AUTO";

    public BalancingStrategy Strategy { get; set; } = BalancingStrategy.LowestLatency;

    public List<string> ProfileIds { get; set; } = new();

    public FailurePolicy OnTotalFailure { get; set; } = FailurePolicy.Block;

    /// <summary>Пауза между переключениями, чтобы исключить «дребезг».</summary>
    public int CooldownSeconds { get; set; } = 60;

    public int MaxConsecutiveFailures { get; set; } = 3;

    public bool IsEnabled { get; set; } = true;

    public string StrategyLabel => Strategy switch
    {
        BalancingStrategy.Manual => "Вручную",
        BalancingStrategy.LowestLatency => "Наименьшая задержка",
        BalancingStrategy.Failover => "Failover",
        BalancingStrategy.RoundRobin => "Round Robin",
        _ => Strategy.ToString()
    };
}
