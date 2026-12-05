using System.Text.Json;
using Honest.AppRouter.Core.Generation;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Parsing;

namespace Honest.AppRouter.Tests;

/// <summary>Тесты генераторов конфигурации Xray и профиля ProxyBridge.</summary>
public static class GeneratorTests
{
    private const string Uuid = "a3480f3f-8436-4a63-8a15-2125855a1cf4";

    private static VlessProfile MakeProfile(string name, string host, int port = 443, SecurityKind security = SecurityKind.Tls)
    {
        var uri = security == SecurityKind.Reality
            ? $"vless://{Uuid}@{host}:{port}?security=reality&type=tcp&sni=www.microsoft.com&pbk=KEY&sid=ab&flow=xtls-rprx-vision#{name}"
            : $"vless://{Uuid}@{host}:{port}?security=tls&type=tcp&sni={host}#{name}";

        var parsed = VlessUriParser.Parse(uri);
        Assert.True(parsed.Success, parsed.Summary);
        return parsed.Profile!;
    }

    private static List<LocalProxy> MakeProxies(VlessProfile profile, int socksPort, int httpPort) => new()
    {
        new LocalProxy { ProfileId = profile.Id, Kind = LocalProxyKind.Socks5, Port = socksPort },
        new LocalProxy { ProfileId = profile.Id, Kind = LocalProxyKind.Http, Port = httpPort }
    };

