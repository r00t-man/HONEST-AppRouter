namespace Honest.AppRouter.Core.Models;

/// <summary>Локальный прокси-сервер (inbound Xray), привязанный к одному VPN-профилю.</summary>
public sealed class LocalProxy
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string ProfileId { get; set; } = string.Empty;

    public LocalProxyKind Kind { get; set; } = LocalProxyKind.Socks5;

    /// <summary>По умолчанию только loopback — открытые прокси в сеть запрещены.</summary>
    public string ListenAddress { get; set; } = "127.0.0.1";

    public int Port { get; set; }

    public bool IsEnabled { get; set; } = true;

    public ComponentState State { get; set; } = ComponentState.Stopped;

    public string LastError { get; set; } = string.Empty;

    public string InboundTag => $"{Kind.ToString().ToLowerInvariant()}-{ProfileId}";

    public string Endpoint => $"{ListenAddress}:{Port}";

    public string Url => Kind == LocalProxyKind.Socks5
        ? $"socks5://{ListenAddress}:{Port}"
        : $"http://{ListenAddress}:{Port}";

    public string SchemeLabel => Kind == LocalProxyKind.Socks5 ? "SOCKS5" : "HTTP";

    public string StateText => State switch
    {
        ComponentState.Running => "запущен",
        ComponentState.Starting => "запускается",
        ComponentState.Stopping => "останавливается",
        ComponentState.Error => "ошибка",
        ComponentState.Unsupported => "не поддерживается",
        _ => "остановлен"
    };

    public string StateTone => State switch
    {
        ComponentState.Running => "success",
        ComponentState.Starting or ComponentState.Stopping => "warning",
        ComponentState.Error => "error",
        _ => "neutral"
    };
}
