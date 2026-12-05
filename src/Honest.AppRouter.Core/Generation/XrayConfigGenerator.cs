using System.Text.Json;
using Honest.AppRouter.Core.Models;

namespace Honest.AppRouter.Core.Generation;

/// <summary>Параметры генерации конфигурации Xray.</summary>
public sealed class XrayConfigOptions
{
    public int ApiPort { get; set; } = 10810;

    public string LogLevel { get; set; } = "warning";

    public bool EnableStats { get; set; } = true;

    public bool RouteDnsThroughProxy { get; set; } = true;

    /// <summary>Блокировать QUIC/UDP, если транспорт не умеет UDP (fail-closed).</summary>
    public bool BlockQuicWhenUnsupported { get; set; }
}

/// <summary>Результат генерации: JSON + проблемы, которые нужно показать пользователю.</summary>
public sealed class XrayConfigResult
{
    public string Json { get; set; } = "{}";

    public List<string> Errors { get; } = new();

    public List<string> Warnings { get; } = new();

    public int InboundCount { get; set; }

    public int OutboundCount { get; set; }

    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Генерирует единый конфиг Xray-core: по одному inbound (SOCKS5 и/или HTTP) на каждый
/// локальный прокси и по одному VLESS-outbound на профиль, связанные правилами по inboundTag.
/// </summary>
public static class XrayConfigGenerator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static XrayConfigResult Generate(
        IEnumerable<VlessProfile> profiles,
        IEnumerable<LocalProxy> proxies,
        XrayConfigOptions options,
        IReadOnlyCollection<string>? loopbackExcludeProcesses = null)
    {
        var result = new XrayConfigResult();
        var profileList = profiles.ToList();
        var proxyList = proxies.Where(p => p.IsEnabled).ToList();

        if (proxyList.Count == 0)
        {
            result.Errors.Add("Нет активных локальных прокси — нечего запускать.");
            return result;
        }

        // --- Проверка портов ---
        var duplicatePorts = proxyList
            .GroupBy(p => p.Port)
            .Where(g => g.Count() > 1 || g.Key == options.ApiPort)
            .Select(g => g.Key)
            .ToList();

        foreach (var port in duplicatePorts)
        {
            result.Errors.Add($"Порт {port} назначен более одного раза (включая порт API).");
        }

        var inbounds = new List<object>();
        var outbounds = new List<object>();
        var rules = new List<object>();

        if (options.EnableStats)
        {
            inbounds.Add(new Dictionary<string, object?>
            {
                ["tag"] = "api",
                ["listen"] = "127.0.0.1",
                ["port"] = options.ApiPort,
                ["protocol"] = "dokodemo-door",
                ["settings"] = new Dictionary<string, object?> { ["address"] = "127.0.0.1" }
            });

            rules.Add(new Dictionary<string, object?>
            {
                ["type"] = "field",
                ["inboundTag"] = new[] { "api" },
                ["outboundTag"] = "api"
            });
        }

        var outboundTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var proxy in proxyList)
        {
            var profile = profileList.FirstOrDefault(p => p.Id == proxy.ProfileId);
            if (profile == null)
            {
                result.Errors.Add($"Прокси {proxy.Endpoint} ссылается на отсутствующий профиль {proxy.ProfileId}.");
                proxy.State = ComponentState.Error;
                continue;
            }

            var outboundTag = $"out-{profile.Id}";

            if (outboundTags.Add(outboundTag))
            {
                var outbound = BuildOutbound(profile, outboundTag, result);
                if (outbound == null)
                {
                    continue;
                }

                outbounds.Add(outbound);
            }

            inbounds.Add(BuildInbound(proxy));
            rules.Add(new Dictionary<string, object?>
            {
                ["type"] = "field",
                ["inboundTag"] = new[] { proxy.InboundTag },
                ["outboundTag"] = outboundTag
            });
        }

        if (outbounds.Count == 0)
        {
            result.Errors.Add("Не удалось собрать ни одного outbound — проверьте профили.");
            return result;
        }

