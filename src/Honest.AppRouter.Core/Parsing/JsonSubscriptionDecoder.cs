using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Honest.AppRouter.Core.Models;

namespace Honest.AppRouter.Core.Parsing;

/// <summary>
/// Разбор JSON-подписок: панель отдаёт массив готовых Xray-конфигов
/// (dns/inbounds/outbounds/routing + remarks). Из каждого конфига берётся
/// vless-outbound и превращается в общую модель профиля.
///
/// Секреты (UUID, ключи REALITY) остаются только в профиле и не логируются.
/// </summary>
public static class JsonSubscriptionDecoder
{
    public static bool LooksLikeJson(string text)
    {
        var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return trimmed.StartsWith('[') || trimmed.StartsWith('{');
    }

    public static List<VlessProfile> Decode(string text, out List<string> errors, out List<string> warnings)
    {
        errors = new List<string>();
        warnings = new List<string>();
        var profiles = new List<VlessProfile>();

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = 64
            });
        }
        catch (JsonException ex)
        {
            errors.Add("JSON-подписка не разобрана: " + ex.Message);
            return profiles;
        }

        using (document)
        {
            var items = document.RootElement.ValueKind == JsonValueKind.Array
                ? document.RootElement.EnumerateArray().ToList()
                : new List<JsonElement> { document.RootElement };

            var index = 0;

            foreach (var item in items)
            {
                index++;

                if (item.ValueKind != JsonValueKind.Object)
                {
                    warnings.Add($"элемент {index}: не объект — пропущен");
                    continue;
                }

                var profile = FromConfig(item, index, warnings);

                if (profile != null)
                {
                    profiles.Add(profile);
                }
            }

            var unique = profiles
                .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            if (unique.Count != profiles.Count)
            {
                warnings.Add($"дубликатов удалено: {profiles.Count - unique.Count}");
            }

            profiles = unique;
        }

        if (profiles.Count == 0 && errors.Count == 0)
        {
            errors.Add("В JSON-подписке не найдено ни одного vless-outbound.");
        }

        return profiles;
    }

    private static VlessProfile? FromConfig(JsonElement item, int index, List<string> warnings)
    {
        if (!item.TryGetProperty("outbounds", out var outbounds) || outbounds.ValueKind != JsonValueKind.Array)
        {
            warnings.Add($"элемент {index}: нет outbounds — пропущен");
            return null;
        }

        JsonElement vless = default;
        var found = false;

        foreach (var outbound in outbounds.EnumerateArray())
        {
            if (outbound.TryGetProperty("protocol", out var protocol) &&
                string.Equals(protocol.GetString(), "vless", StringComparison.OrdinalIgnoreCase))
            {
                vless = outbound;
                found = true;
                break;
            }
        }

        if (!found)
        {
            warnings.Add($"элемент {index}: vless-outbound отсутствует — пропущен");
            return null;
        }

        var profile = new VlessProfile { Group = "HONEST VPN" };

        if (item.TryGetProperty("remarks", out var remarks) && remarks.ValueKind == JsonValueKind.String)
        {
            profile.Name = remarks.GetString()?.Trim() ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            profile.Name = "Узел " + index;
        }

        // vnext[0]: адрес/порт/пользователь
        if (vless.TryGetProperty("settings", out var settings) &&
            settings.TryGetProperty("vnext", out var vnext) &&
            vnext.ValueKind == JsonValueKind.Array &&
            vnext.GetArrayLength() > 0)
        {
            var server = vnext[0];
            profile.Address = Str(server, "address");
            profile.Port = Int(server, "port");

            if (server.TryGetProperty("users", out var users) && users.ValueKind == JsonValueKind.Array && users.GetArrayLength() > 0)
            {
                var user = users[0];
                profile.Uuid = Str(user, "id");
                profile.Flow = Str(user, "flow");
                var encryption = Str(user, "encryption");
                profile.Encryption = string.IsNullOrWhiteSpace(encryption) ? "none" : encryption;
            }
        }

        if (string.IsNullOrWhiteSpace(profile.Address) || profile.Port <= 0 || string.IsNullOrWhiteSpace(profile.Uuid))
        {
            warnings.Add($"элемент {index}: неполные данные (address/port/id) — пропущен");
            return null;
        }

        // streamSettings
        if (vless.TryGetProperty("streamSettings", out var stream))
        {
            profile.Transport = MapTransport(Str(stream, "network"));
            profile.Security = MapSecurity(Str(stream, "security"));

            if (stream.TryGetProperty("tlsSettings", out var tls))
            {
                profile.ServerName = Str(tls, "serverName");
                profile.Alpn = JoinStrings(tls, "alpn");
                profile.Fingerprint = Str(tls, "fingerprint");
            }

            if (stream.TryGetProperty("realitySettings", out var reality))
            {
                if (string.IsNullOrWhiteSpace(profile.ServerName))
                {
                    profile.ServerName = Str(reality, "serverName");
                }

                profile.PublicKey = Str(reality, "publicKey");
                profile.ShortId = Str(reality, "shortId");

                var spider = Str(reality, "spiderX");

                if (!string.IsNullOrWhiteSpace(spider))
                {
                    profile.SpiderX = spider;
                }

                if (string.IsNullOrWhiteSpace(profile.Fingerprint))
                {
                    profile.Fingerprint = Str(reality, "fingerprint");
                }
            }

            if (stream.TryGetProperty("xhttpSettings", out var xhttp))
            {
                profile.Path = Str(xhttp, "path");
                profile.Host = Str(xhttp, "host");
                profile.Mode = Str(xhttp, "mode");
            }

            if (stream.TryGetProperty("wsSettings", out var ws))
            {
                profile.Path = Str(ws, "path");

                if (ws.TryGetProperty("headers", out var headers))
                {
                    profile.Host = Str(headers, "Host");
                }
            }

            if (stream.TryGetProperty("httpupgradeSettings", out var upgrade))
            {
                profile.Path = Str(upgrade, "path");
                profile.Host = Str(upgrade, "host");
            }

            if (stream.TryGetProperty("grpcSettings", out var grpc))
            {
                profile.ServiceName = Str(grpc, "serviceName");
                profile.Authority = Str(grpc, "authority");
            }

            if (stream.TryGetProperty("tcpSettings", out var tcp) && tcp.TryGetProperty("header", out var header))
            {
                var type = Str(header, "type");

                if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type, "none", StringComparison.OrdinalIgnoreCase))
                {
                    profile.Extra["headerType"] = type;
                }
            }
        }

        profile.Id = ProfileIdentity.Create(profile);
        return profile;
    }

    private static TransportKind MapTransport(string? network) => network?.ToLowerInvariant() switch
    {
        "" or null or "tcp" or "raw" => TransportKind.Tcp,
        "ws" or "websocket" => TransportKind.WebSocket,
        "grpc" or "gun" => TransportKind.Grpc,
        "httpupgrade" => TransportKind.HttpUpgrade,
        "xhttp" or "splithttp" => TransportKind.Xhttp,
        "kcp" or "mkcp" => TransportKind.Kcp,
        "quic" => TransportKind.Quic,
        "http" or "h2" or "http2" => TransportKind.Http2,
        _ => TransportKind.Tcp
    };

    private static SecurityKind MapSecurity(string? security) => security?.ToLowerInvariant() switch
    {
        "" or null or "none" => SecurityKind.None,
        "tls" => SecurityKind.Tls,
        "reality" => SecurityKind.Reality,
        _ => SecurityKind.None
    };

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int Int(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => 0
        };
    }

    private static string JoinStrings(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return string.Empty;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString() ?? string.Empty;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var parts = new List<string>();

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                parts.Add(item.GetString() ?? string.Empty);
            }
        }

        return string.Join(",", parts.Where(p => p.Length > 0));
    }
}