    public static void Register()
    {
        TestHost.Add("unit", "Xray: один inbound на каждый прокси, маршрутизация по inboundTag", () =>
        {
            var profile = MakeProfile("DE", "de.example.com");
            var proxies = MakeProxies(profile, 10801, 11801);

            var result = XrayConfigGenerator.Generate(new[] { profile }, proxies, new XrayConfigOptions { ApiPort = 10810 });
            Assert.True(result.IsValid, string.Join("; ", result.Errors));

            using var doc = JsonDocument.Parse(result.Json);
            var inbounds = doc.RootElement.GetProperty("inbounds");
            var outbounds = doc.RootElement.GetProperty("outbounds");
            var rules = doc.RootElement.GetProperty("routing").GetProperty("rules");

            // api + socks + http
            Assert.Equal(3, inbounds.GetArrayLength());
            // vless + direct + block
            Assert.Equal(3, outbounds.GetArrayLength());

            var ruleText = rules.GetRawText();
            Assert.Contains(ruleText, proxies[0].InboundTag);
            Assert.Contains(ruleText, proxies[1].InboundTag);
            Assert.Contains(ruleText, "out-" + profile.Id);
            Assert.Contains(ruleText, "geoip:private", "локальные сети не уходят в тоннель");
            Assert.Contains(ruleText, "xray.exe", "служебный процесс исключён из перехвата");
        });

        TestHost.Add("unit", "Xray: REALITY переносится в realitySettings", () =>
        {
            var profile = MakeProfile("NL", "nl.example.com", 8443, SecurityKind.Reality);
            var result = XrayConfigGenerator.Generate(
                new[] { profile }, MakeProxies(profile, 10802, 11802), new XrayConfigOptions { ApiPort = 10810 });

            Assert.True(result.IsValid, string.Join("; ", result.Errors));
            Assert.Contains(result.Json, "\"security\": \"reality\"");
            Assert.Contains(result.Json, "publicKey");
            Assert.Contains(result.Json, "xtls-rprx-vision");
            Assert.Contains(result.Json, "shortId");
        });

        TestHost.Add("unit", "Xray: XHTTP переносится в xhttpSettings", () =>
        {
            var parsed = VlessUriParser.Parse(
                $"vless://{Uuid}@x.example.com:443?security=tls&type=xhttp&path=%2Fapi&host=cdn.example.com&mode=auto#X");
            Assert.True(parsed.Success, parsed.Summary);

            var profile = parsed.Profile!;
            var result = XrayConfigGenerator.Generate(
                new[] { profile }, MakeProxies(profile, 10803, 11803), new XrayConfigOptions { ApiPort = 10810 });

            Assert.True(result.IsValid, string.Join("; ", result.Errors));
            Assert.Contains(result.Json, "xhttpSettings");
            Assert.Contains(result.Json, "/api");
        });

        TestHost.Add("unit", "Xray: одинаковые порты дают ошибку, а не тихую подмену", () =>
        {
            var p1 = MakeProfile("A", "a.example.com");
            var p2 = MakeProfile("B", "b.example.com");
            var proxies = new List<LocalProxy>
            {
                new() { ProfileId = p1.Id, Kind = LocalProxyKind.Socks5, Port = 10801 },
                new() { ProfileId = p2.Id, Kind = LocalProxyKind.Socks5, Port = 10801 }
            };

            var result = XrayConfigGenerator.Generate(new[] { p1, p2 }, proxies, new XrayConfigOptions { ApiPort = 10810 });
            Assert.False(result.IsValid, "дубликат порта должен отклоняться");
            Assert.True(result.Errors.Any(e => e.Contains("10801")), "ошибка должна указывать порт");
        });

        TestHost.Add("unit", "Xray: прокси без профиля отклоняется", () =>
        {
            var profile = MakeProfile("A", "a.example.com");
            var proxies = new List<LocalProxy>
            {
                new() { ProfileId = "нетакого", Kind = LocalProxyKind.Socks5, Port = 10801 }
            };

            var result = XrayConfigGenerator.Generate(new[] { profile }, proxies, new XrayConfigOptions { ApiPort = 10810 });
            Assert.False(result.IsValid);
        });

        TestHost.Add("unit", "pbprofile: схема, порядок и исключения служебных процессов", () =>
        {
            var profile = MakeProfile("DE", "de.example.com");
            var proxies = MakeProxies(profile, 10801, 11801);

            var apps = new List<AppRoute>
            {
                new() { DisplayName = "Telegram", ProcessName = "Telegram.exe", Action = RouteAction.Proxy, TargetKind = RouteTargetKind.Profile, TargetId = profile.Id },
                new() { DisplayName = "Chrome", ProcessName = "chrome.exe", Action = RouteAction.Direct, TargetKind = RouteTargetKind.Direct }
            };

            var result = ProxyBridgeProfileGenerator.Generate(apps, new List<RouteRule>(), new[] { profile }, proxies, new List<ProxyGroup>());
            Assert.True(result.Errors.Count == 0, string.Join("; ", result.Errors));

            using var doc = JsonDocument.Parse(result.Json);
            Assert.Equal("1.0", doc.RootElement.GetProperty("Version").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("ProxyConfigs").GetArrayLength());

            var rules = doc.RootElement.GetProperty("ProxyRules");
            var raw = rules.GetRawText();
            Assert.Contains(raw, "xray.exe");
            Assert.Contains(raw, "ProxyBridge_CLI.exe");

            var telegram = rules.EnumerateArray().First(r => r.GetProperty("ProcessName").GetString() == "Telegram.exe");
            Assert.Equal("PROXY", telegram.GetProperty("Action").GetString());
            Assert.True(telegram.GetProperty("ProxyConfigId").GetInt32() > 0, "PROXY должен ссылаться на конфиг прокси");

            var chrome = rules.EnumerateArray().First(r => r.GetProperty("ProcessName").GetString() == "chrome.exe");
            Assert.Equal("DIRECT", chrome.GetProperty("Action").GetString());
        });

        TestHost.Add("unit", "pbprofile: недоступный маршрут превращается в BLOCK, а не в DIRECT", () =>
        {
            var profile = MakeProfile("DE", "de.example.com");
            var apps = new List<AppRoute>
            {
                new() { DisplayName = "Telegram", ProcessName = "Telegram.exe", Action = RouteAction.Proxy, TargetKind = RouteTargetKind.Profile, TargetId = profile.Id }
            };

            var result = ProxyBridgeProfileGenerator.Generate(
                apps, new List<RouteRule>(), new[] { profile }, new List<LocalProxy>(), new List<ProxyGroup>());

            // Fail-closed: без прокси приложение блокируется, но не уходит напрямую.
            using var doc = JsonDocument.Parse(result.Json);
            var telegram = doc.RootElement.GetProperty("ProxyRules").EnumerateArray()
                .First(r => r.GetProperty("ProcessName").GetString() == "Telegram.exe");

            Assert.Equal("BLOCK", telegram.GetProperty("Action").GetString());
            Assert.True(result.Warnings.Any(w => w.Contains("заблокирован")), "должно быть предупреждение о блокировке");
        });

        TestHost.Add("unit", "pbprofile: чтение экспортированного файла", () =>
        {
            var profile = MakeProfile("DE", "de.example.com");
            var apps = new List<AppRoute>
            {
                new() { DisplayName = "Telegram", ProcessName = "Telegram.exe", Action = RouteAction.Proxy, TargetKind = RouteTargetKind.Profile, TargetId = profile.Id }
            };

            var generated = ProxyBridgeProfileGenerator.Generate(
                apps, new List<RouteRule>(), new[] { profile }, MakeProxies(profile, 10801, 11801), new List<ProxyGroup>());

            var (rules, proxies, error) = ProxyBridgeProfileGenerator.Read(generated.Json);
            Assert.Null(error);
            Assert.True(proxies.Count == 2, "два прокси-конфига");
            Assert.True(rules.Count >= 5, "служебные + пользовательские правила");
        });

        TestHost.Add("unit", "Правила маршрутизации: приоритет и домены", () =>
        {
            var profile = MakeProfile("DE", "de.example.com");
            var proxies = MakeProxies(profile, 10801, 11801);
            var rule = new RouteRule
            {
                Name = "github через прокси",
                Priority = 10,
                ProcessName = "chrome.exe",
                Domains = "github.com; *.github.com",
                Ports = "443",
                Protocol = RuleProtocol.Tcp,
                Action = RouteAction.Proxy,
                TargetId = proxies[0].Id
            };

            var result = ProxyBridgeProfileGenerator.Generate(
                new List<AppRoute>(), new[] { rule }, new[] { profile }, proxies, new List<ProxyGroup>());

            using var doc = JsonDocument.Parse(result.Json);
            var match = doc.RootElement.GetProperty("ProxyRules").EnumerateArray()
                .First(r => r.GetProperty("ProcessName").GetString() == "chrome.exe");

            Assert.Equal("PROXY", match.GetProperty("Action").GetString());
            Assert.Equal("TCP", match.GetProperty("Protocol").GetString());
            Assert.Equal("443", match.GetProperty("TargetPorts").GetString());
            Assert.Contains(match.GetProperty("TargetHosts").GetString()!, "github.com");
        });

        TestHost.Add("unit", "Приватность: UUID и ключи вычищаются из отчётов", () =>
        {
            var protector = new Infrastructure.Security.DpapiSecretProtector();
            var text = $"Ссылка vless://{Uuid}@host:443?pbk=SECRETKEY123&token=abc\n    URL https://sub.example.com/api/v1/secret-token-xyz";
            var scrubbed = protector.Scrub(text);

            Assert.NotContains(scrubbed, Uuid);
            Assert.NotContains(scrubbed, "SECRETKEY123");
            Assert.Contains(scrubbed, "<UUID>");
            Assert.Contains(scrubbed, "<PUBKEY>");
        });
    }
}
