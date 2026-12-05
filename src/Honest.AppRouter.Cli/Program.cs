using Honest.AppRouter.Core;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Multicore;
using System.Text;
using System.Reflection;
using System.Text.Json;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Parsing;

namespace Honest.AppRouter.Cli;

/// <summary>Выбор фактического backend: не полагается на наличие root само по себе.</summary>
public static class BackendSelector
{
    /// <summary>Приложения с подтверждённой поддержкой прокси-переменных.</summary>
    private static readonly HashSet<string> ProxyAware = new(StringComparer.OrdinalIgnoreCase)
    {
        "curl", "wget", "git", "npm", "npx", "codex", "apt", "apt-get", "aptitude"
    };

    public static (string Mode, string Reason) Select(string executable, bool rootAvailable)
    {
        var name = Path.GetFileNameWithoutExtension(executable).ToLowerInvariant();

        if (ProxyAware.Contains(name))
        {
            return ("env", $"{name}: поддерживает прокси-переменные");
        }

        if (rootAvailable)
        {
            return ("namespace", $"{name}: прокси не гарантирован → прозрачный TUN backend");
        }

        return ("env", $"{name}: прозрачный backend недоступен (нет root) — маршрут не гарантирован");
    }
}
public static class Program
{
    public static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.0-unknown";

    /// <summary>Debian-версия того же источника: 0.3.0-alpha.dev → 0.3.0~alpha.dev</summary>
    public static string DebianVersion => Version.Replace('-', '~');

    private static readonly AppLog Log = new();

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        if (args.Length == 0)
        {
            return await Tui.RunAsync().ConfigureAwait(false);
        }

        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        try
        {
            return command switch
            {
                "--help" or "-h" or "help" => Help(),
                "--version" or "-v" or "version" => PrintVersion(),
                "tui" => await Tui.RunAsync().ConfigureAwait(false),
                "status" => Status(rest),
                "start" => await StartAsync(rest).ConfigureAwait(false),
                "stop" => await StopAsync(rest).ConfigureAwait(false),
                "restart" => await RestartAsync(rest).ConfigureAwait(false),
                "daemon" => await DaemonAsync(rest).ConfigureAwait(false),
                "profiles" or "profile" => await ProfilesAsync(rest).ConfigureAwait(false),
        "subs" or "sub" => await SubsAsync(rest).ConfigureAwait(false),
                "engines" => await EnginesAsync(rest).ConfigureAwait(false),
                "awg" => await AwgAsync(rest).ConfigureAwait(false),
        "module" or "modules" => Modules(rest),
                "proxies" or "proxy" => Proxies(rest),
                "rules" or "rule" => Rules(rest),
                "run" => await RunAsync(rest).ConfigureAwait(false),
                "shell" => await ShellAsync(rest).ConfigureAwait(false),
                "codex" => await CodexAsync(rest).ConfigureAwait(false),
                "sessions" => Sessions(rest),
                "__relay" => await InternalAsync("__relay", rest).ConfigureAwait(false),
                "__forward" => await InternalAsync("__forward", rest).ConfigureAwait(false),
                "__dns" => await InternalAsync("__dns", rest).ConfigureAwait(false),
                "apt" => await AptAsync(rest).ConfigureAwait(false),
                "services" or "service" => Services(rest),
                "logs" => Logs(rest),
                "doctor" => await DoctorAsync(rest).ConfigureAwait(false),
                "test" => await TestAsync(rest).ConfigureAwait(false),
                "backup" => Backup(rest),
                "restore" => Restore(rest),
                "emergency-stop" => await EmergencyStopAsync(rest).ConfigureAwait(false),
                _ => Unknown(command)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Ошибка: {ex.Message}");
            return 1;
        }
    }

    // ---------- окружение ----------

    private static StateStore Store() => new(Log);

    private static XrayEngine Engine() => new(Log, Store());

    private static int Help()
    {
        var text = """
        HONEST AppRouter · Linux Edition

        ИСПОЛЬЗОВАНИЕ
          har                        интерактивный TUI
          har status [--json]        состояние демона, Xray, профилей
          har start | stop | restart запуск/остановка всех VPN-прокси
          har doctor [--json]        диагностика окружения и компонентов

        ПРОФИЛИ
          har profiles list [--json]
          har profiles import -      импорт VLESS-ссылок из stdin (без history)
          har profiles add --uri <vless://...> --name <имя>
          har profiles test [имя | --all]
          har profiles remove <имя>

        ПРОКСИ
          har proxies list [--json]  порты SOCKS5/HTTP по профилям
          har proxies urls <имя>     готовые ссылки socks5:// и http://

        ПРАВИЛА
          har rules list [--json]
          har rule add <процесс> --via <профиль> | --direct | --block
          har rule remove <процесс>
          har rule enable|disable <процесс>

        ЗАПУСК ЧЕРЕЗ VPN
          har run --via <профиль> -- <команда...>
          har run --via direct -- <команда...>
          har run --via <профиль> --dry-run -- <команда...>

        APT
          har apt status
          sudo har apt set --via <профиль>
          sudo har apt clear
          sudo har apt test

        ПРОЧЕЕ
          har services list
          har logs [--follow] [--lines N]
          har backup | har restore [файл]
          sudo har emergency-stop

        Коды возврата: 0 — успех, 1 — ошибка, 2 — неверные аргументы, 3 — нет демона/прав.
        """;

        Console.WriteLine(text);
        return 0;
    }

    /// <summary>
    /// Свежесть последней проверки: live (≤2 мин), cached (≤60 мин), stale (>60 мин), unknown (нет данных).
    /// Никогда не выдаёт закэшированный результат за текущий.
    /// </summary>
    private static (string State, string When) Freshness(LinuxProfile profile)
    {
        var checkedUtc = profile.LastCheckUtc;

        if (checkedUtc == null || profile.Health == null)
        {
            return ("unknown", "—");
        }

        var age = DateTime.UtcNow - checkedUtc.Value;

        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        var when = age.TotalMinutes < 1
            ? "только что"
            : age.TotalHours < 1
                ? $"{(int)age.TotalMinutes} мин"
                : age.TotalDays < 1
                    ? $"{(int)age.TotalHours} ч"
                    : $"{(int)age.TotalDays} дн";

        var state = age.TotalMinutes <= 2
            ? "live"
            : age.TotalMinutes <= 60
                ? "cached"
                : "stale";

        return (state, when);
    }

    /// <summary>Пометка недоступности AWG-профиля, когда модуль не установлен.</summary>
    private static string? AwgAvailabilityNote(LinuxProfile profile)
    {
        if (!profile.IsAwg)
        {
            return null;
        }

        return AwgEngineHost.ModuleInstalled()
            ? null
            : "модуль AWG не установлен";
    }

