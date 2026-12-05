using System.Text.Json;
using Honest.AppRouter.Core.Models;

namespace Honest.AppRouter.Core.Generation;

/// <summary>Правило в формате .pbprofile.</summary>
public sealed class ProxyBridgeRule
{
    public string ProcessName { get; set; } = "*";

    public string TargetHosts { get; set; } = "*";

    public string TargetPorts { get; set; } = "*";

    public string Protocol { get; set; } = "BOTH";

    public string Action { get; set; } = "DIRECT";

    public bool IsEnabled { get; set; } = true;

    public bool LocalhostViaProxy { get; set; }

    public int ProxyConfigId { get; set; }
}

/// <summary>Конфигурация прокси в формате .pbprofile.</summary>
public sealed class ProxyBridgeProxyConfig
{
    public int Id { get; set; }

    public string Type { get; set; } = "socks5";

    public string Host { get; set; } = "127.0.0.1";

    public string Port { get; set; } = "10801";

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;
}

/// <summary>Сгенерированный профиль ProxyBridge.</summary>
public sealed class ProxyBridgeProfileResult
{
    public string Json { get; set; } = "{}";

    public List<ProxyBridgeProxyConfig> ProxyConfigs { get; } = new();

    public List<ProxyBridgeRule> Rules { get; } = new();

    public List<string> Warnings { get; } = new();

    public List<string> Errors { get; } = new();