        // DIRECT и BLOCK на случай явных правил внутри ядра.
        outbounds.Add(new Dictionary<string, object?>
        {
            ["tag"] = "direct",
            ["protocol"] = "freedom",
            ["settings"] = new Dictionary<string, object?> { ["domainStrategy"] = "UseIP" }
        });

        outbounds.Add(new Dictionary<string, object?>
        {
            ["tag"] = "block",
            ["protocol"] = "blackhole",
            ["settings"] = new Dictionary<string, object?>()
        });

        // Защита от петель: служебные процессы никогда не уходят в прокси.
        var excluded = new List<string> { "xray.exe", "ProxyBridge_CLI.exe", "ProxyBridge.exe", "Honest.AppRouter.exe" };
        if (loopbackExcludeProcesses != null)
        {
            excluded.AddRange(loopbackExcludeProcesses.Where(e => !string.IsNullOrWhiteSpace(e)));
        }

        rules.Add(new Dictionary<string, object?>
        {
            ["type"] = "field",
            ["outboundTag"] = "direct",
            ["domain"] = new[] { "localhost", "geoip:private" },
            ["process"] = excluded.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        });

        if (options.BlockQuicWhenUnsupported)
        {
            rules.Add(new Dictionary<string, object?>
            {
                ["type"] = "field",
                ["outboundTag"] = "block",
                ["network"] = "udp",
                ["port"] = "443"
            });
            result.Warnings.Add("UDP/443 (QUIC) блокируется для профилей без поддержки UDP.");
        }

        var config = new Dictionary<string, object?>
        {
            ["log"] = new Dictionary<string, object?>
            {
                ["loglevel"] = options.LogLevel,
                ["access"] = "none",
                ["error"] = "none",
                ["dnsLog"] = false
            },
            ["stats"] = new Dictionary<string, object?>(),
            ["policy"] = new Dictionary<string, object?>
            {
                ["system"] = new Dictionary<string, object?>
                {
                    ["statsInboundUplink"] = true,
                    ["statsInboundDownlink"] = true,
                    ["statsOutboundUplink"] = true,
                    ["statsOutboundDownlink"] = true
                }
            },
            ["api"] = new Dictionary<string, object?>
            {
                ["tag"] = "api",
                ["services"] = new[] { "HandlerService", "StatsService" }
            },
            ["inbounds"] = inbounds,
            ["outbounds"] = outbounds,
            ["routing"] = new Dictionary<string, object?>
            {
                ["domainStrategy"] = options.RouteDnsThroughProxy ? "IPIfNonMatch" : "AsIs",
                ["rules"] = rules
            }
        };