    private static int PrintVersion()
    {
        Console.WriteLine($"har {Version} (HONEST AppRouter Linux Edition)");
        Console.WriteLine($"deb: {DebianVersion} · сборка: {typeof(Program).Assembly.GetName().Version}");
        Console.WriteLine($"xray: {XrayEngine.GetVersion() ?? "не найден"}");
        Console.WriteLine($"состояние: {(LinuxPaths.IsElevated ? LinuxPaths.StateFile : LinuxPaths.LocalStateFile)}");
        return 0;
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static string? ValueOf(string[] args, string key)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    // ---------- команды ----------

    private static int Status(string[] args)
    {
        var state = Store().Load();
        var engine = new XrayEngine(Log, Store());

        // Состояние Xray берём из демона, если он владеет процессом.
        var viaDaemon = ControlClient.IsAvailable ? ControlClient.Send(new ControlRequest { Method = "status" }) : null;

        var payload = new
        {
            version = Version,
            host = Environment.MachineName,
            user = Environment.UserName,
            elevated = LinuxPaths.IsElevated,
            daemon = ControlClient.IsAvailable,
            daemonState = viaDaemon?.Json,
            xrayRunning = engine.IsRunning || XrayEngine.IsListening(state.Profiles.FirstOrDefault(p => p.Enabled)?.SocksPort ?? 0),
            xrayBinary = XrayEngine.ResolveXrayBinary(),
            xrayVersion = XrayEngine.GetVersion(),
            profiles = state.Profiles.Count,
            enabledProfiles = state.Profiles.Count(p => p.Enabled),
            verifiedProfiles = state.Profiles.Count(p => p.Health?.Verified == true),
            rules = state.Rules.Count,
            aptProxy = state.Apt.ViaProfileId,
            sockets = state.Profiles.Where(p => XrayEngine.IsListening(p.SocksPort)).Select(p => p.SocksPort).ToArray()
        };

        if (HasFlag(args, "--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        Console.WriteLine($"{Ansi.Primary}HONEST AppRouter Linux{Ansi.Reset} {Version}");
        Console.WriteLine($"  хост:      {payload.host} ({payload.user}{(payload.elevated ? ", root" : string.Empty)})");
        Console.WriteLine($"  демон:     {(payload.daemon ? Ansi.Green + "работает" + Ansi.Reset : Ansi.Muted + "не запущен" + Ansi.Reset)}");
        Console.WriteLine($"  xray:      {(XrayEngine.IsListening(state.Profiles.FirstOrDefault()?.SocksPort ?? 0) ? Ansi.Green + "запущен" + Ansi.Reset : Ansi.Muted + "остановлен" + Ansi.Reset)} ({payload.xrayVersion ?? "не найден"})");
        Console.WriteLine($"  профили:   {payload.profiles} (включено {payload.enabledProfiles}, подтверждено {payload.verifiedProfiles})");
        Console.WriteLine($"  правила:   {payload.rules}");
        Console.WriteLine($"  APT:       {payload.aptProxy ?? "напрямую"}");

        if (state.Profiles.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"  {"профиль",-30} {"SOCKS5",-7} {"HTTP",-7} {"состояние",-20} {"проверка",-10} HTTPS");
            foreach (var profile in state.Profiles)
            {
                var health = profile.Health;
                Console.WriteLine($"  {Fit(profile.DisplayName, 32)} {profile.SocksPort,-9} {profile.HttpPort,-9} {Fit(health?.Verdict ?? "не проверен", 26)} {health?.LatencyText ?? "—"}");
            }
        }

        return 0;
    }

    private static string Fit(string value, int width) =>
        value.Length <= width ? value.PadRight(width) : value[..(width - 1)] + "…";

    private static async Task<int> StartAsync(string[] args)
    {
        var state = Store().Load();

        if (!state.Profiles.Any(p => p.Enabled))
        {
            Console.Error.WriteLine("Нет включённых профилей. Импортируйте VLESS: har profiles import -");
            return 1;
        }

        if (ControlClient.IsAvailable)
        {
            var response = ControlClient.Send(new ControlRequest { Method = "start" });
            Console.WriteLine(response?.Message ?? "демон не ответил");
            return response?.Ok == true ? 0 : 1;
        }

        // Демон не запущен: поднимаем Xray в текущем процессе (живёт, пока живёт команда).
        var engine = Engine();
        var result = await engine.StartAsync(state).ConfigureAwait(false);
        Console.WriteLine(result.Message);

        if (!result.Ok)
        {
            return 1;
        }

        Console.WriteLine("Xray работает в этом процессе. Для фоновой работы: sudo systemctl start honest-approuter");
        Console.WriteLine("Нажмите Ctrl+C для остановки.");

        var stopped = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stopped.TrySetResult();
        };

        await stopped.Task.ConfigureAwait(false);
        await engine.StopAsync().ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> StopAsync(string[] args)
    {
        if (ControlClient.IsAvailable)
        {
            var response = ControlClient.Send(new ControlRequest { Method = "stop" });
            Console.WriteLine(response?.Message ?? "демон не ответил");
            return response?.Ok == true ? 0 : 1;
        }

        await Task.CompletedTask;
        Console.WriteLine("Демон не запущен. Если Xray работает как systemd-служба: sudo systemctl stop honest-approuter");
        return 0;
    }

    private static async Task<int> RestartAsync(string[] args)
    {
        await StopAsync(args).ConfigureAwait(false);
        await Task.Delay(300).ConfigureAwait(false);
        return await StartAsync(args).ConfigureAwait(false);
    }

    private static async Task<int> DaemonAsync(string[] args)
    {
        if (!LinuxPaths.IsElevated)
        {
            Console.Error.WriteLine("Демон требует root: sudo har daemon (или systemctl start honest-approuter)");
            return 3;
        }

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) => cancellation.Cancel();

        var store = Store();
        var engine = new XrayEngine(Log, store);
        var apt = new AptAdapter(Log);
        var daemon = new Daemon(Log, store, engine, apt);

        await daemon.RunAsync(cancellation.Token).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> ProfilesAsync(string[] args)
    {
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var store = Store();
        var state = store.Load();

        switch (action)
        {
            case "list":
            {
                if (HasFlag(args, "--json"))
                {
                    Console.WriteLine(JsonSerializer.Serialize(state.Profiles, new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }

                if (state.Profiles.Count == 0)
                {
                    Console.WriteLine("Профилей нет. Импорт: har profiles import -");
                    return 0;
                }

                var protocolFilter = ValueOf(args, "--protocol");
                var filtered = protocolFilter == null
                    ? state.Profiles.ToList()
                    : state.Profiles.Where(p => string.Equals(p.Family, protocolFilter, StringComparison.OrdinalIgnoreCase)).ToList();

                Console.WriteLine($"{"имя",-32} {"протокол",-20} {"socks",-6} {"http",-6} {"состояние",-18} выход");
                foreach (var profile in filtered)
                {
                    var (fresh, when) = Freshness(profile);
                var availability = AwgAvailabilityNote(profile);
                var verdict = availability ?? profile.Health?.Verdict ?? "не проверен";
                Console.WriteLine($"{Fit(profile.DisplayName, 30)} {profile.SocksPort,-7} {profile.HttpPort,-7} {Fit(verdict, 20)} {Fit(fresh, 10)} {profile.Health?.ExitText ?? "—"}");
                }

                return 0;
            }

            case "import-awg":
            {
                string awgText;

                if (args.Length > 1 && args[1] != "-")
                {
                    awgText = File.ReadAllText(args[1]);
                }
                else
                {
                    Console.Error.WriteLine("Вставьте конфигурацию AmneziaWG (.conf), затем Ctrl+D:");
                    awgText = Console.In.ReadToEnd();
                }

                return ImportAwgProfiles(state, store, awgText);
            }

            case "import":
            {
                string text;

                if (args.Length > 1 && args[1] != "-")
                {
                    text = File.ReadAllText(args[1]);
                }
                else
                {
                    Console.Error.WriteLine("Вставьте VLESS-ссылки (по одной в строке), затем Ctrl+D:");
                    text = Console.In.ReadToEnd();
                }

                return ImportProfiles(state, store, text);
            }

            case "add":
            {
                var uri = ValueOf(args, "--uri");

                if (string.IsNullOrWhiteSpace(uri))
                {
                    Console.Error.WriteLine("нужно --uri \"vless://...\"");
                    return 2;
                }

                var name = ValueOf(args, "--name");
                return ImportProfiles(state, store, uri + (name == null ? string.Empty : "#" + Uri.EscapeDataString(name)));
            }

            case "test":
            {
                var target = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : null;
                var all = HasFlag(args, "--all") || target == null;
                var engine = Engine();
                var profiles = all ? state.Profiles : state.Profiles.Where(p => p.DisplayName.Contains(target!, StringComparison.OrdinalIgnoreCase)).ToList();

                if (profiles.Count == 0)
                {
                    Console.Error.WriteLine("профиль не найден");
                    return 1;
                }

                foreach (var profile in profiles)
                {
                    Console.WriteLine($"Проверка «{profile.DisplayName}»…");
                    var snapshot = await engine.ProbeAsync(profile, state.Settings).ConfigureAwait(false);
                    profile.Health = snapshot;
                    profile.LastCheckUtc = DateTime.UtcNow;

                    Console.WriteLine($"  DNS: {snapshot.DnsState} ({snapshot.DnsMs:0} мс) · TCP: {snapshot.TcpState} ({snapshot.TcpMs:0} мс) · HTTPS: {snapshot.LatencyText}");
                    Console.WriteLine($"  вердикт: {snapshot.Verdict}; выход: {snapshot.ExitText}{(string.IsNullOrEmpty(snapshot.Error) ? string.Empty : " · " + snapshot.Error)}");
                }

                store.Save(state);
                return 0;
            }

            case "remove":
            {
                if (args.Length < 2)
                {
                    return 2;
                }

                var profile = state.FindProfile(args[1]);

                if (profile == null)
                {
                    Console.Error.WriteLine("профиль не найден");
                    return 1;
                }

                state.Profiles.Remove(profile);
                state.Rules.RemoveAll(r => r.ViaProfileId == profile.Id);
                store.Save(state);
                Console.WriteLine($"Профиль «{profile.DisplayName}» удалён");
                return 0;
            }

            default:
                Console.Error.WriteLine($"неизвестное действие: {action}");
                return 2;
        }
    }

    public static int ImportProfiles(LinuxState state, StateStore store, string text)
    {
        var results = VlessUriParser.ParseMany(text);
        var added = 0;
        var failed = 0;

        foreach (var result in results)
        {
            if (!result.Success || result.Profile == null)
            {
                Console.Error.WriteLine($"  отклонено: {result.Summary}");
                failed++;
                continue;
            }

            if (state.Profiles.Any(p => p.Id == result.Profile.Id))
            {
                Console.WriteLine($"  уже есть: {result.Profile.Name}");
                continue;
            }

            var socks = PortAllocator.FindFree(10801 + state.Profiles.Count * 2);
            var http = PortAllocator.FindFree(11801 + state.Profiles.Count * 2);

            state.Profiles.Add(new LinuxProfile
            {
                Node = result.Profile,
                SocksPort = socks,
                HttpPort = http,
                Enabled = true
            });

            added++;
            Console.WriteLine($"  добавлен: {result.Profile.DisplayName} · {result.Profile.ProtocolLabel} · socks {socks} · http {http}");
        }

        store.Save(state);
        Console.WriteLine($"Итого: добавлено {added}, отклонено {failed}.");
        return added > 0 ? 0 : 1;
    }

    private static int Proxies(string[] args)
    {
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var state = Store().Load();

        switch (action)
        {
            case "list":
            {
                if (HasFlag(args, "--json"))
                {
                    var payload = state.Profiles.Select(p => new
                    {
                        name = p.DisplayName,
                        id = p.Id,
                        socks = p.SocksPort,
                        http = p.HttpPort,
                        listening = XrayEngine.IsListening(p.SocksPort),
                        enabled = p.Enabled
                    });

                    Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }

                Console.WriteLine($"{"профиль",-34} {"socks5",-20} {"http",-20} слушает");
                foreach (var profile in state.Profiles)
                {
                    Console.WriteLine($"{Fit(profile.DisplayName, 34)} {"socks5://" + profile.SocksEndpoint,-20} {"http://" + profile.HttpEndpoint,-20} {(XrayEngine.IsListening(profile.SocksPort) ? "да" : "нет")}");
                }

                return 0;
            }

            case "urls":
            {
                var profile = state.FindProfile(args.Length > 1 ? args[1] : string.Empty);

                if (profile == null)
                {
                    Console.Error.WriteLine("профиль не найден");
                    return 1;
                }

                Console.WriteLine($"socks5://{profile.SocksEndpoint}");
                Console.WriteLine($"http://{profile.HttpEndpoint}");
                return 0;
            }

            default:
                Console.Error.WriteLine($"неизвестное действие: {action}");
                return 2;
        }
    }

    private static int Rules(string[] args)
    {
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var store = Store();
        var state = store.Load();

        switch (action)
        {
            case "list":
            {
                if (HasFlag(args, "--json"))
                {
                    Console.WriteLine(JsonSerializer.Serialize(state.Rules, new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }

                if (state.Rules.Count == 0)
                {
                    Console.WriteLine("Правил нет.");
                    return 0;
                }

                Console.WriteLine($"{"процесс",-24} {"маршрут",-28} включено");
                foreach (var rule in state.Rules)
                {
                    var target = rule.Mode switch
                    {
                        RouteMode.Direct => "DIRECT",
                        RouteMode.Block => "BLOCK",
                        _ => state.FindProfile(rule.ViaProfileId ?? string.Empty)?.DisplayName ?? rule.ViaProfileId ?? "—"
                    };

                    Console.WriteLine($"{Fit(rule.Pattern, 24)} {Fit(target, 28)} {(rule.Enabled ? "да" : "нет")}");
                }

                return 0;
            }

            case "add":
            case "set":
            {
                var pattern = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : ValueOf(args, "--app");

                if (string.IsNullOrWhiteSpace(pattern))
                {
                    Console.Error.WriteLine("укажите имя процесса или службы");
                    return 2;
                }

                var existing = state.Rules.FirstOrDefault(r => r.Pattern.Equals(pattern, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    existing = new LinuxRule { Pattern = pattern };
                    state.Rules.Add(existing);
                }

                if (HasFlag(args, "--direct"))
                {
                    existing.Mode = RouteMode.Direct;
                    existing.ViaProfileId = null;
                }
                else if (HasFlag(args, "--block"))
                {
                    existing.Mode = RouteMode.Block;
                    existing.ViaProfileId = null;
                }
                else
                {
                    var via = ValueOf(args, "--via");
                    var profile = state.FindProfile(via ?? string.Empty);

                    if (profile == null)
                    {
                        Console.Error.WriteLine($"профиль «{via}» не найден");
                        return 1;
                    }

                    existing.Mode = RouteMode.Proxy;
                    existing.ViaProfileId = profile.Id;
                }

                var service = ValueOf(args, "--service");

                if (service != null)
                {
                    existing.ServiceUnit = service;
                }

                store.Save(state);
                Console.WriteLine($"Правило для «{pattern}» сохранено: {existing.TargetText}");
                return 0;
            }

            case "remove":
            {
                var pattern = args.Length > 1 ? args[1] : null;

                if (pattern == null)
                {
                    return 2;
                }

                var removed = state.Rules.RemoveAll(r => r.Pattern.Equals(pattern, StringComparison.OrdinalIgnoreCase));
                store.Save(state);
                Console.WriteLine(removed > 0 ? "правило удалено" : "правило не найдено");
                return removed > 0 ? 0 : 1;
            }

            case "enable":
            case "disable":
            {
                var pattern = args.Length > 1 ? args[1] : null;
                var rule = state.Rules.FirstOrDefault(r => r.Pattern.Equals(pattern, StringComparison.OrdinalIgnoreCase));

                if (rule == null)
                {
                    Console.Error.WriteLine("правило не найдено");
                    return 1;
                }

                rule.Enabled = action == "enable";
                store.Save(state);
                Console.WriteLine($"правило «{rule.Pattern}» {(rule.Enabled ? "включено" : "выключено")}");
                return 0;
            }

            default:
                Console.Error.WriteLine($"неизвестное действие: {action}");
                return 2;
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        var separator = Array.IndexOf(args, "--");
        IReadOnlyList<string> command = separator >= 0 ? args.Skip(separator + 1).ToList() : Array.Empty<string>();

        if (command.Count == 0)
        {
            Console.Error.WriteLine("использование: har run --via <профиль> -- <команда...>");
            return 2;
        }

        var via = ValueOf(args, "--via") ?? "auto";
        var state = Store().Load();
        var dryRun = HasFlag(args, "--dry-run");
        var runner = new CommandRunner(Log);

        LinuxProfile? profile;

        if (via.Equals("direct", StringComparison.OrdinalIgnoreCase) || via.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            profile = null;
        }
        else if (via.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var processName = Path.GetFileNameWithoutExtension(command[0]);
            var rule = state.Rules
                .Where(r => r.Enabled)
                .FirstOrDefault(r => r.Pattern.Equals(processName, StringComparison.OrdinalIgnoreCase));

            if (rule == null || rule.Mode == RouteMode.Direct)
            {
                profile = null;
            }
            else if (rule.Mode == RouteMode.Block)
            {
                Console.Error.WriteLine($"har run: «{command[0]}» заблокирован правилом");
                return 3;
            }
            else
            {
                profile = state.FindProfile(rule.ViaProfileId ?? string.Empty);
            }
        }
        else
        {
            profile = state.FindProfile(via);

            if (profile == null)
            {
                Console.Error.WriteLine($"профиль «{via}» не найден. Доступно: {string.Join(", ", state.Profiles.Select(p => p.DisplayName))}");
                return 2;
            }
        }

        // Выбор backend: env (переменные прокси) или namespace (прозрачная изоляция).
        var mode = (ValueOf(args, "--mode") ?? "namespace").ToLowerInvariant();

        if (mode == "auto")
        {
            // Совместимость со старым синтаксисом: эвристика только для явного --mode auto.
            // Автоматическая подмена namespace на env запрещена.
            var selection = BackendSelector.Select(command[0], LinuxPaths.IsElevated);

            if (selection.Mode != "namespace")
            {
                Console.Error.WriteLine($"[har] backend auto: {selection.Mode} не подставляется автоматически.");
                Console.Error.WriteLine("      Укажите явно: --mode env (упрощённый, без гарантий) " +
                                        "или --mode namespace (требует root).");
                return 2;
            }

            Console.Error.WriteLine($"[har] backend auto -> namespace ({selection.Reason})");
            mode = "namespace";
        }

        if (mode is not ("env" or "namespace"))
        {
            Console.Error.WriteLine($"неизвестный backend: {mode} (доступны namespace, env)");
            return 2;
        }

        if (mode == "env")
        {
            Console.Error.WriteLine("[har] ВНИМАНИЕ: env выставляет только переменные прокси и НЕ гарантирует " +
                                    "перехват трафика всех приложений. Полный перехват: --mode namespace.");
        }

        if (mode is not ("env" or "namespace"))
        {
            Console.Error.WriteLine($"неизвестный backend: {mode} (доступны env, namespace, auto)");
            return 2;
        }

        if (profile != null && !XrayEngine.IsListening(profile.SocksPort))
        {
            Console.Error.WriteLine($"Локальный прокси профиля не запущен (порт {profile.SocksPort}). Запустите: sudo systemctl start honest-approuter");
            return 3;
        }

        if (mode == "namespace")
        {
            if (dryRun)
            {
                Console.WriteLine($"# backend: namespace, профиль: {profile?.DisplayName ?? "DIRECT"}, ns: veth-only");
                Console.WriteLine($"ip netns exec <har-XXXX> setpriv --reuid=... -- {string.Join(' ', command)}");
                return 0;
            }

            if (profile == null)
            {
                Console.Error.WriteLine("namespace backend требует профиль: --via <имя> (DIRECT в namespace не поддерживается)");
                return 2;
            }

            if (!LinuxPaths.IsElevated)
            {
                Console.Error.WriteLine("namespace backend требует root: sudo har run --via <профиль> --mode namespace -- <команда>");
                return 3;
            }

            var registry = new SessionRegistry(Log);
            var backend = new NamespaceBackend(Log);

            return await backend.RunAsync(command, profile.SocksPort, profile.DisplayName, registry)
                .ConfigureAwait(false);
        }

        return await runner.RunAsync(profile, command, includeSocks: true, dryRun: dryRun).ConfigureAwait(false);
    }

    /// <summary>Полноценная интерактивная оболочка внутри выбранного VPN-маршрута.</summary>
    /// <summary>
    /// Подписки: add | list | refresh | remove | rollback.
    /// URL хранится только в secrets (0700/0600) и не попадает в state.json и журналы.
    /// </summary>
    /// <summary>
    /// Модули протоколов: что встроено, что опционально, установлено ли, включено ли.
    /// </summary>
    private static int Modules(string[] args)
    {
        var awgModule = AwgEngineHost.ModuleInstalled();
        var awgEngine = AwgEngineHost.EngineAvailable();
        var awgService = AwgEngineHost.ServiceState();
        var awgEnabled = awgService != null && AwgEngineHost.ServiceEnabled();
        var manifest = ModuleManifest();

        var modules = new[]
        {
            new
            {
                key = "vless",
                name = "VLESS (Xray-core)",
                builtin = true,
                installed = XrayEngine.XrayAvailable,
                enabled = true,
                active = XrayEngine.IsListening(1) || XrayEngine.XrayAvailable,
                version = XrayEngine.GetVersion() ?? "не найден",
                package = "honest-approuter",
                note = "встроен в базовый пакет"
            },
            new
            {
                key = "awg",
                name = "AmneziaWG (mihomo)",
                builtin = false,
                installed = awgModule,
                enabled = awgEnabled,
                active = awgService == "active",
                version = manifest.TryGetValue("engineVersion", out var ev) ? ev : (awgEngine ? "mihomo" : "не установлен"),
                package = "honest-approuter-awg-engine",
                note = awgModule
                    ? (awgEnabled ? "включён" : "установлен, но выключен — включение: sudo har awg enable")
                    : "опциональный модуль не установлен"
            }
        };

        if (HasFlag(args, "--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new { app = Version, debian = DebianVersion, modules },
                new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        Console.WriteLine($"{Ansi.Primary}Модули протоколов{Ansi.Reset} · har {Version}");
        Console.WriteLine();
        Console.WriteLine($"  {"модуль",-22} {"установлен",-12} {"включён",-9} {"активен",-9} версия");

        foreach (var m in modules)
        {
            Console.WriteLine($"  {Fit(m.name, 22)} {Fit(m.installed ? "да" : "нет", 12)} {Fit(m.enabled ? "да" : "нет", 9)} {Fit(m.active ? "да" : "нет", 9)} {m.version}");
        }

        Console.WriteLine();

        foreach (var m in modules)
        {
            Console.WriteLine($"  {m.name}: {m.note}");
        }

        if (manifest.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("  манифест модуля AWG:");

            foreach (var pair in manifest)
            {
                Console.WriteLine($"    {pair.Key}: {pair.Value}");
            }
        }

        return 0;
    }

    /// <summary>Чтение манифеста модуля AWG (без секретов).</summary>
    private static Dictionary<string, string> ModuleManifest()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (!File.Exists(AwgEngineHost.ModuleManifestPath))
            {
                return result;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(AwgEngineHost.ModuleManifestPath));

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    result[property.Name] = property.Value.ToString();
                }
            }
        }
        catch
        {
            // Повреждённый манифест не должен ломать вывод.
        }

        return result;
    }

    private static async Task<int> SubsAsync(string[] args)
    {
        var verb = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal)
            ? args[0].ToLowerInvariant()
            : "list";

        var store = Store();
        var state = store.Load();
        var secrets = new SubscriptionSecretStore(Log);
        secrets.Initialize();
        var service = new SubscriptionService(Log, store, secrets);

        switch (verb)
        {
            case "add":
            {
                var url = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));

                if (string.IsNullOrWhiteSpace(url))
                {
                    Console.Error.WriteLine("использование: har sub add <url> [--name Имя] [--no-fetch]");
                    return 2;
                }

                var entry = service.Add(state, url!, ValueOf(args, "--name"), !HasFlag(args, "--no-fetch"), out var message);

                if (entry == null)
                {
                    Console.Error.WriteLine(message);
                    return 1;
                }

                Console.WriteLine(message);
                return 0;
            }

            case "list":
            {
                if (HasFlag(args, "--json"))
                {
                    var payload = state.Subscriptions.Select(s => new
                    {
                        s.Id,
                        s.Name,
                        url = "***",
                        s.IsEnabled,
                        s.NodeCount,
                        s.AutoUpdateMinutes,
                        lastUpdateUtc = s.LastUpdateUtc,
                        lastError = s.LastError
                    });

                    Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }

                if (state.Subscriptions.Count == 0)
                {
                    Console.WriteLine("Подписок нет. Добавить: har sub add <url>");
                    return 0;
                }

                Console.WriteLine($"{"id",-10} {"имя",-24} {"узлов",6} {"обновлено",-16} статус");
                Console.WriteLine(new string('-', 78));

                foreach (var s in state.Subscriptions)
                {
                    var updated = s.LastUpdateUtc?.ToString("dd.MM.yyyy HH:mm") ?? "никогда";
                    var status = string.IsNullOrWhiteSpace(s.LastError) ? "ok" : "ошибка: " + s.LastError;
                    Console.WriteLine($"{s.Id,-10} {Fit(s.Name, 24)} {s.NodeCount,6} {updated,-16} {status}");
                }

                Console.WriteLine();
                Console.WriteLine($"URL хранятся отдельно: {secrets.FilePath}");
                return 0;
            }

            case "refresh":
            {
                var target = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
                var all = HasFlag(args, "--all") || string.IsNullOrWhiteSpace(target);
                var ok = await service.RefreshAsync(state, target, all, CancellationToken.None).ConfigureAwait(false);

                foreach (var s in state.Subscriptions)
                {
                    var text = string.IsNullOrWhiteSpace(s.LastError) ? "ok" : s.LastError;
                    Console.WriteLine($"  {Fit(s.Name, 26)} узлов {s.NodeCount,3}  {text}");
                }

                Console.WriteLine($"обновлено подписок: {ok}");
                return ok > 0 ? 0 : 1;
            }

            case "remove":
            {
                var target = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));

                if (string.IsNullOrWhiteSpace(target))
                {
                    Console.Error.WriteLine("использование: har sub remove <id|имя>");
                    return 2;
                }

                if (!service.Remove(state, target!, out var message))
                {
                    Console.Error.WriteLine(message);
                    return 1;
                }

                Console.WriteLine(message);
                return 0;
            }

            case "rollback":
            {
                var target = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));

                if (string.IsNullOrWhiteSpace(target))
                {
                    Console.Error.WriteLine("использование: har sub rollback <id|имя>");
                    return 2;
                }

                if (!service.Rollback(state, target!, out var message))
                {
                    Console.Error.WriteLine(message);
                    return 1;
                }

                Console.WriteLine(message);
                return 0;
            }

            default:
                Console.Error.WriteLine("использование: har sub add|list|refresh|remove|rollback");
                return 2;
        }
    }
    private static async Task<int> ShellAsync(string[] args)
    {
        var via = ValueOf(args, "--via");
        var mode = (ValueOf(args, "--mode") ?? "namespace").ToLowerInvariant();
        var shell = ValueOf(args, "--shell") ?? (File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh");

        if (string.IsNullOrWhiteSpace(via))
        {
            Console.Error.WriteLine("использование: har shell --via <профиль> [--mode namespace]");
            return 2;
        }

        var runArgs = new List<string> { "--via", via, "--mode", (mode == "auto" && LinuxPaths.IsElevated ? "namespace" : mode), "--", shell };

        return await RunAsync(runArgs.ToArray()).ConfigureAwait(false);
    }

    /// <summary>Активные сессии namespace-backend.</summary>
    private static int Sessions(string[] args)
    {
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var registry = new SessionRegistry(Log);

        switch (action)
        {
            case "list":
            {
                var sessions = registry.List();

                if (HasFlag(args, "--json"))
                {
                    Console.WriteLine(JsonSerializer.Serialize(sessions, new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }

                if (sessions.Count == 0)
                {
                    Console.WriteLine("Активных сессий нет.");
                    return 0;
                }

                Console.WriteLine($"{"id",-8} {"backend",-10} {"профиль",-22} {"namespace",-10} {"pid",-7} команда");
                foreach (var session in sessions)
                {
                    Console.WriteLine($"{session.Id,-8} {session.Backend,-10} {Fit(session.Profile, 22)} {session.Netns,-10} {session.Pid,-7} {string.Join(' ', session.Command)}");
                }

                return 0;
            }

            case "stop":
            {
                if (args.Length < 2)
                {
                    return 2;
                }

                var ok = registry.Stop(args[1]);
                Console.WriteLine(ok ? $"сессия {args[1]} остановлена" : "сессия не найдена (или не принадлежит приложению)");
                return ok ? 0 : 1;
            }

            case "cleanup":
            {
                var count = registry.Cleanup();
                Console.WriteLine($"очищено записей: {count}");
                return 0;
            }

            default:
                Console.Error.WriteLine($"неизвестное действие: {action}");
                return 2;
        }
    }

    /// <summary>Внутренние сетевые службы namespace-backend (не для пользователя).</summary>
    private static async Task<int> InternalAsync(string command, string[] args)
    {
        // Не используем using: обработчик ProcessExit может вызвать Cancel уже после Dispose,
        // что раньше приводило к Unhandled ObjectDisposedException и аварийному завершению helper'а.
        var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            TryCancel(cancellation);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryCancel(cancellation);

        var listen = ValueOf(args, "--listen") ?? string.Empty;

        switch (command)
        {
            case "__relay":
                await NetHelpers.RelayAsync(listen, ValueOf(args, "--upstream") ?? string.Empty, cancellation.Token).ConfigureAwait(false);
                break;

            case "__forward":
                await NetHelpers.ForwardAsync(listen, ValueOf(args, "--target") ?? string.Empty, cancellation.Token).ConfigureAwait(false);
                break;

            case "__dns":
                await NetHelpers.DnsAsync(
                    listen,
                    ValueOf(args, "--relay") ?? string.Empty,
                    ValueOf(args, "--resolver") ?? "1.1.1.1:53",
                    cancellation.Token).ConfigureAwait(false);
                break;
        }

        return 0;
    }

    private static void TryCancel(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch
        {
            // CTS уже освобождён — выходим штатно
        }
    }

    /// <summary>Адаптер Codex CLI: находит установленный бинарь и запускает его через ENV backend.</summary>
    private static async Task<int> CodexAsync(string[] args)
    {
        var codex = FindCodex();

        if (codex == null)
        {
            Console.Error.WriteLine("Codex CLI не найден. Установка: sudo npm install -g @openai/codex");
            return 1;
        }

        var via = ValueOf(args, "--via") ?? "auto";
        var mode = ValueOf(args, "--mode") ?? "env";
        var passThrough = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--via" or "--mode")
            {
                i++;
                continue;
            }

            // Разделитель "--" относится к нашему runner, а не к Codex.
            if (args[i] == "--")
            {
                continue;
            }

            passThrough.Add(args[i]);
        }

        var nodeDirectory = Path.GetDirectoryName(codex) ?? "/opt/node/bin";
        var path = $"{nodeDirectory}:{Environment.GetEnvironmentVariable("PATH")}";

        var command = new List<string>
        {
            "/usr/bin/env",
            $"PATH={path}",
            codex
        };

        command.AddRange(passThrough);

        var runArgs = new List<string> { "--via", via, "--mode", mode, "--" };
        runArgs.AddRange(command);

        return await RunAsync(runArgs.ToArray()).ConfigureAwait(false);
    }

    private static string? FindCodex()
    {
        var candidates = new List<string> { "/opt/node/bin/codex", "/usr/local/bin/codex", "/usr/bin/codex" };
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, "codex")));