    /// <summary>Соответствие «имя процесса → понятное имя маршрута» для UI.</summary>
    public Dictionary<string, string> RouteLabels { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Генерирует .pbprofile строго по документированной схеме ProxyBridge 4.x.
/// Правила упорядочены по приоритету: ProxyBridge применяет первое совпавшее правило.
/// </summary>
public static class ProxyBridgeProfileGenerator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Процессы, которые никогда не должны попадать в прокси (защита от петель).</summary>
    private static readonly string[] SystemProcesses =
    {
        "xray.exe",
        "ProxyBridge_CLI.exe",
        "ProxyBridge.exe",
        "Honest.AppRouter.exe"
    };

    public static ProxyBridgeProfileResult Generate(
        IEnumerable<AppRoute> appRoutes,
        IEnumerable<RouteRule> routeRules,
        IEnumerable<VlessProfile> profiles,
        IEnumerable<LocalProxy> proxies,
        IEnumerable<ProxyGroup> groups,
        bool trafficLogging = true)
    {
        var result = new ProxyBridgeProfileResult();
        var profileList = profiles.ToList();
        var proxyList = proxies.Where(p => p.IsEnabled).ToList();
        var groupList = groups.ToList();

        // --- 1. Прокси-конфиги: по одному на каждый включённый локальный прокси ---
        var proxyConfigIdByProxyId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var proxyConfigIdByProfileId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var nextId = 1;
        foreach (var proxy in proxyList)
        {
            var config = new ProxyBridgeProxyConfig
            {
                Id = nextId,
                Type = proxy.Kind == LocalProxyKind.Socks5 ? "socks5" : "http",
                Host = proxy.ListenAddress,
                Port = proxy.Port.ToString()
            };

            result.ProxyConfigs.Add(config);
            proxyConfigIdByProxyId[proxy.Id] = nextId;

            // Для профиля предпочитаем SOCKS5 (умеет UDP), иначе HTTP.
            if (!proxyConfigIdByProfileId.ContainsKey(proxy.ProfileId) ||
                proxy.Kind == LocalProxyKind.Socks5)
            {
                proxyConfigIdByProfileId[proxy.ProfileId] = nextId;
            }

            nextId++;
        }

        // --- 2. Системные правила-исключения идут первыми ---
        foreach (var process in SystemProcesses)
        {
            result.Rules.Add(new ProxyBridgeRule
            {
                ProcessName = process,
                Action = "DIRECT",
                Protocol = "BOTH",
                IsEnabled = true,
                ProxyConfigId = 0
            });
        }

        // --- 3. Правила из расширенного редактора (по приоритету) ---
        foreach (var rule in routeRules.Where(r => r.IsEnabled).OrderBy(r => r.Priority))
        {
            var proxyConfigId = ResolveProxyConfigId(rule.TargetId, rule.Action, proxyConfigIdByProxyId, proxyConfigIdByProfileId);

            if (rule.Action == RouteAction.Proxy && proxyConfigId == 0)
            {
                result.Warnings.Add($"Правило «{rule.Name}» пропущено: цель не найдена среди активных прокси.");
                continue;
            }

            var hosts = new List<string>();
            if (!string.IsNullOrWhiteSpace(rule.Addresses))
            {
                hosts.Add(rule.Addresses.Replace("\r", string.Empty).Replace("\n", " ").Trim());
            }

            if (!string.IsNullOrWhiteSpace(rule.Domains))
            {
                hosts.Add(rule.Domains.Replace("\r", string.Empty).Replace("\n", " ").Trim());
            }

            var pbRule = new ProxyBridgeRule
            {
                ProcessName = string.IsNullOrWhiteSpace(rule.ProcessName) ? "*" : rule.ProcessName,
                TargetHosts = hosts.Count == 0 ? "*" : string.Join("; ", hosts),
                TargetPorts = string.IsNullOrWhiteSpace(rule.Ports) ? "*" : rule.Ports,
                Protocol = rule.Protocol switch
                {
                    RuleProtocol.Tcp => "TCP",
                    RuleProtocol.Udp => "UDP",
                    _ => "BOTH"
                },
                Action = rule.Action switch
                {
                    RouteAction.Proxy => "PROXY",
                    RouteAction.Block => "BLOCK",
                    _ => "DIRECT"
                },
                IsEnabled = true,
                LocalhostViaProxy = rule.LocalhostViaProxy,
                ProxyConfigId = proxyConfigId
            };

            result.Rules.Add(pbRule);
            result.RouteLabels[pbRule.ProcessName] = rule.Name;
        }

        // --- 4. Приложения пользователя ---
        foreach (var app in appRoutes.Where(a => a.IsEnabled))
        {
            var proxyConfigId = ResolveProxyConfigId(app.TargetId, app.Action, proxyConfigIdByProxyId, proxyConfigIdByProfileId);

            if (app.Action == RouteAction.Proxy && proxyConfigId == 0)
            {
                // Политика fail-closed: маршрут недоступен → BLOCK, а не тихий DIRECT.
                // Без явного правила ProxyBridge отправил бы трафик напрямую.
                result.Rules.Add(new ProxyBridgeRule
                {
                    ProcessName = string.IsNullOrWhiteSpace(app.ProcessName) ? "*" : app.ProcessName,
                    TargetHosts = "*",
                    TargetPorts = "*",
                    Protocol = "BOTH",
                    Action = "BLOCK",
                    IsEnabled = true,
                    ProxyConfigId = 0
                });

                result.Warnings.Add(
                    $"«{app.DisplayName}»: маршрут недоступен — трафик заблокирован (fail-closed), а не отправлен напрямую.");
                continue;
            }

            var processName = app.MatchFullPath && !string.IsNullOrWhiteSpace(app.ExecutablePath)
                ? app.ExecutablePath
                : (string.IsNullOrWhiteSpace(app.ProcessName) ? "*" : app.ProcessName);

            // Группа балансировки пока не транслируется в один прокси — фиксируем предупреждение.
            if (app.TargetKind == RouteTargetKind.Group)
            {
                var group = groupList.FirstOrDefault(g => g.Id == app.TargetId);
                result.Warnings.Add(
                    $"«{app.DisplayName}»: группа «{group?.Name ?? app.TargetId}» пока управляется приложением, а не ProxyBridge — используется первый активный участник.");
            }

            result.Rules.Add(new ProxyBridgeRule
            {
                ProcessName = processName,
                TargetHosts = "*",
                TargetPorts = "*",
                Protocol = "BOTH",
                Action = app.Action switch
                {
                    RouteAction.Proxy => "PROXY",
                    RouteAction.Block => "BLOCK",
                    _ => "DIRECT"
                },
                IsEnabled = true,
                LocalhostViaProxy = false,
                ProxyConfigId = proxyConfigId
            });

            result.RouteLabels[processName] = app.DisplayName;
        }

        if (result.Rules.Count == SystemProcesses.Length)
        {
            result.Warnings.Add("Нет пользовательских правил: весь трафик пойдёт напрямую.");
        }

        var document = new Dictionary<string, object?>
        {
            ["Version"] = "1.0",
            ["IsTrafficLoggingEnabled"] = trafficLogging,
            ["ProxyConfigs"] = result.ProxyConfigs.Select(c => new Dictionary<string, object?>
            {
                ["Id"] = c.Id,
                ["Type"] = c.Type,
                ["Host"] = c.Host,
                ["Port"] = c.Port,
                ["Username"] = c.Username,
                ["Password"] = c.Password
            }).ToArray(),
            ["ProxyRules"] = result.Rules.Select(r => new Dictionary<string, object?>
            {
                ["ProcessName"] = r.ProcessName,
                ["TargetHosts"] = r.TargetHosts,
                ["TargetPorts"] = r.TargetPorts,
                ["Protocol"] = r.Protocol,
                ["Action"] = r.Action,
                ["IsEnabled"] = r.IsEnabled,
                ["LocalhostViaProxy"] = r.LocalhostViaProxy,
                ["ProxyConfigId"] = r.ProxyConfigId
            }).ToArray()
        };

        result.Json = JsonSerializer.Serialize(document, JsonOptions);
        return result;
    }

    private static int ResolveProxyConfigId(
        string targetId,
        RouteAction action,
        Dictionary<string, int> byProxyId,
        Dictionary<string, int> byProfileId)
    {
        if (action != RouteAction.Proxy || string.IsNullOrWhiteSpace(targetId))
        {
            return 0;
        }

        if (byProxyId.TryGetValue(targetId, out var proxyConfigId))
        {
            return proxyConfigId;
        }

        return byProfileId.TryGetValue(targetId, out var profileConfigId) ? profileConfigId : 0;
    }

    /// <summary>Читает существующий .pbprofile (для импорта правил).</summary>
    public static (List<ProxyBridgeRule> Rules, List<ProxyBridgeProxyConfig> Proxies, string? Error) Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var proxies = new List<ProxyBridgeProxyConfig>();
            if (root.TryGetProperty("ProxyConfigs", out var configs) && configs.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in configs.EnumerateArray())
                {
                    proxies.Add(new ProxyBridgeProxyConfig
                    {
                        Id = item.TryGetProperty("Id", out var id) ? id.GetInt32() : 0,
                        Type = item.TryGetProperty("Type", out var t) ? t.GetString() ?? "socks5" : "socks5",
                        Host = item.TryGetProperty("Host", out var h) ? h.GetString() ?? string.Empty : string.Empty,
                        Port = item.TryGetProperty("Port", out var p) ? (p.ValueKind == JsonValueKind.Number ? p.GetInt32().ToString() : p.GetString() ?? string.Empty) : string.Empty,
                        Username = item.TryGetProperty("Username", out var u) ? u.GetString() ?? string.Empty : string.Empty,
                        Password = item.TryGetProperty("Password", out var pw) && pw.ValueKind == JsonValueKind.String ? pw.GetString() ?? string.Empty : string.Empty
                    });
                }
            }

