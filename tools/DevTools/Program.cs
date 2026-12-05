using Honest.AppRouter.Core.Generation;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Infrastructure.Security;
using Honest.AppRouter.Infrastructure.Storage;

// Внутренний инструмент разработки и тестирования. Не входит в поставку приложения.
//
//   honest-dev list                       — профили из хранилища приложения (секреты скрыты)
//   honest-dev export-xray <file> [api]   — конфиг Xray по профилям и портам из базы
//   honest-dev export-pb <file> <rules>   — профиль ProxyBridge, rules вида A=socks:10803;D=direct;E=block

Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Length == 0)
{
    Console.WriteLine("honest-dev list | export-xray <file> [apiPort] | export-pb <file> <rules>");
    return 1;
}

var store = new AppDataStore(new DpapiSecretProtector());
var database = store.Load();

switch (args[0].ToLowerInvariant())
{
    case "list":
        ListProfiles(database);
        return 0;

    case "export-xray":
    {
        if (args.Length < 2)
        {
            Console.WriteLine("нужен путь к файлу конфигурации");
            return 1;
        }

        var apiPort = args.Length > 2 ? int.Parse(args[2]) : 10810;
        var profiles = database.Profiles.ToList();
        var proxies = database.Proxies.Where(p => p.IsEnabled).ToList();

        var config = XrayConfigGenerator.Generate(profiles, proxies, new XrayConfigOptions { ApiPort = apiPort });

        if (!config.IsValid)
        {
            Console.WriteLine("ОШИБКА: " + string.Join("; ", config.Errors));
            return 2;
        }

        File.WriteAllText(args[1], config.Json);
        Console.WriteLine($"CONFIG={args[1]}");
        Console.WriteLine($"INBOUNDS={config.InboundCount} OUTBOUNDS={config.OutboundCount}");

        foreach (var proxy in proxies)
        {
            var profile = profiles.FirstOrDefault(p => p.Id == proxy.ProfileId);
            Console.WriteLine($"PORT={proxy.Port} KIND={proxy.Kind} PROFILE={profile?.DisplayName ?? proxy.ProfileId}");
        }

        return 0;
    }

    case "export-pb":
    {
        if (args.Length < 3)
        {
            Console.WriteLine("нужен путь и правила, например: A=socks:10803;D=direct;E=block");
            return 1;
        }

        var apps = new List<AppRoute>();
        var rules = new List<RouteRule>();
        var socksByPort = database.Proxies
            .Where(p => p.Kind == LocalProxyKind.Socks5)
            .ToDictionary(p => p.Port, p => p);

        foreach (var item in args[2].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = item.Split('=', 2);
            if (parts.Length != 2)
            {
                continue;
            }

            var process = parts[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? parts[0] : parts[0] + ".exe";
            var target = parts[1].Trim().ToLowerInvariant();

            if (target == "direct")
            {
                apps.Add(new AppRoute
                {
                    DisplayName = process,
                    ProcessName = process,
                    Action = RouteAction.Direct,
                    TargetKind = RouteTargetKind.Direct,
                    IsEnabled = true
                });
                continue;
            }

            if (target == "block")
            {
                apps.Add(new AppRoute
                {
                    DisplayName = process,
                    ProcessName = process,
                    Action = RouteAction.Block,
                    TargetKind = RouteTargetKind.Block,
                    IsEnabled = true
                });
                continue;
            }

            var bits = target.Split(':', 2);
            if (bits.Length != 2 || !int.TryParse(bits[1], out var port))
            {
                Console.WriteLine($"пропущено правило: {item}");
                continue;
            }

            var proxy = socksByPort.GetValueOrDefault(port);
            if (proxy == null)
            {
                Console.WriteLine($"нет SOCKS5 на порту {port}; пропущено");
                continue;
            }

            apps.Add(new AppRoute
            {
                DisplayName = process,
                ProcessName = process,
                Action = RouteAction.Proxy,
                TargetKind = RouteTargetKind.LocalProxy,
                TargetId = proxy.Id,
                IsEnabled = true
            });
        }

        var profile = ProxyBridgeProfileGenerator.Generate(
            apps,
            rules,
            database.Profiles,
            database.Proxies,
            new List<ProxyGroup>());

        if (profile.Errors.Count > 0)
        {
            Console.WriteLine("ОШИБКА: " + string.Join("; ", profile.Errors));
            return 2;
        }

        File.WriteAllText(args[1], profile.Json);
        Console.WriteLine($"PBPROFILE={args[1]}");
        Console.WriteLine($"PROXYCONFIGS={profile.ProxyConfigs.Count} RULES={profile.Rules.Count}");

        foreach (var warning in profile.Warnings)
        {
            Console.WriteLine("WARN=" + warning);
        }

        return 0;
    }

    case "ks-engage":
    case "ks-release":
    {
        if (args.Length < 3)
        {
            Console.WriteLine("нужно: ks-engage <id> <полный путь к exe>");
            return 1;
        }

        var id = args[1];
        var exePath = args[2];
        var app = new AppRoute
        {
            Id = id,
            DisplayName = System.IO.Path.GetFileName(exePath),
            ProcessName = System.IO.Path.GetFileName(exePath),
            ExecutablePath = exePath,
            Action = RouteAction.Proxy,
            TargetKind = RouteTargetKind.LocalProxy,
            IsEnabled = true
        };

        using var ksLog = new Honest.AppRouter.Infrastructure.Logging.LogService { WriteToDisk = false };
        var killSwitch = new Honest.AppRouter.Security.KillSwitchService(ksLog);
        var state = killSwitch.Probe();
        Console.WriteLine($"PROBE={state}");

        if (state != Honest.AppRouter.Security.KillSwitchState.Ready && state != Honest.AppRouter.Security.KillSwitchState.Active)
        {
            Console.WriteLine($"НЕДОСТУПНО: {killSwitch.LastMessage}");
            return 3;
        }

        if (args[0] == "ks-engage")
        {
            var ok = await killSwitch.EngageAsync(new[] { app });
            Console.WriteLine($"ENGAGED={ok} STATE={killSwitch.State}");
            Console.WriteLine($"MESSAGE={killSwitch.LastMessage}");
            return ok ? 0 : 4;
        }

        await killSwitch.DisableAsync(new[] { app });
        Console.WriteLine($"RELEASED STATE={killSwitch.State}");
        Console.WriteLine($"MESSAGE={killSwitch.LastMessage}");
        return 0;
    }
    default:
        Console.WriteLine($"неизвестная команда: {args[0]}");
        return 1;
}

static void ListProfiles(AppDatabase database)
{
    Console.WriteLine($"PROFILES={database.Profiles.Count} PROXIES={database.Proxies.Count}");

    foreach (var profile in database.Profiles)
    {
        var socks = database.Proxies.FirstOrDefault(p => p.ProfileId == profile.Id && p.Kind == LocalProxyKind.Socks5);
        var http = database.Proxies.FirstOrDefault(p => p.ProfileId == profile.Id && p.Kind == LocalProxyKind.Http);
        var uuid = profile.Uuid.Length > 6 ? profile.Uuid[..4] + "***" + profile.Uuid[^2..] : "***";

        Console.WriteLine(
            $"{profile.Id} | {profile.DisplayName} | {profile.TransportLabel}/{profile.SecurityLabel} | " +
            $"{profile.Address}:{profile.Port} | uuid={uuid} | socks={socks?.Port} http={http?.Port} | " +
            $"status={profile.LastStatus} https={profile.HttpsLatencyMs:0} tcp={profile.TcpLatencyMs}");
    }
}