        result.Json = JsonSerializer.Serialize(config, JsonOptions);
        result.InboundCount = inbounds.Count;
        result.OutboundCount = outbounds.Count;
        return result;
    }

    private static Dictionary<string, object?> BuildInbound(LocalProxy proxy)
    {
        var settings = new Dictionary<string, object?>();

        if (proxy.Kind == LocalProxyKind.Socks5)
        {
            settings["auth"] = "noauth";
            settings["udp"] = true;
            settings["ip"] = proxy.ListenAddress;
        }
        else
        {
            settings["allowTransparent"] = false;
        }

        return new Dictionary<string, object?>
        {
            ["tag"] = proxy.InboundTag,
            ["listen"] = proxy.ListenAddress,
            ["port"] = proxy.Port,
            ["protocol"] = proxy.Kind == LocalProxyKind.Socks5 ? "socks" : "http",
            ["settings"] = settings,
            ["sniffing"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["destOverride"] = new[] { "http", "tls", "quic" },
                ["routeOnly"] = false
            },
            ["streamSettings"] = new Dictionary<string, object?> { ["network"] = "tcp" }
        };
    }

    private static Dictionary<string, object?>? BuildOutbound(VlessProfile profile, string tag, XrayConfigResult result)
    {
        var user = new Dictionary<string, object?>
        {
            ["id"] = profile.Uuid,
            ["encryption"] = "none"
        };

        if (!string.IsNullOrWhiteSpace(profile.Flow))
        {
            user["flow"] = profile.Flow;
        }

        var stream = new Dictionary<string, object?>
        {
            ["network"] = profile.Transport switch
            {
                TransportKind.Tcp => "tcp",
                TransportKind.WebSocket => "ws",
                TransportKind.Grpc => "grpc",
                TransportKind.HttpUpgrade => "httpupgrade",
                TransportKind.Xhttp => "xhttp",
                TransportKind.Http2 => "http",
                _ => "tcp"
            },
            ["security"] = profile.Security switch
            {
                SecurityKind.Reality => "reality",
                SecurityKind.Tls => "tls",
                _ => "none"
            }
        };

        switch (profile.Transport)
        {
            case TransportKind.WebSocket:
                stream["wsSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path,
                    ["headers"] = string.IsNullOrWhiteSpace(profile.Host)
                        ? null
                        : new Dictionary<string, object?> { ["Host"] = profile.Host }
                };
                break;

            case TransportKind.Grpc:
                var grpc = new Dictionary<string, object?>
                {
                    ["serviceName"] = profile.ServiceName
                };
                if (!string.IsNullOrWhiteSpace(profile.Authority))
                {
                    grpc["authority"] = profile.Authority;
                }

                if (!string.IsNullOrWhiteSpace(profile.Mode) && profile.Mode.Contains("multi", StringComparison.OrdinalIgnoreCase))
                {
                    grpc["multiMode"] = true;
                }

                stream["grpcSettings"] = grpc;
                break;

            case TransportKind.HttpUpgrade:
                stream["httpupgradeSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path,
                    ["host"] = profile.Host
                };
                break;

            case TransportKind.Xhttp:
                var xhttp = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path,
                    ["host"] = profile.Host
                };
                if (!string.IsNullOrWhiteSpace(profile.Mode))
                {
                    xhttp["mode"] = profile.Mode;
                }

                stream["xhttpSettings"] = xhttp;
                break;

            case TransportKind.Http2:
                stream["httpSettings"] = new Dictionary<string, object?>
                {
                    ["path"] = string.IsNullOrWhiteSpace(profile.Path) ? "/" : profile.Path,
                    ["host"] = string.IsNullOrWhiteSpace(profile.Host) ? new[] { profile.ServerName } : new[] { profile.Host }
                };
                break;

            default:
                stream["tcpSettings"] = new Dictionary<string, object?>
                {
                    ["header"] = new Dictionary<string, object?> { ["type"] = "none" }
                };
                break;
        }

        if (profile.Security == SecurityKind.Reality)
        {
            stream["realitySettings"] = new Dictionary<string, object?>
            {
                ["serverName"] = profile.ServerName,
                ["fingerprint"] = string.IsNullOrWhiteSpace(profile.Fingerprint) ? "chrome" : profile.Fingerprint,
                ["publicKey"] = profile.PublicKey,
                ["shortId"] = profile.ShortId,
                ["spiderX"] = profile.SpiderX,
                ["show"] = false
            };
        }
        else if (profile.Security == SecurityKind.Tls)
        {
            var alpn = string.IsNullOrWhiteSpace(profile.Alpn)
                ? new[] { "h2", "http/1.1" }
                : profile.Alpn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            stream["tlsSettings"] = new Dictionary<string, object?>
            {
                ["serverName"] = string.IsNullOrWhiteSpace(profile.ServerName) ? profile.Address : profile.ServerName,
                ["allowInsecure"] = false,
                ["alpn"] = alpn,
                ["fingerprint"] = string.IsNullOrWhiteSpace(profile.Fingerprint) ? "chrome" : profile.Fingerprint
            };
        }

        return new Dictionary<string, object?>
        {
            ["tag"] = tag,
            ["protocol"] = "vless",
            ["settings"] = new Dictionary<string, object?>
            {
                ["vnext"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["address"] = profile.Address,
                        ["port"] = profile.Port,
                        ["users"] = new object[] { user }
                    }
                }
            },
            ["streamSettings"] = stream
        };
    }
}
