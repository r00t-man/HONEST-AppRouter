using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Infrastructure.Logging;
using Honest.AppRouter.Infrastructure.Security;
using Honest.AppRouter.Infrastructure.Storage;
using Honest.AppRouter.Xray;

namespace Honest.AppRouter.Tests;

/// <summary>
/// Реальные сетевые испытания на импортированных профилях пользователя.
/// Читает защищённое хранилище приложения ТОЛЬКО НА ЧТЕНИЕ, поднимает временный экземпляр
/// Xray на свободных портах, выполняет HTTPS-запросы через туннель и печатает таблицу.
/// Секреты (UUID, ключи) в вывод не попадают.
/// </summary>
public static class RealProfileTests
{
    public static void Register()
    {
        TestHost.Add("profiles", "Изолированная проверка всех импортированных профилей", async () =>
        {
            var profiles = LoadProfiles();

            if (profiles.Count == 0)
            {
                throw new SkipException("в хранилище приложения нет профилей");
            }

            var xray = RuntimeTests.FindXray() ?? throw new SkipException("xray.exe не найден");

            using var log = new LogService { WriteToDisk = false, MinimumLevel = LogLevel.Info };
            var probe = new IsolatedProfileProbe(log);
            var options = new ProbeOptions { Attempts = 3, TimeoutMs = 15000 };

            // Параллельно, но не более трёх одновременно: щадим канал и серверы.
            using var throttle = new SemaphoreSlim(3, 3);
            var tasks = profiles.Select(async profile =>
            {
                await throttle.WaitAsync().ConfigureAwait(false);
                try
                {
                    var report = await probe.ProbeAsync(profile, xray, options).ConfigureAwait(false);
                    return (Profile: profile, Report: report);
                }
                finally
                {
                    throttle.Release();
                }
            }).ToArray();

            var reports = (await Task.WhenAll(tasks)).OrderBy(r => profiles.IndexOf(r.Profile)).ToList();

            PrintTable(reports);

            var verified = reports.Count(r => r.Report.IsVerified);
            Console.WriteLine();
            Console.WriteLine($"        Итог: туннель подтверждён у {verified} из {reports.Count} профилей.");

            // Тест не падает, если узел недоступен: это фактический результат, а не дефект кода.
            Assert.True(reports.All(r => r.Report.Tunnel != TunnelVerdict.NotTested),
                "у каждого профиля должен быть вердикт по туннелю");
        });

        TestHost.Add("profiles", "Одновременный запуск всех профилей: независимые порты и внешние IP", async () =>
        {
            var profiles = LoadProfiles();
            if (profiles.Count < 2)
            {
                throw new SkipException("нужно минимум два профиля");
            }

            var xray = RuntimeTests.FindXray() ?? throw new SkipException("xray.exe не найден");

            using var log = new LogService { WriteToDisk = false, MinimumLevel = LogLevel.Warning };

            // Отдельные порты на каждый профиль.
            var proxies = new List<LocalProxy>();
            foreach (var profile in profiles)
            {
                var socks = Honest.AppRouter.Core.Net.PortAllocator.FindFree(21000 + proxies.Count * 2);
                var http = Honest.AppRouter.Core.Net.PortAllocator.FindFree(socks + 1);
                proxies.Add(new LocalProxy { ProfileId = profile.Id, Kind = LocalProxyKind.Socks5, Port = socks });
                proxies.Add(new LocalProxy { ProfileId = profile.Id, Kind = LocalProxyKind.Http, Port = http });
            }

            var config = Honest.AppRouter.Core.Generation.XrayConfigGenerator.Generate(
                profiles,
                proxies,
                new Honest.AppRouter.Core.Generation.XrayConfigOptions { ApiPort = 21500 });

            Assert.True(config.IsValid, string.Join("; ", config.Errors));

            await using var manager = new XrayProcessManager(log);
            var start = await manager.StartAsync(config.Json, xray, proxies.Select(p => p.Port).ToArray());
            Assert.True(start.Success, start.Message);

            try
            {
                Console.WriteLine();
                Console.WriteLine("        профиль                      порт   внешний IP       медиана");
                Console.WriteLine("        ─────────────────────────────────────────────────────────────");

                var verified = 0;

                foreach (var profile in profiles)
                {
                    var socks = proxies.First(p => p.ProfileId == profile.Id && p.Kind == LocalProxyKind.Socks5);
                    var result = await ProbeThroughProxyAsync(socks.Port, options: 12000);

                    if (result.Success)
                    {
                        verified++;
                    }

                    Console.WriteLine($"        {Pad(profile.DisplayName, 28)} {socks.Port,5}  {Pad(result.Ip, 15)}  {(result.Success ? result.Ms.ToString("0") + " мс" : "— " + result.Error)}");
                }

                Console.WriteLine();
                Console.WriteLine($"        Работающих прокси: {verified} из {profiles.Count}");
                Assert.True(verified >= 1, "хотя бы один прокси обязан передавать реальный трафик");
            }
            finally
            {
                await manager.StopAsync();
            }

            // После остановки порты должны освободиться.
            await Task.Delay(300);
            foreach (var proxy in proxies)
            {
                Assert.False(Honest.AppRouter.Core.Net.PortAllocator.IsPortInUse(proxy.Port),
                    $"порт {proxy.Port} не освободился");
            }
        });
    }

