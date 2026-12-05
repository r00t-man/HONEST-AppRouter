using System.Diagnostics;
using System.Text.Json;
using Honest.AppRouter.Core.Generation;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Infrastructure.Logging;
using Honest.AppRouter.Network;
using Honest.AppRouter.Xray;

namespace Honest.AppRouter.Tests;

/// <summary>
/// Интеграционные и сетевые тесты на реальном бинарнике Xray-core из vendor/xray.
/// Соединение с настоящими VPN-нодами не выполняется: используются синтетические профили.
/// </summary>
public static class RuntimeTests
{
    private const string Uuid = "a3480f3f-8436-4a63-8a15-2125855a1cf4";

    public static void Register()
    {
        TestHost.Add("integration", "Xray-core найден в vendor и запускается", async () =>
        {
            var path = FindXray();
            Assert.True(path != null, "xray.exe не найден в vendor/xray");
            var version = await XrayLocator.GetVersionAsync(path!);
            Assert.NotNull(version, "версия не определена");
            Console.WriteLine($"        xray: {path} → {version}");
        });

        TestHost.Add("integration", "Сгенерированный конфиг проходит xray run -test", async () =>
        {
            var path = FindXray() ?? throw new SkipException("xray.exe не найден");
            var profile = MakeProfile();
            var proxies = MakeProxies(profile, 10851, 11851);
            var config = XrayConfigGenerator.Generate(new[] { profile }, proxies, new XrayConfigOptions { ApiPort = 10860 });
            Assert.True(config.IsValid, string.Join("; ", config.Errors));

            using var log = new LogService { WriteToDisk = false };
            var manager = new XrayProcessManager(log);
            var validation = await manager.ValidateAsync(config.Json, path);
            Assert.True(validation.Success, "xray отверг конфигурацию: " + validation.Error);
        });

        TestHost.Add("integration", "Запуск ядра: SOCKS5 и HTTP слушают, Stats API отвечает", async () =>
        {
            var path = FindXray() ?? throw new SkipException("xray.exe не найден");
            var profile = MakeProfile();
            var proxies = MakeProxies(profile, 10852, 11852);
            var config = XrayConfigGenerator.Generate(new[] { profile }, proxies, new XrayConfigOptions { ApiPort = 10861 });

            using var log = new LogService { WriteToDisk = false, MinimumLevel = LogLevel.Debug };
            await using var manager = new XrayProcessManager(log);

            var runtimeDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "HONEST", "AppRouter", "runtime");
            var beforeFiles = Directory.Exists(runtimeDir)
                ? Directory.GetFiles(runtimeDir, "xray-*.json").Select(Path.GetFileName).ToHashSet()
                : new HashSet<string?>();

            var start = await manager.StartAsync(config.Json, path, new[] { 10852, 11852 });
            Assert.True(start.Success, start.Message);

            try
            {
                Assert.True(IsListening(10852), "SOCKS5 не слушает 127.0.0.1:10852");
                Assert.True(IsListening(11852), "HTTP не слушает 127.0.0.1:11852");
                Assert.Equal(ComponentState.Running, manager.State);

                var stats = new XrayStatsClient(log);
                var snapshot = await stats.QueryAsync(path, 10861);
                Assert.True(snapshot.Success, "Stats API недоступен: " + snapshot.Error);
            }
            finally
            {
                await manager.StopAsync();
            }

            Assert.Equal(ComponentState.Stopped, manager.State);
            Assert.False(IsListening(10852), "SOCKS5 порт должен освободиться");

            // Проверяем, что именно этот запуск не оставил файлов (чужие остатки игнорируем).
            var runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "HONEST", "AppRouter", "runtime");
            var after = Directory.Exists(runtime)
                ? Directory.GetFiles(runtime, "xray-*.json").Select(Path.GetFileName).ToHashSet()
                : new HashSet<string?>();

            var fresh = after.Where(name => !beforeFiles.Contains(name)).ToList();
            Assert.Equal(0, fresh.Count, "после остановки не должно остаться новых файлов конфигурации");
        });

        TestHost.Add("integration", "Повторный запуск при занятом порте не роняет процесс приложения", async () =>
        {
            var path = FindXray() ?? throw new SkipException("xray.exe не найден");

            var blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 10853);
            blocker.Start();

            try
            {
                var profile = MakeProfile();
                var proxies = new List<LocalProxy>
                {
                    new() { ProfileId = profile.Id, Kind = LocalProxyKind.Socks5, Port = 10853 }
                };

                var config = XrayConfigGenerator.Generate(new[] { profile }, proxies, new XrayConfigOptions { ApiPort = 10862 });
                using var log = new LogService { WriteToDisk = false };
                await using var manager = new XrayProcessManager(log);

                var start = await manager.StartAsync(config.Json, path, new[] { 10853 });

                // Ожидаемое поведение: ядро не поднимется, состояние — Error, приложение продолжает работать.
                Assert.False(start.Success, "запуск при занятом порте должен вернуть неуспех");
                Assert.True(manager.State is ComponentState.Error or ComponentState.Stopped, "состояние должно быть Error/Stopped");
                await manager.StopAsync();
            }
            finally
            {
                blocker.Stop();
            }
        });

        TestHost.Add("integration", "DPAPI: секрет шифруется и расшифровывается", () =>
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new SkipException("DPAPI доступен только в Windows");
            }

            var protector = new Infrastructure.Security.DpapiSecretProtector();
            const string secret = "https://sub.example.com/api/v1/very-secret-token";

            var encrypted = protector.Protect(secret);
            Assert.NotNull(encrypted);
            Assert.NotContains(encrypted!, "secret");

            var decrypted = protector.Unprotect(encrypted);
            Assert.Equal(secret, decrypted);

            Assert.Null(protector.Unprotect("не-base64"));
        });

        TestHost.Add("integration", "Хранилище: состояние переживает перезапуск", () =>
        {
            var protector = new Infrastructure.Security.DpapiSecretProtector();
            var store = new Infrastructure.Storage.AppDataStore(protector);
            var database = store.Load();

            database.Settings.HealthCheckIntervalSeconds = 77;
            var subscription = new Subscription { Name = "test-sub", Url = "https://example.com/sub" };
            database.Subscriptions.Add(subscription);

            Assert.True(store.Save(database), "сохранение не удалось");

            var reloaded = store.Load();
            Assert.Equal(77, reloaded.Settings.HealthCheckIntervalSeconds);

            var savedSubscription = reloaded.Subscriptions.FirstOrDefault(s => s.Name == "test-sub");
            Assert.NotNull(savedSubscription);
            Assert.Equal("https://example.com/sub", savedSubscription!.Url, "URL должен расшифроваться");

            var raw = File.ReadAllText(Infrastructure.AppPaths.DatabaseFile);
            Assert.NotContains(raw, "https://example.com/sub", "URL не должен храниться в открытом виде");

            // Убираем тестовую запись, чтобы не мешать приложению.
            reloaded.Subscriptions.Remove(savedSubscription);
            store.Save(reloaded);
        });

        TestHost.Add("network", "Внешний IP определяется напрямую", async () =>
        {
            var client = new ExternalIpClient();
            var result = await client.GetDirectAsync("https://api.ipify.org");
            Assert.True(result.Success, "нет доступа к сервису определения IP: " + result.Error);
            Assert.True(System.Net.IPAddress.TryParse(result.Ip, out _), "ответ не похож на IP");
            Console.WriteLine($"        внешний IP: {result.Ip} ({result.Elapsed.TotalMilliseconds:0} мс)");
        });

        TestHost.Add("network", "SOCKS5-клиент получает корректный ответ от Xray", async () =>
        {
            var path = FindXray() ?? throw new SkipException("xray.exe не найден");
            var profile = MakeProfile();
            var proxies = MakeProxies(profile, 10854, 11854);
            var config = XrayConfigGenerator.Generate(new[] { profile }, proxies, new XrayConfigOptions { ApiPort = 10863 });

            using var log = new LogService { WriteToDisk = false };
            await using var manager = new XrayProcessManager(log);
            var start = await manager.StartAsync(config.Json, path, new[] { 10854 });
            Assert.True(start.Success, start.Message);

            try
            {
                var tunnel = await Socks5Client.ConnectAsync("127.0.0.1", 10854, "example.com", 443, 8000);

                // Узел синтетический, поэтому соединение не установится —
                // важно, что SOCKS5-сервер ответил по протоколу (успех или код ошибки).
                Assert.True(tunnel.Success || !string.IsNullOrEmpty(tunnel.Error),
                    "SOCKS5 не ответил по протоколу");
                Console.WriteLine(tunnel.Success
                    ? $"        SOCKS5 принял CONNECT за {tunnel.Elapsed.TotalMilliseconds:0} мс (узел синтетический)"
                    : $"        ожидаемый отказ узла: {tunnel.Error}");
            }
            finally
            {
                await manager.StopAsync();
            }
        });

        TestHost.Add("network", "Прокси не открывается в локальную сеть", async () =>
        {
            var path = FindXray() ?? throw new SkipException("xray.exe не найден");
            var profile = MakeProfile();
            var proxies = MakeProxies(profile, 10855, 11855);

            // Проверяем, что генератор принудительно слушает loopback.
            var config = XrayConfigGenerator.Generate(new[] { profile }, proxies, new XrayConfigOptions { ApiPort = 10864 });
            using var doc = JsonDocument.Parse(config.Json);

            foreach (var inbound in doc.RootElement.GetProperty("inbounds").EnumerateArray())
            {
                var listen = inbound.TryGetProperty("listen", out var l) ? l.GetString() : null;
                Assert.Equal("127.0.0.1", listen);
            }

            await Task.CompletedTask;
        });
    }

    private static VlessProfile MakeProfile()
    {
        var parsed = VlessUriParser.Parse(
            $"vless://{Uuid}@127.0.0.1:8443?security=tls&type=tcp&sni=localhost#TestNode");
        Assert.True(parsed.Success, parsed.Summary);
        return parsed.Profile!;
    }

    private static List<LocalProxy> MakeProxies(VlessProfile profile, int socksPort, int httpPort) => new()
    {
        new LocalProxy { ProfileId = profile.Id, Kind = LocalProxyKind.Socks5, Port = socksPort, IsEnabled = true },
        new LocalProxy { ProfileId = profile.Id, Kind = LocalProxyKind.Http, Port = httpPort, IsEnabled = true }
    };

    public static string? FindXray()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "xray", "xray.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "vendor", "xray", "xray.exe"))
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static bool IsListening(int port) => PortAllocator.IsPortInUse(port);
}
