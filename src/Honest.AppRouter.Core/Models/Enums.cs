namespace Honest.AppRouter.Core.Models;

/// <summary>Транспорт VLESS-подключения (поле type= в ссылке).</summary>
public enum TransportKind
{
    Tcp,
    WebSocket,
    Grpc,
    HttpUpgrade,
    Xhttp,
    Kcp,
    Quic,
    Http2
}

/// <summary>Режим защиты канала (поле security= в ссылке).</summary>
public enum SecurityKind
{
    None,
    Tls,
    Reality
}

/// <summary>Действие правила маршрутизации.</summary>
public enum RouteAction
{
    Direct,
    Block,
    Proxy
}

/// <summary>Тип локального прокси.</summary>
public enum LocalProxyKind
{
    Socks5,
    Http
}

/// <summary>Единое состояние управляемого компонента.</summary>
public enum ComponentState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Error,
    Unsupported
}

/// <summary>Уровень записи журнала.</summary>
public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error,
    Critical
}

/// <summary>Категория записи журнала.</summary>
public enum LogCategory
{
    System,
    Xray,
    ProxyBridge,
    Routing,
    Subscription,
    Security,
    HealthCheck,
    Update
}

/// <summary>Куда направляется трафик приложения.</summary>
public enum RouteTargetKind
{
    Direct,
    Block,
    Profile,
    Group,
    LocalProxy
}

/// <summary>Стратегия группы балансировки.</summary>
public enum BalancingStrategy
{
    Manual,
    LowestLatency,
    Failover,
    RoundRobin
}

/// <summary>Политика при полном отказе маршрута.</summary>
public enum FailurePolicy
{
    Block,
    Direct
}

/// <summary>Протокол для правил.</summary>
public enum RuleProtocol
{
    Tcp,
    Udp,
    Both
}
