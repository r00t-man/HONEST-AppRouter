namespace Honest.AppRouter.Core.Models;

/// <summary>Результат отдельной фазы проверки.</summary>
public enum PhaseResult
{
    NotTested,
    Pass,
    Fail,
    Timeout,
    Skipped
}

/// <summary>Вердикт по реальному туннелю — единственный критерий «VPN работает».</summary>
public enum TunnelVerdict
{
    NotTested,
    Verified,
    Failed,
    Timeout,
    ConfigError,
    TlsError,
    RealityError,
    TransportError,
    ProxyNotRunning
}

/// <summary>
/// Полный отчёт проверки одного профиля. Фазы независимы: TCP-доступность сервера
/// никогда не считается подтверждением работоспособности VPN.
/// </summary>
public sealed class ProfileHealthReport
{
    public string ProfileId { get; set; } = string.Empty;

    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;

    public DateTime FinishedUtc { get; set; } = DateTime.UtcNow;

    public double TotalMs => (FinishedUtc - StartedUtc).TotalMilliseconds;

    // --- DNS ---
    public PhaseResult Dns { get; set; } = PhaseResult.NotTested;

    public double DnsMs { get; set; }

    public List<string> Ipv4 { get; set; } = new();

    public List<string> Ipv6 { get; set; } = new();

    public string DnsError { get; set; } = string.Empty;

    // --- TCP connect ---
    public PhaseResult Tcp { get; set; } = PhaseResult.NotTested;

    public double TcpMs { get; set; }

    public string TcpError { get; set; } = string.Empty;

    /// <summary>Подключение завершилось подозрительно быстро: возможен локальный TUN/перехват.</summary>
    public bool InterceptionSuspected { get; set; }

    // --- Локальный прокси ---
    public PhaseResult LocalProxy { get; set; } = PhaseResult.NotTested;

    public int SocksPort { get; set; }

    public int HttpPort { get; set; }

    public bool SocksAccepted { get; set; }

    public bool HttpAccepted { get; set; }

    public string LocalProxyError { get; set; } = string.Empty;

    // --- Туннель ---
    public TunnelVerdict Tunnel { get; set; } = TunnelVerdict.NotTested;

    public bool TlsVerified { get; set; }

    public bool RealityVerified { get; set; }

    public bool TransportVerified { get; set; }

    public double? HttpsMs { get; set; }

    public double? TtfbMs { get; set; }

    public double HttpsMin { get; set; }

    public double HttpsMax { get; set; }

    public double HttpsAvg { get; set; }

    public double HttpsMedian { get; set; }

    public int Successes { get; set; }

    public int Failures { get; set; }

    public string ExternalIp { get; set; } = string.Empty;

    public string ExitCountry { get; set; } = string.Empty;

    public string ExitCountryCode { get; set; } = string.Empty;

    public string Error { get; set; } = string.Empty;

    /// <summary>Проверка шла через отдельный временный экземпляр ядра.</summary>
    public bool UsedIsolatedInstance { get; set; }

    public bool IsVerified => Tunnel == TunnelVerdict.Verified;

    // --- Представление ---

    public string StatusText
    {
        get
        {
            if (Tunnel == TunnelVerdict.Verified)
            {
                return InterceptionSuspected ? "Туннель проверен (TCP подозрительно быстрый)" : "Туннель проверен";
            }

            if (Tunnel == TunnelVerdict.TlsError) return "Ошибка TLS";
            if (Tunnel == TunnelVerdict.RealityError) return "Ошибка REALITY";
            if (Tunnel == TunnelVerdict.TransportError) return "Ошибка XHTTP";
            if (Tunnel == TunnelVerdict.ConfigError) return "Ошибка конфигурации";
            if (Tunnel == TunnelVerdict.Timeout) return "Timeout туннеля";
            if (Tunnel == TunnelVerdict.ProxyNotRunning) return "Локальный прокси не запущен";
            if (Tunnel == TunnelVerdict.Failed) return "Туннель недоступен";

            if (Dns == PhaseResult.Fail) return "Ошибка DNS";
            if (Tcp == PhaseResult.Fail) return "TCP недоступен";
            if (Tcp == PhaseResult.Timeout) return "TCP timeout";
            if (Tcp == PhaseResult.Pass) return "Только TCP (туннель не проверен)";

            return "Не проверен";
        }
    }

