using System.Text.Json.Serialization;

namespace Honest.AppRouter.Core.Models;

/// <summary>Пользовательская подписка. URL считается секретом и хранится зашифрованным (DPAPI).</summary>
public sealed class Subscription
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = "Подписка";

    /// <summary>Открытый URL только в памяти; на диск попадает зашифрованным в <see cref="UrlProtected"/>.</summary>
    [JsonIgnore]
    public string Url { get; set; } = string.Empty;

    /// <summary>DPAPI-защищённое представление URL.</summary>
    public string UrlProtected { get; set; } = string.Empty;

    public string Group { get; set; } = "HONEST VPN";

    /// <summary>0 — автообновление выключено.</summary>
    public int AutoUpdateMinutes { get; set; } = 360;

    public DateTime? LastUpdateUtc { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public string LastError { get; set; } = string.Empty;

    public int NodeCount { get; set; }

    public int AddedLastUpdate { get; set; }

    public int RemovedLastUpdate { get; set; }

    public bool IsEnabled { get; set; } = true;

    public long? ContentLength { get; set; }

    [JsonIgnore]
    public string MaskedUrl
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Url)) return "—";
            if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri)) return "•••";
            var path = uri.AbsolutePath.Length > 24 ? uri.AbsolutePath[..24] + "…" : uri.AbsolutePath;
            return $"{uri.Scheme}://{uri.Host}{path}";
        }
    }

    [JsonIgnore]
    public string LastUpdateText => LastUpdateUtc.HasValue
        ? LastUpdateUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
        : "не загружалась";
}

/// <summary>Файл базы приложения (JSON). Секреты внутри хранятся только в защищённом виде.</summary>
public sealed class AppDatabase
{
    public int SchemaVersion { get; set; } = 1;

    public string Product { get; set; } = "HONEST AppRouter";

    public AppSettings Settings { get; set; } = new();

    public List<VlessProfile> Profiles { get; set; } = new();

    public List<Subscription> Subscriptions { get; set; } = new();

    public List<LocalProxy> Proxies { get; set; } = new();

    public List<AppRoute> Apps { get; set; } = new();

    public List<RouteRule> Rules { get; set; } = new();

    public List<ProxyGroup> Groups { get; set; } = new();
}