        return candidates.FirstOrDefault(File.Exists);
    }
    /// <summary>Список VPN-движков и их состояние (Xray-core и AmneziaWG backend).</summary>
    /// <summary>Импорт нативной конфигурации AmneziaWG (.conf).</summary>
    private static int ImportAwgProfiles(LinuxState state, StateStore store, string text)
    {
        var parsed = AmneziaWgConfParser.Parse(text);

        if (!parsed.Success || parsed.Settings == null)
        {
            Console.Error.WriteLine("конфигурация отклонена:");
            foreach (var error in parsed.Errors)
            {
                Console.Error.WriteLine("  · " + error);
            }

            return 1;
        }

        var settings = parsed.Settings;
        var compatibility = AmneziaWgCompatibilityChecker.Check(settings, MihomoAwgEngine.Capabilities);

        var socks = PortAllocator.FindFree(10821 + state.Profiles.Count(p => p.IsAwg) * 2, 40);
        var http = PortAllocator.FindFree(socks + 1000, 40);

        var isFixture = settings.Server is "127.0.0.1" or "localhost" or "::1";

        var profile = new LinuxProfile
        {
            Family = "awg",
            Awg = settings,
            SocksPort = socks,
            HttpPort = http
        };

        profile.Node = new VlessProfile
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = BuildAwgName(settings),
            Address = settings.Server ?? "awg",
            Port = settings.Port,
            ServerName = settings.Server,
            Transport = TransportKind.Xhttp,
            Security = SecurityKind.None
        };

        // Секреты — только в отдельном хранилище 0600, не в state.json.
        var secrets = new AwgSecretStore(Log);
        secrets.Set(profile.Id, ExtractSecret(text, "PrivateKey"), ExtractSecret(text, "PresharedKey"));

        if (isFixture)
        {
            settings.IsTestFixture = true;
            Console.WriteLine("    ! профиль помечен как TEST_FIXTURE (endpoint 127.0.0.1) — это не рабочий VPN");
        }

        state.Profiles.Add(profile);
        store.Save(state);

        Console.WriteLine($"  добавлен: {profile.DisplayName} · AmneziaWG {AmneziaWgCompatibilityChecker.FormatVersion(settings.Version)}");
        Console.WriteLine($"    endpoint: {settings.Server}:{settings.Port}   socks 127.0.0.1:{socks}   http 127.0.0.1:{http}");
        Console.WriteLine($"    версия: {settings.Assessment?.Summary ?? "не определена"}");
        if (settings.Assessment != null)
        {
            Console.WriteLine($"    минимум совместимости: {AmneziaWgCompatibilityChecker.FormatVersion(settings.Assessment.MinimumCompatibleVersion)}");
        }
        Console.WriteLine($"    совместимость: {(compatibility.IsSupported ? "поддерживается" : "НЕ поддерживается")} ({compatibility.Reason})");

        var eligibility = AwgRunEligibilityValidator.Check(
            settings, MihomoAwgEngine.Capabilities, true, ExtractSecret(text, "PrivateKey"), ExtractSecret(text, "PresharedKey"));

        Console.WriteLine($"    допуск к запуску: {eligibility.State} — {eligibility.Reason}");

        foreach (var check in eligibility.Checks)
        {
            Console.WriteLine("      · " + check);
        }

        foreach (var warning in parsed.Warnings.Concat(compatibility.Warnings).Distinct())
        {
            Console.WriteLine("    ! " + warning);
        }

        Console.WriteLine("Итого: добавлено 1.");
        return compatibility.IsSupported ? 0 : 2;
    }

    private static string? ExtractSecret(string text, string keyName)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();

            if (!trimmed.StartsWith(keyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var index = trimmed.IndexOf('=');

            if (index > 0)
            {
                return trimmed[(index + 1)..].Trim();
            }
        }

        return null;
    }

    private static string BuildAwgName(AmneziaWgProfileSettings settings)
    {
        var server = settings.Server ?? "awg";
        var shortServer = server.Length > 18 ? server[..18] : server;
        return $"AWG {AmneziaWgCompatibilityChecker.FormatVersion(settings.Version)} · {shortServer}";
    }

    private static async Task<int> EnginesAsync(string[] args)
    {
        var state = new StateStore(Log).Load();
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var host = new AwgEngineHost(Log);
        var xray = XrayEngine.ResolveXrayBinary();
        var xrayVersion = xray != null ? XrayEngine.GetVersion() : null;
        var awgFound = host.TryLocate();
        string? awgVersion = null;

        if (awgFound)
        {
            try
            {
                awgVersion = await host.EnsureEngine().GetVersionAsync().ConfigureAwait(false);
            }
            catch
            {
                awgVersion = null;
            }
        }

        var vlessProfiles = state.Profiles.Count(p => !p.IsAwg);
        var awgProfiles = state.Profiles.Count(p => p.IsAwg);

        if (action == "list" && HasFlag(args, "--json"))
        {
            var payload = new
            {
                engines = new object[]
                {
                    new { id = "xray", name = "Xray-core", found = xray != null, version = xrayVersion,
                          protocols = new[] { "vless" }, profiles = vlessProfiles,
                          license = "MPL-2.0", admin = false },
                    new { id = "awg-mihomo", name = "AmneziaWG (mihomo)", found = awgFound, version = awgVersion,
                          protocols = new[] { "amneziawg", "wireguard" },
                          versions = new[] { "1.0", "1.5", "2.0", "3.0", "3.1" },
                          profiles = awgProfiles, license = "GPL-3.0", admin = false }
                }
            };
            Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        Console.WriteLine($"{"движок",-24} {"найден",-8} {"профилей",-10} версия");
        Console.WriteLine($"{Fit("Xray-core", 24)} {(xray != null ? "да" : "нет"),-8} {vlessProfiles,-10} {xrayVersion ?? "—"}");
        Console.WriteLine($"{Fit("AmneziaWG (mihomo)", 24)} {(awgFound ? "да" : "нет"),-8} {awgProfiles,-10} {awgVersion ?? "—"}");

        if (action is "doctor" or "status")
        {
            var pid = await host.RunningPidAsync().ConfigureAwait(false);
            Console.WriteLine();
            Console.WriteLine($"AWG-движок: {(pid.HasValue ? $"запущен (pid {pid})" : "остановлен")}");
            Console.WriteLine($"конфигурация: {host.ConfigPath}");
            Console.WriteLine($"поддерживаемые поколения: 1.0, 1.5, 2.0, 3.0, 3.1");

            foreach (var profile in state.Profiles.Where(p => p.IsAwg))
            {
                var verdict = profile.Awg == null
                    ? "нет настроек"
                    : AmneziaWgCompatibilityChecker.Check(profile.Awg, MihomoAwgEngine.Capabilities).Reason;
                Console.WriteLine($"  «{profile.DisplayName}»: {verdict}");
            }
        }

        return 0;
    }

    /// <summary>Конфигурация движка: 0640 root:honest-approuter (читает служба honest-awg).</summary>
    private static void SecureConfig(string path)
    {
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            var chgrp = new System.Diagnostics.ProcessStartInfo("/bin/chgrp", "honest-approuter \"" + path + "\"")
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = System.Diagnostics.Process.Start(chgrp);
            process?.WaitForExit(2000);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("не удалось выставить права конфигурации: " + ex.Message);
        }
    }

    /// <summary>Управление AWG-движком: конфигурация, проверка, запуск, остановка.</summary>
    private static async Task<int> AwgAsync(string[] args)
    {
        var state = new StateStore(Log).Load();
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        var host = new AwgEngineHost(Log);

        if (action is not ("enable" or "disable" or "install") && !host.TryLocate())
        {
            Console.Error.WriteLine("AWG-движок (mihomo) не найден. Ожидается " + AwgEngineHost.DefaultBinary);
            return 3;
        }

        switch (action)
        {
            case "generate":
            {
                var (yaml, count) = host.GenerateConfig(state);
                Directory.CreateDirectory(Path.GetDirectoryName(host.ConfigPath)!);
                File.WriteAllText(host.ConfigPath, yaml);
                SecureConfig(host.ConfigPath);
                Console.WriteLine($"конфигурация создана: {host.ConfigPath} (профилей: {count})");
                return 0;
            }

            case "validate":
            {
                var (yaml, count) = host.GenerateConfig(state);
                Directory.CreateDirectory(Path.GetDirectoryName(host.ConfigPath)!);
                File.WriteAllText(host.ConfigPath, yaml);
                var (ok, output) = await host.ValidateAsync().ConfigureAwait(false);
                Console.WriteLine(ok ? $"конфигурация принята движком (профилей: {count})" : "движок отклонил конфигурацию:");
                if (!ok) Console.WriteLine(output);
                return ok ? 0 : 1;
            }

            case "start":
            {
                var (yaml, count) = host.GenerateConfig(state);
                Directory.CreateDirectory(Path.GetDirectoryName(host.ConfigPath)!);
                File.WriteAllText(host.ConfigPath, yaml);
                SecureConfig(host.ConfigPath);
                var (ok, output) = await host.ValidateAsync().ConfigureAwait(false);
                if (!ok)
                {
                    Console.Error.WriteLine("конфигурация отклонена движком: " + output);
                    return 1;
                }
                await host.StartAsync().ConfigureAwait(false);
                Console.WriteLine($"AWG-движок запущен, профилей: {count}");

                foreach (var profile in state.Profiles.Where(p => p.IsAwg && p.Enabled && p.Awg != null))
                {
                    var secrets = new AwgSecretStore(Log).Get(profile.Id);
                    var gate = AwgRunEligibilityValidator.Check(profile.Awg!, MihomoAwgEngine.Capabilities, true, secrets.PrivateKey, secrets.PresharedKey);

                    if (!gate.Allowed)
                    {
                        Console.WriteLine($"  {Fit(profile.DisplayName, 28)} НЕ ЗАПУЩЕН: {gate.Reason}");
                    }
                }
                foreach (var profile in state.Profiles.Where(p => p.IsAwg && p.Enabled))
                {
                    Console.WriteLine($"  {Fit(profile.DisplayName, 28)} socks {profile.SocksEndpoint} http {profile.HttpEndpoint} " +
                                      (AwgEngineHost.IsListening(profile.SocksPort) ? "слушает" : "не слушает"));
                }
                return 0;
            }

            case "stop":
                await host.StopAsync().ConfigureAwait(false);
                Console.WriteLine("AWG-движок остановлен");
                return 0;

            case "enable":
            {
                if (!AwgEngineHost.ModuleInstalled())
                {
                    Console.Error.WriteLine("Модуль AWG не установлен. Установка: sudo apt install ./honest-approuter-awg-engine_<версия>_amd64.deb");
                    return 2;
                }

                var (enableCode, enableOut) = AwgEngineHost.ServiceControl("enable");
                var (startCode, startOut) = AwgEngineHost.ServiceControl("start");

                Console.WriteLine(enableCode == 0 ? "служба AWG включена (автозапуск)" : "enable: " + enableOut.Trim());
                Console.WriteLine(startCode == 0 ? "служба AWG запущена" : "start: " + startOut.Trim());
                Console.WriteLine("остановить и выключить: sudo har awg disable");
                return enableCode == 0 && startCode == 0 ? 0 : 1;
            }

            case "disable":
            {
                AwgEngineHost.ServiceControl("stop");
                var (disableCode, disableOut) = AwgEngineHost.ServiceControl("disable");
                Console.WriteLine(disableCode == 0 ? "служба AWG остановлена и выключена" : "disable: " + disableOut.Trim());
                return disableCode == 0 ? 0 : 1;
            }

            case "install":
            {
                if (AwgEngineHost.ModuleInstalled())
                {
                    Console.WriteLine("Модуль AWG уже установлен: " + AwgEngineHost.ModuleManifestPath);
                    return 0;
                }

                Console.WriteLine("Модуль AWG поставляется отдельным пакетом (mihomo, GPL-3.0):");
                Console.WriteLine("  sudo apt install ./honest-approuter-awg-engine_<версия>_amd64.deb");
                Console.WriteLine("После установки служба остаётся выключенной. Включение — отдельно:");
                Console.WriteLine("  sudo har awg enable");
                return 2;
            }
            case "restart":
                await host.StopAsync().ConfigureAwait(false);
                await Task.Delay(600).ConfigureAwait(false);
                return await AwgAsync(new[] { "start" }).ConfigureAwait(false);

            case "status-json":
            {
                var pid = await host.RunningPidAsync().ConfigureAwait(false);
                var payload = state.Profiles.Where(p => p.IsAwg).Select(p =>
                {
                    var secrets = new AwgSecretStore(Log).Get(p.Id);
                    var gate = p.Awg == null
                        ? AwgRunEligibility.Block(AwgProfileState.ConfigurationInvalid, "нет настроек", Array.Empty<string>())
                        : AwgRunEligibilityValidator.Check(p.Awg, MihomoAwgEngine.Capabilities, true, secrets.PrivateKey, secrets.PresharedKey);

                    return new
                    {
                        id = p.Id,
                        name = p.DisplayName,
                        version = AmneziaWgCompatibilityChecker.FormatVersion(p.Awg?.Version ?? AmneziaWgVersion.Unknown),
                        state = gate.State.ToString(),
                        allowed = gate.Allowed,
                        reason = gate.Reason,
                        socks = p.SocksPort,
                        http = p.HttpPort,
                        fixture = p.Awg?.IsTestFixture ?? false
                    };
                });

                Console.WriteLine(JsonSerializer.Serialize(new { enginePid = pid, profiles = payload },
                    new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }

            default:
            {
                var pid = await host.RunningPidAsync().ConfigureAwait(false);
                Console.WriteLine($"AWG-движок: {(pid.HasValue ? $"запущен (pid {pid})" : "остановлен")}");
                Console.WriteLine($"бинарник: {host.BinaryPath}");
                Console.WriteLine($"конфигурация: {host.ConfigPath}");
                var version = await host.EnsureEngine().GetVersionAsync().ConfigureAwait(false);
                Console.WriteLine($"версия: {version ?? "—"}");
                return 0;
            }
        }
    }

    private static async Task<int> AptAsync(string[] args)
    {
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        var store = Store();
        var state = store.Load();
        var apt = new AptAdapter(Log);

        switch (action)
        {
            case "status":
                Console.WriteLine($"Файл: {LinuxPaths.AptDropIn} — {(apt.IsConfigured ? "настроен" : "нет")}");
                Console.WriteLine($"Прокси: {apt.CurrentProxy ?? "напрямую"}");
                Console.WriteLine($"Профиль в состоянии: {state.FindProfile(state.Apt.ViaProfileId ?? string.Empty)?.DisplayName ?? "—"}");
                return 0;

            case "set":
            {
                var via = ValueOf(args, "--via");
                var profile = state.FindProfile(via ?? string.Empty);

                if (profile == null)
                {
                    Console.Error.WriteLine("профиль не найден: --via <имя>");
                    return 2;
                }

                var result = apt.Configure(profile, permanent: true);

                if (result.Ok)
                {
                    state.Apt.ViaProfileId = profile.Id;
                    state.Apt.Permanent = true;
                    state.Apt.AppliedUtc = DateTime.UtcNow;
                    store.Save(state);
                }

                Console.WriteLine(result.Message);
                return result.Ok ? 0 : 1;
            }

            case "clear":
            {
                var result = apt.Clear();
                state.Apt.ViaProfileId = null;
                store.Save(state);
                Console.WriteLine(result.Message);
                return result.Ok ? 0 : 1;
            }

            case "update":
            case "test":
            {
                Console.WriteLine("apt-get update через текущий маршрут…");
                var (ok, output) = apt.Test();
                Console.WriteLine(ok ? "APT: OK" : "APT: ошибка");
                Console.WriteLine(string.Join(Environment.NewLine, output.Split('\n').TakeLast(12)));
                return ok ? 0 : 1;
            }

            default:
                Console.Error.WriteLine($"неизвестное действие: {action}");
                return 2;
        }
    }

    private static int Services(string[] args)
    {
        var action = args.Length > 0 ? args[0].ToLowerInvariant() : "list";

        if (action != "list")
        {
            Console.Error.WriteLine("Управление маршрутами служб: har service route <unit> --via <профиль>");
            Console.Error.WriteLine("Маршрутизация systemd-служб требует прозрачного backend (eBPF) — см. отчёт phase-10.");
            return 3;
        }

        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "systemctl",
                RedirectStandardOutput = true,
                UseShellExecute = false
            };

            startInfo.ArgumentList.Add("list-units");
            startInfo.ArgumentList.Add("--type=service");
            startInfo.ArgumentList.Add("--state=running");
            startInfo.ArgumentList.Add("--no-pager");
            startInfo.ArgumentList.Add("--no-legend");

            using var process = System.Diagnostics.Process.Start(startInfo)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);

            Console.WriteLine($"{"служба",-44} состояние");
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(30))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4)
                {
                    Console.WriteLine($"{Fit(parts[0], 44)} {parts[3]}");
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Logs(string[] args)
    {
        var lines = int.TryParse(ValueOf(args, "--lines"), out var n) ? n : 40;
        var file = LinuxPaths.LogFile;

        if (!File.Exists(file))
        {
            Console.WriteLine("Журнал пуст или недоступен (нужен root для /var/log/honest-approuter).");
            return 0;
        }

        if (HasFlag(args, "--follow"))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            stream.Seek(0, SeekOrigin.End);

            while (true)
            {
                var line = reader.ReadLine();

                if (line == null)
                {
                    Thread.Sleep(400);
                    continue;
                }

                Console.WriteLine(line);
            }
        }

        foreach (var line in File.ReadLines(file).TakeLast(lines))
        {
            Console.WriteLine(line);
        }

        return 0;
    }

    private static async Task<int> DoctorAsync(string[] args)
    {
        var state = Store().Load();
        var results = new List<(string Name, string Value, string Status)>();

        void Check(string name, bool ok, string value, bool warn = false) =>
            results.Add((name, value, ok ? "OK" : warn ? "WARN" : "FAIL"));

        Check("ОС", true, $"{Environment.MachineName} · {(LinuxPaths.IsElevated ? "root" : Environment.UserName)}");
        Check("Права root", LinuxPaths.IsElevated, LinuxPaths.IsElevated ? "да" : "нет", warn: true);
        Check("systemd", Directory.Exists("/run/systemd/system"), Directory.Exists("/run/systemd/system") ? "активен" : "нет");
        Check("cgroup v2", File.Exists("/sys/fs/cgroup/cgroup.controllers"), File.Exists("/sys/fs/cgroup/cgroup.controllers") ? "да" : "нет");
        Check("Kernel BTF", File.Exists("/sys/kernel/btf/vmlinux"), File.Exists("/sys/kernel/btf/vmlinux") ? "есть" : "нет", warn: true);
        Check("bpffs", Directory.Exists("/sys/fs/bpf"), Directory.Exists("/sys/fs/bpf") ? "смонтирован" : "нет", warn: true);
        Check("Xray", XrayEngine.ResolveXrayBinary() != null, XrayEngine.GetVersion() ?? "не найден");
        Check("Состояние", File.Exists(LinuxPaths.LocalStateFile), LinuxPaths.LocalStateFile, warn: true);
        Check("Профили", state.Profiles.Count > 0, $"{state.Profiles.Count} (включено {state.Profiles.Count(p => p.Enabled)})", warn: true);
        Check("Демон", ControlClient.IsAvailable, ControlClient.IsAvailable ? LinuxPaths.SocketPath : "не запущен", warn: true);
        Check("APT", true, File.Exists(LinuxPaths.AptDropIn) ? "настроен на профиль" : "напрямую");
        Check("ProxyBridge (eBPF)", File.Exists("/usr/local/bin/proxybridge") || File.Exists("/opt/proxybridge/proxybridge"), "см. отчёт phase-10", warn: true);

        if (HasFlag(args, "--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(results.Select(r => new { check = r.Name, value = r.Value, status = r.Status }), new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        Console.WriteLine($"{"проверка",-22} {"статус",-6} значение");
        foreach (var (name, value, status) in results)
        {
            var color = status == "OK" ? Ansi.Green : status == "WARN" ? Ansi.Gold : Ansi.Red;
            Console.WriteLine($"{Fit(name, 22)} {color}{status,-6}{Ansi.Reset} {value}");
        }

        return results.Any(r => r.Status == "FAIL") ? 1 : 0;
    }

    private static async Task<int> TestAsync(string[] args)
    {
        var state = Store().Load();
        var engine = Engine();
        var targets = state.Profiles;

        if (targets.Count == 0)
        {
            Console.Error.WriteLine("Нет профилей для проверки");
            return 1;
        }

        var verified = 0;

        foreach (var profile in targets)
        {
            Console.Write($"  {Fit(profile.DisplayName, 30)} … ");
            var snapshot = await engine.ProbeAsync(profile, state.Settings).ConfigureAwait(false);
            profile.Health = snapshot;
            profile.LastCheckUtc = DateTime.UtcNow;

            if (snapshot.Verified)
            {
                verified++;
                Console.WriteLine($"{Ansi.Green}{snapshot.Verdict}{Ansi.Reset} · {snapshot.LatencyText} · {snapshot.ExitText}");
            }
            else
            {
                Console.WriteLine($"{Ansi.Gold}{snapshot.Verdict}{Ansi.Reset} · {snapshot.Error}");
            }
        }

        Store().Save(state);
        Console.WriteLine($"Итог: подтверждено {verified} из {targets.Count}");
        return verified > 0 ? 0 : 1;
    }

    private static int Backup(string[] args)
    {
        try
        {
            Directory.CreateDirectory(LinuxPaths.BackupDirectory);
            var target = Path.Combine(LinuxPaths.BackupDirectory, $"state-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            var source = LinuxPaths.IsElevated ? LinuxPaths.StateFile : LinuxPaths.LocalStateFile;

            if (!File.Exists(source))
            {
                Console.Error.WriteLine("Состояние не найдено");
                return 1;
            }

            File.Copy(source, target);
            StateStore.Harden(target, 0x180);
            Console.WriteLine($"Резервная копия: {target}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Restore(string[] args)
    {
        try
        {
            var file = args.Length > 0 ? args[0] : Directory.Exists(LinuxPaths.BackupDirectory)
                ? Directory.GetFiles(LinuxPaths.BackupDirectory, "state-*.json").OrderByDescending(f => f).FirstOrDefault()
                : null;

            if (file == null || !File.Exists(file))
            {
                Console.Error.WriteLine("Резервная копия не найдена");
                return 1;
            }

            var target = LinuxPaths.IsElevated ? LinuxPaths.StateFile : LinuxPaths.LocalStateFile;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
            StateStore.Harden(target, 0x180);
            Console.WriteLine($"Восстановлено из {file}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> EmergencyStopAsync(string[] args)
    {
        if (!LinuxPaths.IsElevated)
        {
            Console.Error.WriteLine("нужен root: sudo har emergency-stop");
            return 3;
        }

        if (ControlClient.IsAvailable)
        {
            var response = ControlClient.Send(new ControlRequest { Method = "emergency-stop" });
            Console.WriteLine(response?.Message ?? "демон не ответил");
        }

        // Останавливаем только свои компоненты.
        try
        {
            var apt = new AptAdapter(Log);
            var cleared = apt.Clear();
            Console.WriteLine("APT: " + cleared.Message);
        }
        catch (Exception ex)
        {
            Console.WriteLine("APT: " + ex.Message);
        }

        foreach (var pattern in new[] { "probe-*.json" })
        {
            try
            {
                foreach (var file in Directory.GetFiles(LinuxPaths.RuntimeDirectory, pattern, SearchOption.TopDirectoryOnly))
                {
                    File.Delete(file);
                }
            }
            catch
            {
                // каталог мог не существовать
            }
        }

        Console.WriteLine("Аварийная остановка выполнена: свои процессы и конфигурация очищены.");
        Console.WriteLine("Чужие службы, правила firewall и eBPF-программы не затрагивались.");
        await Task.CompletedTask;
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"неизвестная команда: {command}");
        Console.Error.WriteLine("har --help — список команд");
        return 2;
    }
}
