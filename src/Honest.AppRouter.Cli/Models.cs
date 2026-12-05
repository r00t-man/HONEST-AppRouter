using Honest.AppRouter.Core.Models;

namespace Honest.AppRouter.Cli;

public enum RouteMode
{
    Direct,
    Proxy,
    Block
}

/// <summary>Профиль Linux-редакции: узел VLESS + локальные прокси + результат проверки.</summary>
public sealed class LinuxProfile
{
    public VlessProfile Node { get; set; } = new();

    public int SocksPort { get; set; }

    public int HttpPort { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Семейство протокола: "vless" (движок Xray) или "awg" (движок AmneziaWG).</summary>
    public string Family { get; set; } = "vless";

    /// <summary>Настройки AmneziaWG (только для Family = "awg").</summary>
    public Honest.AppRouter.Core.Multicore.AmneziaWgProfileSettings? Awg { get; set; }

    /// <summary>
    /// Непрозрачный payload конкретного протокола (SchemaVersion 2+).
    /// Общая модель не зависит от типов AWG; старая версия читает поле Awg и не теряет данные.
    /// </summary>
    public string ProtocolPayload { get; set; } = string.Empty;

    /// <summary>Устаревшее поле: ключи больше не хранятся в состоянии (см. AwgSecretStore).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? AwgPrivateKey { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? AwgPresharedKey { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAwg => string.Equals(Family, "awg", StringComparison.OrdinalIgnoreCase);

    [System.Text.Json.Serialization.JsonIgnore]
    public string ProtocolLabel => IsAwg
        ? "AmneziaWG · " + Honest.AppRouter.Core.Multicore.AmneziaWgCompatibilityChecker.FormatVersion(Awg?.Version ?? Honest.AppRouter.Core.Multicore.AmneziaWgVersion.Unknown)
        : "VLESS";

    public DateTime? LastCheckUtc { get; set; }

    public HealthSnapshot? Health { get; set; }

    public string Id => Node.Id;

    public string DisplayName => Node.DisplayName;

    public string Endpoint => Node.Endpoint;

    public string SocksEndpoint => $"127.0.0.1:{SocksPort}";

    public string HttpEndpoint => $"127.0.0.1:{HttpPort}";
}

/// <summary>Результат реальной проверки туннеля.</summary>
public sealed class HealthSnapshot
{
    public double DnsMs { get; set; }

    public string DnsState { get; set; } = "—";

    public double TcpMs { get; set; }

    public string TcpState { get; set; } = "—";

    public double HttpsMs { get; set; }

    public string HttpsState { get; set; } = "—";

    public string ExternalIp { get; set; } = string.Empty;

    public string Country { get; set; } = string.Empty;

    public bool Verified { get; set; }

    public string Verdict { get; set; } = "не проверен";

    public string Tone { get; set; } = "neutral";

    public string Error { get; set; } = string.Empty;

    public int Attempts { get; set; }

    public int Successes { get; set; }

    public string LatencyText => Verified ? $"{HttpsMs:0} мс" : TcpState == "ok" ? "только TCP" : "—";

    public string ExitText => string.IsNullOrEmpty(ExternalIp)
        ? "—"
        : string.IsNullOrEmpty(Country) ? ExternalIp : $"{ExternalIp} ({Country})";
}

/// <summary>Правило маршрутизации приложения/процесса.</summary>
public sealed class LinuxRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Имя процесса (без пути) или шаблон.</summary>
    public string Pattern { get; set; } = string.Empty;

    /// <summary>systemd-юнит, если правило для службы.</summary>
    public string? ServiceUnit { get; set; }

    public RouteMode Mode { get; set; } = RouteMode.Proxy;