    public string StatusTone
    {
        get
        {
            if (Tunnel == TunnelVerdict.Verified)
            {
                return InterceptionSuspected ? "info" : "success";
            }

            if (Tunnel is TunnelVerdict.Failed or TunnelVerdict.TlsError or TunnelVerdict.RealityError
                or TunnelVerdict.TransportError or TunnelVerdict.ConfigError or TunnelVerdict.Timeout)
            {
                return "error";
            }

            if (Dns == PhaseResult.Fail || Tcp is PhaseResult.Fail or PhaseResult.Timeout)
            {
                return "error";
            }

            if (Tcp == PhaseResult.Pass || Tunnel == TunnelVerdict.ProxyNotRunning)
            {
                return "warning";
            }

            return "neutral";
        }
    }

    public string TcpText => Tcp switch
    {
        PhaseResult.Pass => $"{TcpMs:0.0} мс",
        PhaseResult.Timeout => "timeout",
        PhaseResult.Fail => "недоступен",
        _ => "—"
    };

    public string HttpsText => Successes > 0 && HttpsMs.HasValue ? $"{HttpsMs.Value:0} мс" : "—";

    public string DnsText => Dns switch
    {
        PhaseResult.Pass => $"{DnsMs:0} мс · {string.Join(", ", Ipv4.Concat(Ipv6))}",
        PhaseResult.Fail => DnsError.Length > 0 ? DnsError : "ошибка",
        PhaseResult.Timeout => "timeout",
        _ => "—"
    };

    public string LocalProxyText
    {
        get
        {
            if (LocalProxy == PhaseResult.NotTested) return "—";
            if (LocalProxy != PhaseResult.Pass) return LocalProxyError.Length > 0 ? LocalProxyError : "не отвечает";

            var parts = new List<string>();
            if (SocksAccepted) parts.Add($"SOCKS5 :{SocksPort}");
            if (HttpAccepted) parts.Add($"HTTP :{HttpPort}");
            return parts.Count > 0 ? string.Join(" · ", parts) : "порты открыты";
        }
    }

    public string ExternalIpText => string.IsNullOrWhiteSpace(ExternalIp)
        ? "—"
        : string.IsNullOrWhiteSpace(ExitCountry) ? ExternalIp : $"{ExternalIp} · {ExitCountry}";

    public string AttemptsText => Successes + Failures == 0
        ? "—"
        : $"OK {Successes} / FAIL {Failures}";

    public string StatsText => Successes == 0
        ? "—"
        : $"мин {HttpsMin:0} · мед {HttpsMedian:0} · ср {HttpsAvg:0} · макс {HttpsMax:0} мс";

    public string CheckedText => FinishedUtc == default
        ? "—"
        : FinishedUtc.ToLocalTime().ToString("dd.MM HH:mm:ss");

    /// <summary>Краткое пояснение для подсказки в интерфейсе.</summary>
    public string DiagnosticsText
    {
        get
        {
            var lines = new List<string>
            {
                $"DNS: {DnsText}",
                $"TCP: {TcpText}" + (TcpError.Length > 0 ? $" ({TcpError})" : string.Empty),
                $"Локальный прокси: {LocalProxyText}",
                $"Туннель: {StatusText}",
                $"HTTPS: {HttpsText} · {StatsText}",
                $"Внешний IP: {ExternalIpText}"
            };

            if (TlsVerified) lines.Add("TLS: подтверждён");
            if (RealityVerified) lines.Add("REALITY: подтверждён");
            if (TransportVerified) lines.Add("Транспорт (XHTTP/WS/gRPC): подтверждён");
            if (InterceptionSuspected) lines.Add("Внимание: TCP-connect подозрительно быстрый — вероятен локальный TUN/перехват.");
            if (Error.Length > 0) lines.Add("Ошибка: " + Error);

            return string.Join(Environment.NewLine, lines);
        }
    }
}