            var rules = new List<ProxyBridgeRule>();
            if (root.TryGetProperty("ProxyRules", out var ruleArray) && ruleArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in ruleArray.EnumerateArray())
                {
                    rules.Add(new ProxyBridgeRule
                    {
                        ProcessName = item.TryGetProperty("ProcessName", out var pn) ? pn.GetString() ?? "*" : "*",
                        TargetHosts = item.TryGetProperty("TargetHosts", out var th) ? th.GetString() ?? "*" : "*",
                        TargetPorts = item.TryGetProperty("TargetPorts", out var tp) ? tp.GetString() ?? "*" : "*",
                        Protocol = item.TryGetProperty("Protocol", out var pr) ? pr.GetString() ?? "BOTH" : "BOTH",
                        Action = item.TryGetProperty("Action", out var a) ? a.GetString() ?? "DIRECT" : "DIRECT",
                        IsEnabled = !item.TryGetProperty("IsEnabled", out var en) || en.ValueKind != JsonValueKind.False,
                        LocalhostViaProxy = item.TryGetProperty("LocalhostViaProxy", out var lh) && lh.ValueKind == JsonValueKind.True,
                        ProxyConfigId = item.TryGetProperty("ProxyConfigId", out var pc) && pc.ValueKind == JsonValueKind.Number ? pc.GetInt32() : 0
                    });
                }
            }

            return (rules, proxies, null);
        }
        catch (Exception ex)
        {
            return (new List<ProxyBridgeRule>(), new List<ProxyBridgeProxyConfig>(), ex.Message);
        }
    }
}
