using System.Globalization;
using System.Text;
using Honest.AppRouter.Core.Models;

namespace Honest.AppRouter.Core.Parsing;

/// <summary>Результат разбора одной ссылки.</summary>
public sealed class ParseResult
{
    public bool Success { get; init; }

    public VlessProfile? Profile { get; init; }

    public List<string> Errors { get; } = new();

    public List<string> Warnings { get; } = new();

    public string Source { get; init; } = string.Empty;

    public string Summary => Success
        ? (Warnings.Count == 0 ? "OK" : $"OK, предупреждений: {Warnings.Count}")
        : string.Join("; ", Errors);
}

/// <summary>
/// Парсер ссылок vless://. Поддерживает все параметры из задания, сохраняет неизвестные
/// параметры и отказывается принимать конфигурации, которые не сможет запустить ядро.
/// </summary>
public static class VlessUriParser
{
    private const string Scheme = "vless://";

    /// <summary>Параметры, которые интеграция понимает и переносит в конфиг Xray.</summary>
    private static readonly HashSet<string> KnownParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "type", "security", "encryption", "flow", "sni", "peer", "alpn", "fp", "pbk", "sid", "spx",
        "path", "host", "mode", "servicename", "authority", "headertype", "seed", "quicsecurity",
        "key", "packetencoding", "readidletimeout", "remark"
    };

    public static ParseResult Parse(string raw)
    {
        var source = raw?.Trim() ?? string.Empty;
        var result = new ParseResult { Source = source, Success = false };

        if (string.IsNullOrWhiteSpace(source))
        {
            result.Errors.Add("Пустая строка.");
            return result;
        }

        if (!source.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            result.Errors.Add("Ссылка должна начинаться с vless://");
            return result;
        }

        var body = source[Scheme.Length..];

        // Фрагмент (#) — имя подключения.
        var name = string.Empty;
        var hashIndex = body.IndexOf('#');
        if (hashIndex >= 0)
        {
            name = SafeUnescape(body[(hashIndex + 1)..]);
            body = body[..hashIndex];
        }

        // Query.
        var queryString = string.Empty;
        var queryIndex = body.IndexOf('?');
        if (queryIndex >= 0)
        {
            queryString = body[(queryIndex + 1)..];
            body = body[..queryIndex];
        }

        // userinfo@host:port
        var atIndex = body.LastIndexOf('@');
        if (atIndex <= 0)
        {
            result.Errors.Add("Не найден идентификатор пользователя (ожидается vless://UUID@host:port).");
            return result;
        }

        var uuidText = SafeUnescape(body[..atIndex]);
        var hostPort = body[(atIndex + 1)..];

        var (address, port, endpointError) = ParseHostPort(hostPort);
        if (endpointError != null)
        {
            result.Errors.Add(endpointError);
            return result;
        }

        var query = ParseQuery(queryString);

        var profile = new VlessProfile
        {
            Uuid = uuidText.Trim(),
            Address = address,
            Port = port,
            Name = string.IsNullOrWhiteSpace(name) ? $"{address}:{port}" : name.Trim()
        };

        // --- Обязательные проверки ---
        if (!Guid.TryParse(profile.Uuid, out _))
        {
            result.Errors.Add("UUID имеет неверный формат (ожидается 8-4-4-4-12 hex).");
        }

        if (profile.Port is < 1 or > 65535)
        {
            result.Errors.Add($"Порт вне допустимого диапазона: {profile.Port}.");
        }

        if (string.IsNullOrWhiteSpace(profile.Address) || profile.Address.Contains(' '))
        {
            result.Errors.Add("Некорректный адрес сервера.");
        }

        // --- Тип транспорта ---
        var type = Get(query, "type") ?? "tcp";
        profile.Transport = type.ToLowerInvariant() switch
        {
            "" or "tcp" or "raw" => TransportKind.Tcp,
            "ws" or "websocket" => TransportKind.WebSocket,
            "grpc" or "gun" => TransportKind.Grpc,
            "httpupgrade" => TransportKind.HttpUpgrade,
            "xhttp" or "splithttp" => TransportKind.Xhttp,
            "kcp" or "mkcp" => TransportKind.Kcp,
            "quic" => TransportKind.Quic,
            "http" or "h2" or "http2" => TransportKind.Http2,
            _ => (TransportKind)(-1)
        };

        if ((int)profile.Transport == -1)
        {
            result.Errors.Add($"Транспорт «{type}» не поддерживается этой версией интеграции.");
            profile.Transport = TransportKind.Tcp;
        }

        // --- Security ---
        var security = Get(query, "security") ?? "none";
        profile.Security = security.ToLowerInvariant() switch
        {
            "" or "none" => SecurityKind.None,
            "tls" or "xtls" when security.Equals("xtls", StringComparison.OrdinalIgnoreCase) => (SecurityKind)(-2),
            "tls" => SecurityKind.Tls,
            "reality" => SecurityKind.Reality,
            _ => (SecurityKind)(-1)
        };

        if ((int)profile.Security == -1)
        {
            result.Errors.Add($"Режим безопасности «{security}» не поддерживается (доступны none, tls, reality).");
            profile.Security = SecurityKind.None;
        }
        else if ((int)profile.Security == -2)
        {
            result.Errors.Add("Устаревший режим xtls не поддерживается. Используйте tls + flow=xtls-rprx-vision.");
            profile.Security = SecurityKind.Tls;
        }

        profile.Encryption = Get(query, "encryption") ?? "none";
        if (!profile.Encryption.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            result.Warnings.Add($"encryption={profile.Encryption} сохранено, но VLESS работает с encryption=none.");
        }

        profile.Flow = Get(query, "flow") ?? string.Empty;
        profile.ServerName = Get(query, "sni") ?? Get(query, "peer") ?? string.Empty;
        profile.Alpn = Get(query, "alpn") ?? string.Empty;
        profile.Fingerprint = Get(query, "fp") ?? string.Empty;
        profile.PublicKey = Get(query, "pbk") ?? string.Empty;
        profile.ShortId = Get(query, "sid") ?? string.Empty;
        profile.SpiderX = Get(query, "spx") ?? string.Empty;
        profile.Path = Get(query, "path") ?? string.Empty;
        profile.Host = Get(query, "host") ?? string.Empty;
        profile.Mode = Get(query, "mode") ?? string.Empty;
        profile.ServiceName = Get(query, "servicename") ?? string.Empty;
        profile.Authority = Get(query, "authority") ?? string.Empty;

        var headerType = Get(query, "headertype");
        if (!string.IsNullOrWhiteSpace(headerType) && !headerType.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            result.Errors.Add($"headerType={headerType} не поддерживается: маскировка HTTP-заголовков не реализована.");
        }

        // --- Неизвестные параметры сохраняем ---
        foreach (var (key, value) in query)
        {
            if (!KnownParameters.Contains(key))
            {
                profile.Extra[key] = value;
                result.Warnings.Add($"Параметр «{key}» сохранён, но не используется ядром.");
            }
        }

        // --- Семантические проверки ---
        ValidateSemantics(profile, result);

        profile.CountryCode = CountryHints.Detect(profile.Name + " " + profile.Host);
        profile.Id = ProfileIdentity.Create(profile);

        if (result.Errors.Count == 0)
        {
            var success = new ParseResult
            {
                Success = true,
                Profile = profile,
                Source = source
            };
            success.Warnings.AddRange(result.Warnings);
            return success;
        }

        return result;
    }

    /// <summary>Разбирает многострочный текст (буфер обмена, файл, список ссылок).</summary>
    public static List<ParseResult> ParseMany(string text)
    {
        var results = new List<ParseResult>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return results;
        }

        foreach (var line in text.Split(new[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = line.Trim().Trim('"', '\'', ',', ';');
            if (candidate.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(Parse(candidate));
            }
        }

        return results;
    }

    /// <summary>Собирает ссылку обратно, включая неизвестные параметры.</summary>
    public static string ToUri(VlessProfile p)
    {
        var sb = new StringBuilder();
        sb.Append(Scheme).Append(p.Uuid).Append('@');
        sb.Append(p.Address.Contains(':') && !p.Address.StartsWith('[') ? $"[{p.Address}]" : p.Address);
        sb.Append(':').Append(p.Port.ToString(CultureInfo.InvariantCulture));
        sb.Append('?');

        var parts = new List<string>
        {
            "encryption=" + Uri.EscapeDataString(string.IsNullOrEmpty(p.Encryption) ? "none" : p.Encryption),
            "security=" + p.Security.ToString().ToLowerInvariant(),
            "type=" + TransportToQuery(p.Transport)
        };

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                parts.Add($"{key}={Uri.EscapeDataString(value)}");
            }
        }

        Add("sni", p.ServerName);
        Add("alpn", p.Alpn);
        Add("fp", p.Fingerprint);
        Add("pbk", p.PublicKey);
        Add("sid", p.ShortId);
        Add("spx", p.SpiderX);
        Add("flow", p.Flow);
        Add("path", p.Path);
        Add("host", p.Host);
        Add("mode", p.Mode);
        Add("serviceName", p.ServiceName);
        Add("authority", p.Authority);

        foreach (var (key, value) in p.Extra)
        {
            if (!KnownParameters.Contains(key))
            {
                Add(key, value);
            }
        }

        sb.Append(string.Join('&', parts));
        if (!string.IsNullOrWhiteSpace(p.Name))
        {
            sb.Append('#').Append(Uri.EscapeDataString(p.Name));
        }

        return sb.ToString();
    }

    private static string TransportToQuery(TransportKind transport) => transport switch
    {
        TransportKind.Tcp => "tcp",
        TransportKind.WebSocket => "ws",
        TransportKind.Grpc => "grpc",
        TransportKind.HttpUpgrade => "httpupgrade",
        TransportKind.Xhttp => "xhttp",
        TransportKind.Kcp => "kcp",
        TransportKind.Quic => "quic",
        TransportKind.Http2 => "http",
        _ => "tcp"
    };

    private static void ValidateSemantics(VlessProfile profile, ParseResult result)
    {
        if (profile.Security == SecurityKind.Reality && string.IsNullOrWhiteSpace(profile.PublicKey))
        {
            result.Errors.Add("REALITY требует параметр pbk (публичный ключ).");
        }

        if (!string.IsNullOrWhiteSpace(profile.Flow) &&
            !profile.Flow.Equals("xtls-rprx-vision", StringComparison.OrdinalIgnoreCase))
        {
            result.Errors.Add($"flow={profile.Flow} не поддерживается (доступен только xtls-rprx-vision).");
        }

        if (!string.IsNullOrWhiteSpace(profile.Flow) &&
            (profile.Transport != TransportKind.Tcp || profile.Security == SecurityKind.None))
        {
            result.Errors.Add("flow=xtls-rprx-vision работает только с TCP + TLS/REALITY.");
        }

        if (profile.Security == SecurityKind.Tls && string.IsNullOrWhiteSpace(profile.ServerName))
        {
            // Не ошибка: Xray подставит адрес сервера. Но предупредим, т.к. часто нужен явный SNI.
            result.Warnings.Add("SNI не задан, будет использован адрес сервера.");
        }

        if (profile.Transport is TransportKind.Kcp or TransportKind.Quic)
        {
            result.Errors.Add($"Транспорт {profile.TransportLabel} не поддерживается интеграцией в этой версии.");
        }

        if ((profile.Transport is TransportKind.WebSocket or TransportKind.HttpUpgrade or TransportKind.Xhttp)
            && string.IsNullOrWhiteSpace(profile.Path))
        {
            result.Warnings.Add($"Для {profile.TransportLabel} путь не задан, будет использован «/».");
        }

        if (profile.Transport == TransportKind.Grpc && string.IsNullOrWhiteSpace(profile.ServiceName))
        {
            result.Warnings.Add("Для gRPC не задан serviceName.");
        }
    }

    private static (string Address, int Port, string? Error) ParseHostPort(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (string.Empty, 0, "Не указан адрес сервера.");
        }

        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close < 0)
            {
                return (string.Empty, 0, "Некорректный IPv6-адрес: нет закрывающей скобки.");
            }

            var ipv6 = value[1..close];
            var rest = value[(close + 1)..];
            if (!rest.StartsWith(':') || !int.TryParse(rest[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ipv6Port))
            {
                return (string.Empty, 0, "Некорректный порт после IPv6-адреса.");
            }

            return (ipv6, ipv6Port, null);
        }

        var colon = value.LastIndexOf(':');
        if (colon <= 0)
        {
            return (string.Empty, 0, "Не найден порт (ожидается host:port).");
        }

        var host = value[..colon];
        var portText = value[(colon + 1)..];

        if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
        {
            return (string.Empty, 0, $"Порт «{portText}» не является числом.");
        }

        return (host.Trim(), port, null);
    }

    private static Dictionary<string, string> ParseQuery(string queryString)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(queryString))
        {
            return map;
        }

        foreach (var pair in queryString.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0)
            {
                map[pair] = string.Empty;
                continue;
            }

            var key = SafeUnescape(pair[..eq]);
            var value = SafeUnescape(pair[(eq + 1)..]);
            if (!string.IsNullOrEmpty(key))
            {
                map[key] = value;
            }
        }

        return map;
    }

    private static string? Get(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var value) ? value : null;

    private static string SafeUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch
        {
            return value;
        }
    }
}
