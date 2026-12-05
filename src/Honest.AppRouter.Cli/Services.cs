using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Honest.AppRouter.Core.Parsing;

namespace Honest.AppRouter.Cli;

/// <summary>
/// Адаптер APT: настраивает Acquire::http/https::Proxy на локальный HTTP-inbound Xray.
/// APT не умеет SOCKS5 напрямую, поэтому используется HTTP-прокси нашего же профиля.
/// Файл принадлежит приложению и удаляется при очистке.
/// </summary>
public sealed class AptAdapter
{
    private readonly AppLog _log;

    public AptAdapter(AppLog log)
    {
        _log = log;
    }

    public bool IsConfigured => File.Exists(LinuxPaths.AptDropIn);

    public string? CurrentProxy
    {
        get
        {
            try
            {
                if (!File.Exists(LinuxPaths.AptDropIn))
                {
                    return null;
                }

                return File.ReadAllLines(LinuxPaths.AptDropIn)
                    .FirstOrDefault(l => l.Contains("Acquire::http::Proxy") && l.Contains("\""))
                    ?.Split('"')[1];
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>Включает маршрут APT через профиль. Требует root и работающего HTTP-inbound.</summary>
    public (bool Ok, string Message) Configure(LinuxProfile profile, bool permanent)
    {
        if (!LinuxPaths.IsElevated)
        {
            return (false, "нужны права root: sudo har apt set --via <профиль>");
        }

        if (!XrayEngine.IsListening(profile.HttpPort))
        {
            return (false, $"HTTP-прокси профиля не запущен (порт {profile.HttpPort}). Сначала: sudo har start");
        }

        try
        {
            var content =
                "// Управляется HONEST AppRouter Linux Edition.\n" +
                "// Удаление: sudo har apt clear   (или apt purge honest-approuter)\n" +
                $"Acquire::http::Proxy \"http://127.0.0.1:{profile.HttpPort}\";\n" +
                $"Acquire::https::Proxy \"http://127.0.0.1:{profile.HttpPort}\";\n";

            File.WriteAllText(LinuxPaths.AptDropIn, content);
            StateStore.Harden(LinuxPaths.AptDropIn, 0x1A4 /* 0644 */);
            _log.Info($"APT направлен через «{profile.DisplayName}» → 127.0.0.1:{profile.HttpPort}");
            return (true, $"APT использует HTTP-прокси 127.0.0.1:{profile.HttpPort} ({profile.DisplayName})");
        }
        catch (Exception ex)
        {
            _log.Error("Не удалось настроить APT: " + ex.Message);
            return (false, ex.Message);
        }
    }

    public (bool Ok, string Message) Clear()
    {
        if (!LinuxPaths.IsElevated)
        {
            return (false, "нужны права root");
        }

        try
        {
            if (File.Exists(LinuxPaths.AptDropIn))
            {
                File.Delete(LinuxPaths.AptDropIn);
                _log.Info("Конфигурация APT удалена");
            }

            return (true, "конфигурация APT удалена, используется прямое подключение");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>Проверка фактической загрузки через APT (без установки).</summary>
    public (bool Ok, string Output) Test()
    {
        return Run("apt-get", new[] { "update" }, TimeSpan.FromMinutes(3));
    }

    private static (bool, string) Run(string command, string[] args, TimeSpan timeout)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = command,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();

            if (!process.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try
                {
                    process.Kill(true);
                }
                catch
                {
                    // завершился
                }

                return (false, "таймаут");
            }

            return (process.ExitCode == 0, output);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}

/// <summary>Запуск произвольной команды через выбранный VPN-профиль.</summary>
public sealed class CommandRunner
{
    private readonly AppLog _log;

    public CommandRunner(AppLog log)
    {
        _log = log;
    }

    /// <summary>Переменные окружения прокси для дочернего процесса.</summary>
    public static Dictionary<string, string> BuildProxyEnvironment(LinuxProfile profile, bool includeSocks)
    {
        var environment = new Dictionary<string, string>
        {
            ["HTTP_PROXY"] = $"http://127.0.0.1:{profile.HttpPort}",
            ["HTTPS_PROXY"] = $"http://127.0.0.1:{profile.HttpPort}",
            ["http_proxy"] = $"http://127.0.0.1:{profile.HttpPort}",
            ["https_proxy"] = $"http://127.0.0.1:{profile.HttpPort}",
            ["NO_PROXY"] = "localhost,127.0.0.1,::1",
            ["no_proxy"] = "localhost,127.0.0.1,::1",
            ["HONEST_APPRouter_PROFILE"] = profile.DisplayName
        };

        if (includeSocks)
        {
            var socks = $"socks5h://127.0.0.1:{profile.SocksPort}";
            environment["ALL_PROXY"] = socks;
            environment["all_proxy"] = socks;

            // Node.js >= 24 использует переменные прокси только при явном включении.
            environment["NODE_USE_ENV_PROXY"] = "1";
            environment["NODE_EXTRA_CA_CERTS"] = environment.TryGetValue("NODE_EXTRA_CA_CERTS", out var ca) ? ca : string.Empty;
        }

        return environment;
    }

    /// <summary>
    /// Запускает команду с подменой окружения. stdin/stdout/stderr и TTY наследуются,
    /// аргументы передаются списком (без интерполяции в shell).
    /// </summary>
    public async Task<int> RunAsync(
        LinuxProfile? profile,
        IReadOnlyList<string> command,
        bool includeSocks = true,
        bool dryRun = false)
    {
        if (command.Count == 0)
        {
            Console.Error.WriteLine("har run: не указана команда");
            return 2;
        }

        var environment = profile == null ? new Dictionary<string, string>() : BuildProxyEnvironment(profile, includeSocks);

        if (dryRun)
        {
            foreach (var pair in environment)
            {
                Console.WriteLine($"export {pair.Key}=\"{pair.Value}\"");
            }

            Console.WriteLine(string.Join(' ', command.Select(Quote)));
            return 0;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = command[0],
            UseShellExecute = false
        };

        for (var i = 1; i < command.Count; i++)
        {
            startInfo.ArgumentList.Add(command[i]);
        }

        foreach (var pair in environment)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        try
        {
            using var process = Process.Start(startInfo)!;
            _log.Info($"har run: {string.Join(' ', command.Select(Quote))} → {(profile == null ? "DIRECT" : profile.DisplayName)}");

            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Console.Error.WriteLine($"har run: не удалось запустить «{command[0]}»: {ex.Message}");
            return 127;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"har run: {ex.Message}");
            return 1;
        }
    }

    private static string Quote(string value) =>
        value.Any(char.IsWhiteSpace) || value.Contains('"') ? "\"" + value.Replace("\"", "\\\"") + "\"" : value;
}

/// <summary>Запрос/ответ управляющего сокета.</summary>
public sealed class ControlRequest
{
    public string Method { get; set; } = string.Empty;

    public string? Target { get; set; }

    public string? Argument { get; set; }
}

public sealed class ControlResponse
{
    public bool Ok { get; set; }

    public string Message { get; set; } = string.Empty;

    public string? Json { get; set; }
}

/// <summary>Клиент управляющего Unix-сокета.</summary>
public static class ControlClient
{
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool IsAvailable => File.Exists(LinuxPaths.SocketPath);

    public static ControlResponse? Send(ControlRequest request, int timeoutMs = 30000)
    {
        try
        {
            using var socket = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.Unix,
                System.Net.Sockets.SocketType.Stream,
                System.Net.Sockets.ProtocolType.Unspecified);

            socket.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(LinuxPaths.SocketPath));
            socket.ReceiveTimeout = timeoutMs;

            using var stream = new System.Net.Sockets.NetworkStream(socket, ownsSocket: false);
            using var writer = new StreamWriter(stream) { AutoFlush = true };
            using var reader = new StreamReader(stream);

            writer.WriteLine(JsonSerializer.Serialize(request, Options));
            var line = reader.ReadLine();

            return line == null ? null : JsonSerializer.Deserialize<ControlResponse>(line, Options);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Фоновый демон: владеет Xray и отвечает на команды через Unix-сокет.</summary>
public sealed class Daemon
{
    private readonly AppLog _log;
    private readonly StateStore _store;
    private readonly XrayEngine _xray;
    private readonly AptAdapter _apt;
    private bool _running = true;

    public Daemon(AppLog log, StateStore store, XrayEngine xray, AptAdapter apt)
    {
        _log = log;
        _store = store;
        _xray = xray;
        _apt = apt;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        LinuxState state = _store.Load();

        // Убираем устаревшие временные конфиги от предыдущего запуска.
        CleanupRuntime();

        if (state.Profiles.Any(p => p.Enabled))
        {
            var start = await _xray.StartAsync(state).ConfigureAwait(false);
            _log.Info("Демон: " + start.Message);
        }

        var socketPath = LinuxPaths.SocketPath;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(socketPath)!);
            StateStore.Harden(Path.GetDirectoryName(socketPath)!, 0x1ED /* 0755 */);

            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }
        }
        catch (Exception ex)
        {
            _log.Error("Не удалось подготовить сокет: " + ex.Message);
        }

        using var listener = new System.Net.Sockets.Socket(
            System.Net.Sockets.AddressFamily.Unix,
            System.Net.Sockets.SocketType.Stream,
            System.Net.Sockets.ProtocolType.Unspecified);

        listener.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath));
        listener.Listen(8);
        StateStore.Harden(socketPath, 0x1B0 /* 0660 */);

        _log.Info($"Управляющий сокет: {socketPath}");

        var acceptTask = Task.Run(async () =>
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
                    _ = Task.Run(() => HandleClientAsync(client, cancellationToken));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.Warn("accept: " + ex.Message);
                    await Task.Delay(200).ConfigureAwait(false);
                }
            }
        }, cancellationToken);

        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // штатное завершение
        }

        _running = false;
        await _xray.StopAsync().ConfigureAwait(false);
        try
        {
            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }
        }
        catch
        {
            // сокет удалит systemd
        }

        await acceptTask.ConfigureAwait(false);
        _log.Info("Демон остановлен");
    }

    private static void CleanupRuntime()
    {
        try
        {
            var runtime = LinuxPaths.IsElevated ? LinuxPaths.RuntimeDirectory : Path.Combine(Path.GetTempPath(), "har-" + Environment.UserName);

            if (!Directory.Exists(runtime))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(runtime, "probe-*.json"))
            {
                File.Delete(file);
            }
        }
        catch
        {
            // не критично
        }
    }

    private async Task HandleClientAsync(System.Net.Sockets.Socket client, CancellationToken cancellationToken)
    {
        using (client)
        {
            using var stream = new System.Net.Sockets.NetworkStream(client, ownsSocket: false);
            using var reader = new StreamReader(stream);
            using var writer = new StreamWriter(stream) { AutoFlush = true };

            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);

            if (line == null)
            {
                return;
            }

            ControlResponse response;

            try
            {
                var request = JsonSerializer.Deserialize<ControlRequest>(line) ?? new ControlRequest();
                response = await ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                response = new ControlResponse { Ok = false, Message = ex.Message };
            }

            await writer.WriteLineAsync(JsonSerializer.Serialize(response)).ConfigureAwait(false);
        }
    }

    private async Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        var state = _store.Load();

        switch (request.Method.ToLowerInvariant())
        {
            case "status":
                return new ControlResponse
                {
                    Ok = true,
                    Json = JsonSerializer.Serialize(new
                    {
                        xray = _xray.IsRunning,
                        pid = _xray.ProcessId,
                        profiles = state.Profiles.Count,
                        enabled = state.Profiles.Count(p => p.Enabled),
                        rules = state.Rules.Count,
                        apt = _apt.CurrentProxy,
                        socket = LinuxPaths.SocketPath
                    })
                };

            case "state":
                return new ControlResponse { Ok = true, Json = JsonSerializer.Serialize(state) };

            case "test":
            {
                var profile = state.FindProfile(request.Target ?? string.Empty);

                if (profile == null)
                {
                    return new ControlResponse { Ok = false, Message = "профиль не найден" };
                }

                var snapshot = await _xray.ProbeAsync(profile, state.Settings, cancellationToken).ConfigureAwait(false);
                profile.Health = snapshot;
                profile.LastCheckUtc = DateTime.UtcNow;
                _store.Save(state);

                return new ControlResponse { Ok = true, Message = snapshot.Verdict, Json = JsonSerializer.Serialize(snapshot) };
            }

            case "start":
            {
                var result = await _xray.StartAsync(state).ConfigureAwait(false);
                return new ControlResponse { Ok = result.Ok, Message = result.Message };
            }

            case "stop":
                await _xray.StopAsync().ConfigureAwait(false);
                return new ControlResponse { Ok = true, Message = "остановлено" };

            case "apt-set":
            {
                var profile = state.FindProfile(request.Target ?? string.Empty);

                if (profile == null)
                {
                    return new ControlResponse { Ok = false, Message = "профиль не найден" };
                }

                var result = _apt.Configure(profile, permanent: true);

                if (result.Ok)
                {
                    state.Apt.ViaProfileId = profile.Id;
                    state.Apt.Permanent = true;
                    state.Apt.AppliedUtc = DateTime.UtcNow;
                    _store.Save(state);
                }

                return new ControlResponse { Ok = result.Ok, Message = result.Message };
            }

            case "apt-clear":
            {
                var result = _apt.Clear();
                state.Apt.ViaProfileId = null;
                _store.Save(state);
                return new ControlResponse { Ok = result.Ok, Message = result.Message };
            }

            case "emergency-stop":
            {
                await _xray.StopAsync().ConfigureAwait(false);
                var cleared = _apt.Clear();
                return new ControlResponse { Ok = true, Message = "аварийная остановка: Xray остановлен, APT: " + cleared.Message };
            }

            default:
                return new ControlResponse { Ok = false, Message = $"неизвестный метод: {request.Method}" };
        }
    }
}