    private static async Task<(bool Success, string Ip, double Ms, string Error)> ProbeThroughProxyAsync(int socksPort, int options)
    {
        try
        {
            using var handler = new System.Net.Http.SocketsHttpHandler
            {
                Proxy = new System.Net.WebProxy($"socks5://127.0.0.1:{socksPort}"),
                UseProxy = true,
                ConnectTimeout = TimeSpan.FromMilliseconds(options),
                PooledConnectionLifetime = TimeSpan.Zero
            };

            using var client = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(options) };
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var body = await client.GetStringAsync("http://ip-api.com/json/?fields=status,query,countryCode");
            stopwatch.Stop();

            string ip = string.Empty;
            using (var document = System.Text.Json.JsonDocument.Parse(body))
            {
                if (document.RootElement.TryGetProperty("query", out var q))
                {
                    ip = q.GetString() ?? string.Empty;
                }
            }

            return (true, ip, stopwatch.Elapsed.TotalMilliseconds, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, 0, ex.InnerException?.Message ?? ex.Message);
        }
    }

    private static string Pad(string value, int width) =>
        value.Length <= width ? value.PadRight(width) : value[..(width - 1)] + "…";

    private static void PrintTable(List<(VlessProfile Profile, ProfileHealthReport Report)> reports)
    {
        Console.WriteLine();
        Console.WriteLine("        ┌────────────────────────────────────────────────────────────────────────────────────────────┐");
        Console.WriteLine("        │ профиль                    транспорт  TCP    HTTPS  SOCKS  HTTP   IP               статус   │");
        Console.WriteLine("        ├────────────────────────────────────────────────────────────────────────────────────────────┤");

        foreach (var (profile, report) in reports)
        {
            var transport = $"{profile.TransportLabel}/{profile.SecurityLabel}";
            var line = $"        │ {Pad(profile.DisplayName, 26)} {Pad(transport, 9)} {Pad(report.TcpText, 6)} {Pad(report.HttpsText, 6)} {Pad(report.SocksAccepted ? "ok" : "—", 6)} {Pad(report.HttpAccepted ? "ok" : "—", 5)} {Pad(report.ExitCountryCode.Length > 0 ? report.ExternalIp + " " + report.ExitCountryCode : report.ExternalIp, 16)} {Pad(report.StatusText, 22)} │";
            Console.WriteLine(line);

            if (!report.IsVerified)
            {
                Console.WriteLine($"        │   └─ {Pad(report.Error.Length > 0 ? report.Error : report.DiagnosticsText.Replace(Environment.NewLine, " | "), 105)} │");
            }
        }

        Console.WriteLine("        └────────────────────────────────────────────────────────────────────────────────────────────┘");
    }

    private static List<VlessProfile> LoadProfiles()
    {
        var store = new AppDataStore(new DpapiSecretProtector());
        return store.Load().Profiles.ToList();
    }
}
