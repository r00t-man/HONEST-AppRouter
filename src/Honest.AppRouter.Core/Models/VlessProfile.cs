namespace Honest.AppRouter.Core.Models;

/// <summary>
/// Разобранный профиль VLESS. Содержит все параметры ссылки, включая неизвестные
/// (они сохраняются в <see cref="Extra"/> и никогда не теряются при повторном экспорте).
/// </summary>
public sealed class VlessProfile
{
    /// <summary>Стабильный короткий идентификатор профиля (не меняется при обновлении подписки).</summary>
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Uuid { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public int Port { get; set; }

    public string Encryption { get; set; } = "none";

    public string Flow { get; set; } = string.Empty;

    public TransportKind Transport { get; set; } = TransportKind.Tcp;

    public SecurityKind Security { get; set; } = SecurityKind.None;

    /// <summary>SNI / serverName.</summary>
    public string ServerName { get; set; } = string.Empty;

    public string Alpn { get; set; } = string.Empty;

    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>REALITY public key (pbk).</summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>REALITY shortId (sid).</summary>
    public string ShortId { get; set; } = string.Empty;

    /// <summary>REALITY spiderX (spx).</summary>
    public string SpiderX { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public string Mode { get; set; } = string.Empty;

    public string ServiceName { get; set; } = string.Empty;

    public string Authority { get; set; } = string.Empty;

    /// <summary>Код страны, только если достоверно определён из имени узла.</summary>
    public string CountryCode { get; set; } = string.Empty;

    public string Group { get; set; } = "HONEST VPN";

    public string SubscriptionId { get; set; } = string.Empty;

    /// <summary>Неизвестные/дополнительные параметры ссылки, сохранённые как есть.</summary>
    public Dictionary<string, string> Extra { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // --- Результаты проверок (не сериализуются в подписку, но хранятся в базе приложения) ---

    /// <summary>Время TCP-подключения к серверу, мс. Не является задержкой VPN.</summary>
    public int TcpLatencyMs { get; set; }

    /// <summary>Медиана полного времени HTTPS-запроса через туннель, мс.</summary>
    public double? HttpsLatencyMs { get; set; }

    /// <summary>Время до первого байта ответа через туннель, мс.</summary>
    public double? TtfbMs { get; set; }

    public string ExternalIp { get; set; } = string.Empty;

    public string ExitCountry { get; set; } = string.Empty;

    public string ExitCountryCode { get; set; } = string.Empty;

    /// <summary>Туннель подтверждён реальным запросом через VPN.</summary>
    public bool TunnelVerified { get; set; }

    public bool TcpReachable { get; set; }

    /// <summary>TCP-connect был подозрительно быстрым — вероятен локальный TUN/перехват.</summary>
    public bool InterceptionSuspected { get; set; }

    /// <summary>Короткий человекочитаемый статус последней проверки.</summary>
    public string LastStatus { get; set; } = "не проверялся";

    public string LastStatusTone { get; set; } = "neutral";

    public string LastError { get; set; } = string.Empty;

    public DateTime? LastCheckUtc { get; set; }

    /// <summary>История медиан HTTPS-проверок (для мини-графика).</summary>
    public List<double> HttpsHistory { get; set; } = new();

    /// <summary>Совместимое имя: «доступен» означает подтверждённый туннель, а не TCP.</summary>
    public bool IsReachable
    {
        get => TunnelVerified;
        set => TunnelVerified = value;
    }

    public string Endpoint => $"{Address}:{Port}";

    public string TransportLabel => Transport switch
    {
        TransportKind.Tcp => "TCP",
        TransportKind.WebSocket => "WS",
        TransportKind.Grpc => "gRPC",
        TransportKind.HttpUpgrade => "HTTPUpgrade",
        TransportKind.Xhttp => "XHTTP",
        TransportKind.Kcp => "mKCP",
        TransportKind.Quic => "QUIC",
        TransportKind.Http2 => "HTTP/2",
        _ => Transport.ToString()
    };

    public string SecurityLabel => Security switch
    {
        SecurityKind.Reality => "REALITY",
        SecurityKind.Tls => "TLS",
        _ => "none"
    };

    public string ProtocolLabel => $"VLESS · {TransportLabel} · {SecurityLabel}";

    // --- Отображаемые значения (без конвертеров в XAML) ---

    /// <summary>Очищенное название без emoji — для списков; оригинал показывается в подсказке.</summary>
    public string DisplayName
    {
        get
        {
            var cleaned = Parsing.TextSanitizer.CleanDisplayName(Name);
            return string.IsNullOrWhiteSpace(cleaned) ? Endpoint : cleaned;
        }
    }

    /// <summary>Задержка: приоритет у HTTPS через туннель, TCP помечается явно.</summary>
    public string LatencyText => HttpsLatencyMs.HasValue
        ? $"{HttpsLatencyMs.Value:0} мс"
        : TcpLatencyMs > 0 ? $"{TcpLatencyMs} мс TCP" : "—";

    public string ReachabilityText => LastStatus;

    public string ReachabilityTone => LastStatusTone;

    public string LastCheckText => LastCheckUtc.HasValue
        ? LastCheckUtc.Value.ToLocalTime().ToString("dd.MM HH:mm:ss")
        : "—";

    /// <summary>Чип страны: код подтверждённого выхода, иначе код из имени узла.</summary>
    public string CountryChip
    {
        get
        {
            var chip = Parsing.TextSanitizer.CountryChip(ExitCountryCode);
            return chip.Length > 0 ? chip : Parsing.TextSanitizer.CountryChip(CountryCode);
        }
    }

    public string ExitLocationText => string.IsNullOrWhiteSpace(ExternalIp)
        ? "не определён"
        : string.IsNullOrWhiteSpace(ExitCountry) ? ExternalIp : $"{ExitCountry} · {ExternalIp}";

    public string HttpsStatsText => HttpsLatencyMs.HasValue
        ? $"медиана {HttpsLatencyMs.Value:0} мс" + (TtfbMs.HasValue ? $" · TTFB {TtfbMs.Value:0} мс" : string.Empty)
        : "—";

    /// <summary>Устаревший результат: проверка старше 30 минут.</summary>
    public bool IsCheckStale => !LastCheckUtc.HasValue || DateTime.UtcNow - LastCheckUtc.Value > TimeSpan.FromMinutes(30);

    public string FreshnessText => !LastCheckUtc.HasValue
        ? "нет данных"
        : IsCheckStale ? "устарело" : "актуально";

    /// <summary>Копия профиля с новым идентификатором (для дублирования).</summary>
    public VlessProfile Clone()
    {
        var copy = (VlessProfile)MemberwiseClone();
        copy.Extra = new Dictionary<string, string>(Extra, StringComparer.OrdinalIgnoreCase);
        copy.Id = ProfileIdentity.Create(copy);
        return copy;
    }
}