    public string? ViaProfileId { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Семейство протокола: "vless" (движок Xray) или "awg" (движок AmneziaWG).</summary>
    public string Family { get; set; } = "vless";

    /// <summary>Настройки AmneziaWG (только для Family = "awg").</summary>
    public Honest.AppRouter.Core.Multicore.AmneziaWgProfileSettings? Awg { get; set; }

    /// <summary>
    /// Непрозрачный payload конкретного протокола (SchemaVersion 2+).
    /// Общая модель не зависит от типов AWG; старая версия читает поле Awg и не теряет данные.
    /// </summary>
    public string ProtocolPayload { get; set; } = string.Empty;

    /// <summary>Устаревшее поле: ключи больше не хранятся в состоянии (см. AwgSecretStore).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? AwgPrivateKey { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? AwgPresharedKey { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAwg => string.Equals(Family, "awg", StringComparison.OrdinalIgnoreCase);

    [System.Text.Json.Serialization.JsonIgnore]
    public string ProtocolLabel => IsAwg
        ? "AmneziaWG · " + Honest.AppRouter.Core.Multicore.AmneziaWgCompatibilityChecker.FormatVersion(Awg?.Version ?? Honest.AppRouter.Core.Multicore.AmneziaWgVersion.Unknown)
        : "VLESS";

    public string TargetText => Mode switch
    {
        RouteMode.Direct => "DIRECT",
        RouteMode.Block => "BLOCK",
        _ => ViaProfileId ?? "—"
    };
}

/// <summary>Привязка APT к профилю.</summary>
public sealed class AptBinding
{
    public string? ViaProfileId { get; set; }

    public bool Permanent { get; set; }

    public DateTime? AppliedUtc { get; set; }
}

public sealed class LinuxSettings
{
    public string Language { get; set; } = "ru";

    public string HealthEndpoint { get; set; } = "https://www.gstatic.com/generate_204";

    public string ExitIpEndpoint { get; set; } = "http://ip-api.com/json/?fields=status,country,countryCode,query";

    public int TimeoutSeconds { get; set; } = 15;

    public int Attempts { get; set; } = 3;

    public bool PreferTransparentRouting { get; set; }

    public string PortRangeStart { get; set; } = "10801";

    public string HttpPortRangeStart { get; set; } = "11801";
}

/// <summary>Корневое состояние Linux Edition.</summary>
/// <summary>Подписка пользователя: метаданные в state.json, URL — только в secrets.</summary>
public sealed class SubscriptionEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = "Подписка";

    public string Group { get; set; } = "HONEST VPN";

    public bool IsEnabled { get; set; } = true;

    public int AutoUpdateMinutes { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? LastUpdateUtc { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public string LastError { get; set; } = string.Empty;

    public int NodeCount { get; set; }

    public int AddedLastUpdate { get; set; }

    public int RemovedLastUpdate { get; set; }

    public long? ContentLength { get; set; }
}

/// <summary>Снимок профилей подписки для откатa после неудачного обновления.</summary>
public sealed class SubscriptionSnapshot
{
    public string SubscriptionId { get; set; } = string.Empty;

    public DateTime TakenUtc { get; set; } = DateTime.UtcNow;

    public List<LinuxProfile> Profiles { get; set; } = new();
}
public sealed class LinuxState
{
    public int SchemaVersion { get; set; } = 1;

    public List<LinuxProfile> Profiles { get; set; } = new();

    public List<LinuxRule> Rules { get; set; } = new();

    public AptBinding Apt { get; set; } = new();

    public LinuxSettings Settings { get; set; } = new();

    public List<SubscriptionEntry> Subscriptions { get; set; } = new();

    public List<SubscriptionSnapshot> SubscriptionSnapshots { get; set; } = new();

    public DateTime? StartedUtc { get; set; }

/// <summary>Подписка пользователя: метаданные в state.json, URL — только в secrets.</summary>
    public LinuxProfile? FindProfile(string idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return null;
        }

        var key = idOrName.Trim();

        return Profiles.FirstOrDefault(p => p.Id.Equals(key, StringComparison.OrdinalIgnoreCase))
               ?? Profiles.FirstOrDefault(p => p.DisplayName.Equals(key, StringComparison.OrdinalIgnoreCase))
               ?? Profiles.FirstOrDefault(p => p.DisplayName.Contains(key, StringComparison.OrdinalIgnoreCase));
    }
}
