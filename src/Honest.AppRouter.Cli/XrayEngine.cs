using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Honest.AppRouter.Core.Generation;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;

namespace Honest.AppRouter.Cli;

/// <summary>
/// Управление Xray-core на Linux: генерация конфигурации, проверка штатным средством,
/// запуск/остановка, ожидание готовности портов и изолированная проверка туннеля.
/// </summary>
public sealed class XrayEngine : IDisposable
{
    private readonly AppLog _log;
    private readonly StateStore _store;
    private Process? _process;
    private string? _configPath;

    public XrayEngine(AppLog log, StateStore store)
    {
        _log = log;
        _store = store;
    }

    public bool IsRunning => _process is { HasExited: false };

    public int? ProcessId => IsRunning ? _process!.Id : null;

    public event Action? StateChanged;

    private static string RuntimeDir => LinuxPaths.WritableRuntime;

    public static bool XrayAvailable => File.Exists(LinuxPaths.XrayBinary) || FindXrayOnPath() != null;

    public static string? ResolveXrayBinary()
    {
        if (File.Exists(LinuxPaths.XrayBinary))
        {
            return LinuxPaths.XrayBinary;
        }

        return FindXrayOnPath();
    }

    private static string? FindXrayOnPath()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':'))
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, "xray");

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static string? GetVersion()
    {
        var binary = ResolveXrayBinary();

        if (binary == null)
        {
            return null;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = binary,
                ArgumentList = { "version" },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });

            var output = process?.StandardOutput.ReadToEnd() ?? string.Empty;
            process?.WaitForExit(5000);

            var firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return firstLine?.Trim();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Собирает конфигурацию из включённых профилей состояния.</summary>
    public XrayConfigResult BuildConfig(LinuxState state, IEnumerable<LocalProxy>? proxyOverride = null, int apiPort = 0)
    {
        var profiles = state.Profiles.Where(p => p.Enabled && !p.IsAwg).Select(p => p.Node).ToList();

        var proxies = proxyOverride?.ToList() ?? state.Profiles
            .Where(p => p.Enabled && !p.IsAwg)
            .SelectMany(p => new[]
            {
                new LocalProxy { ProfileId = p.Id, Kind = LocalProxyKind.Socks5, Port = p.SocksPort, IsEnabled = true },
                new LocalProxy { ProfileId = p.Id, Kind = LocalProxyKind.Http, Port = p.HttpPort, IsEnabled = true }
            })
            .ToList();

        if (apiPort == 0)
        {
            apiPort = PortAllocator.FindFree(11080);
        }

        return XrayConfigGenerator.Generate(profiles, proxies, new XrayConfigOptions
        {
            ApiPort = apiPort,
            EnableStats = true,
            LogLevel = "warning"
        });
    }

    public async Task<(bool Ok, string Message)> StartAsync(LinuxState state)
    {
        if (IsRunning)
        {
            return (true, "Xray уже запущен");
        }

        var binary = ResolveXrayBinary();

        if (binary == null)
        {
            return (false, "xray не найден. Установите пакет honest-approuter или укажите бинарник в /opt/honest-approuter/xray/xray");
        }

        var enabled = state.Profiles.Where(p => p.Enabled && !p.IsAwg).ToList();

        if (enabled.Count == 0)
        {
            return (false, "нет включённых профилей");
        }

        var config = BuildConfig(state);

        if (!config.IsValid)
        {
            return (false, "конфигурация отклонена: " + string.Join("; ", config.Errors));
        }

        var configPath = Path.Combine(RuntimeDir, "config.json");
        File.WriteAllText(configPath, config.Json);
        StateStore.Harden(configPath, 0x180);
        _configPath = configPath;

        var validation = await RunXrayAsync(binary, new[] { "run", "-test", "-c", configPath }, 20000).ConfigureAwait(false);

        if (validation.ExitCode != 0)
        {
            return (false, "xray run -test не прошёл: " + validation.Output);
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = binary,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = LinuxPaths.XrayAssets
            };

            startInfo.ArgumentList.Add("run");
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(configPath);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log.Info("xray: " + e.Data); };
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log.Warn("xray: " + e.Data); };
            process.Exited += (_, _) =>
            {
                _log.Warn("Процесс Xray завершился");
                StateChanged?.Invoke();
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;

            var ports = enabled.SelectMany(p => new[] { p.SocksPort, p.HttpPort }).ToArray();
            var deadline = DateTime.UtcNow.AddSeconds(12);

            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(200).ConfigureAwait(false);

                if (process.HasExited)
                {
                    return (false, "Xray завершился сразу после запуска — см. журнал");
                }

                if (ports.All(IsListening))
                {
                    _log.Info($"Xray запущен (pid {process.Id}), профилей: {enabled.Count}");
                    StateChanged?.Invoke();
                    return (true, $"Xray запущен (pid {process.Id}), профилей: {enabled.Count}, прокси: {ports.Length}");
                }
            }

            return (false, "порты не открылись за 12 секунд");
        }
        catch (Exception ex)
        {
            _log.Error("Ошибка запуска Xray: " + ex.Message);
            return (false, ex.Message);
        }
    }

    public async Task StopAsync()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(new CancellationTokenSource(5000).Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // процесс мог завершиться сам
        }
        finally
        {
            _process?.Dispose();
            _process = null;

            if (_configPath != null && File.Exists(_configPath))
            {
                try
                {
                    File.Delete(_configPath);
                }
                catch
                {
                    // удалим при следующем запуске
                }
            }

            _configPath = null;
            _log.Info("Xray остановлен");
            StateChanged?.Invoke();
        }
    }

    /// <summary>
    /// Изолированная проверка профиля: временный экземпляр Xray на свободных портах.
    /// Не зависит от основного ядра — работает даже когда VPN-раздача выключена.
    /// </summary>
    public async Task<HealthSnapshot> ProbeAsync(LinuxProfile profile, LinuxSettings settings, CancellationToken cancellationToken = default)
    {
        var snapshot = new HealthSnapshot();
        var started = DateTime.UtcNow;

        var binary = ResolveXrayBinary();

        if (binary == null)
        {
            snapshot.Verdict = "Xray не найден";
            snapshot.Tone = "error";
            return snapshot;
        }

        // 1. DNS
        try
        {
            var dnsWatch = Stopwatch.StartNew();
            var addresses = await Dns.GetHostAddressesAsync(profile.Node.Address, cancellationToken).ConfigureAwait(false);
            dnsWatch.Stop();
            snapshot.DnsMs = dnsWatch.Elapsed.TotalMilliseconds;
            snapshot.DnsState = addresses.Length > 0 ? "ok" : "fail";
            _log.Info($"Проверка {profile.DisplayName}: DNS {snapshot.DnsMs:0} мс → {string.Join(",", addresses.Select(a => a.ToString()))}");
        }
        catch (Exception ex)
        {
            snapshot.DnsState = "fail";
            snapshot.Error = "DNS: " + ex.Message;
        }

        // 2. TCP
        try
        {
            var tcpWatch = Stopwatch.StartNew();
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(8000);
            await client.ConnectAsync(profile.Node.Address, profile.Node.Port, cts.Token).ConfigureAwait(false);
            tcpWatch.Stop();
            snapshot.TcpMs = tcpWatch.Elapsed.TotalMilliseconds;
            snapshot.TcpState = "ok";
        }
        catch (Exception ex)
        {
            snapshot.TcpState = "fail";
            snapshot.Error = string.IsNullOrEmpty(snapshot.Error) ? "TCP: " + ex.Message : snapshot.Error;
        }

        // 3. Временный экземпляр ядра
        var socksPort = PortAllocator.FindFree(21000 + Random.Shared.Next(0, 1500));
        var httpPort = PortAllocator.FindFree(socksPort + 1);
        var apiPort = PortAllocator.FindFree(httpPort + 1);

        var proxies = new List<LocalProxy>
        {
            new() { ProfileId = profile.Id, Kind = LocalProxyKind.Socks5, Port = socksPort, IsEnabled = true },
            new() { ProfileId = profile.Id, Kind = LocalProxyKind.Http, Port = httpPort, IsEnabled = true }
        };

        var config = XrayConfigGenerator.Generate(
            new[] { profile.Node },
            proxies,
            new XrayConfigOptions { ApiPort = apiPort, EnableStats = false, LogLevel = "warning" });

        if (!config.IsValid)
        {
            snapshot.Verdict = "Ошибка конфигурации";
            snapshot.Tone = "error";
            snapshot.Error = string.Join("; ", config.Errors);
            return snapshot;
        }

        var tempPath = Path.Combine(RuntimeDir, $"probe-{profile.Id}.json");
        File.WriteAllText(tempPath, config.Json);
        StateStore.Harden(tempPath, 0x180);

        Process? probeProcess = null;

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = binary,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = LinuxPaths.XrayAssets
            };

            startInfo.ArgumentList.Add("run");
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(tempPath);

            probeProcess = Process.Start(startInfo)!;
            probeProcess.BeginOutputReadLine();
            probeProcess.BeginErrorReadLine();

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && !IsListening(socksPort) && !probeProcess.HasExited)
            {
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
            }

            if (!IsListening(socksPort))
            {
                snapshot.Verdict = "Локальный прокси не запустился";
                snapshot.Tone = "error";
                return snapshot;
            }

            // 4. Реальные запросы через SOCKS5
            var totals = new List<double>();
            var successes = 0;

            for (var attempt = 0; attempt < Math.Max(1, settings.Attempts); attempt++)
            {
                using var handler = new SocketsHttpHandler
                {
                    Proxy = new WebProxy($"socks5://127.0.0.1:{socksPort}"),
                    UseProxy = true,
                    ConnectTimeout = TimeSpan.FromSeconds(settings.TimeoutSeconds),
                    PooledConnectionLifetime = TimeSpan.Zero
                };

                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds) };

                if (attempt == 0)
                {
                    try
                    {
                        var body = await http.GetStringAsync(settings.ExitIpEndpoint, cancellationToken).ConfigureAwait(false);
                        ParseExit(body, snapshot);
                    }
                    catch (Exception ex)
                    {
                        snapshot.Error = "Внешний IP: " + ex.InnerException?.Message ?? ex.Message;
                    }
                }

                try
                {
                    var watch = Stopwatch.StartNew();
                    using var response = await http.GetAsync(settings.HealthEndpoint, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                    await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    watch.Stop();

                    if (response.IsSuccessStatusCode || (int)response.StatusCode == 204)
                    {
                        totals.Add(watch.Elapsed.TotalMilliseconds);
                        successes++;
                    }
                }
                catch (Exception ex)
                {
                    snapshot.Error = ex.InnerException?.Message ?? ex.Message;
                }
            }

            snapshot.Attempts = Math.Max(1, settings.Attempts);
            snapshot.Successes = successes;

            if (totals.Count > 0)
            {
                totals.Sort();
                snapshot.HttpsMs = totals[totals.Count / 2];
                snapshot.HttpsState = "ok";
                snapshot.Verified = true;
                snapshot.Verdict = "Туннель проверен";
                snapshot.Tone = "success";
            }
            else
            {
                snapshot.HttpsState = "fail";
                snapshot.Verdict = snapshot.TcpState == "ok" ? "Только TCP (туннель не проверен)" : "Туннель недоступен";
                snapshot.Tone = snapshot.TcpState == "ok" ? "warning" : "error";
            }

            return snapshot;
        }
        catch (Exception ex)
        {
            snapshot.Verdict = "Ошибка проверки";
            snapshot.Tone = "error";
            snapshot.Error = ex.Message;
            return snapshot;
        }
        finally
        {
            try
            {
                if (probeProcess is { HasExited: false })
                {
                    probeProcess.Kill(entireProcessTree: true);
                    probeProcess.WaitForExit(3000);
                }

                probeProcess?.Dispose();
            }
            catch
            {
                // игнорируем
            }

            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // удалим позже
            }

            _log.Info($"Проверка {profile.DisplayName} завершена за {(DateTime.UtcNow - started).TotalSeconds:0.0} с: {snapshot.Verdict}");
        }
    }

    private static void ParseExit(string body, HealthSnapshot snapshot)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.TryGetProperty("query", out var query)) snapshot.ExternalIp = query.GetString() ?? string.Empty;
            if (root.TryGetProperty("country", out var country)) snapshot.Country = country.GetString() ?? string.Empty;
        }
        catch
        {
            if (IPAddress.TryParse(body.Trim(), out _))
            {
                snapshot.ExternalIp = body.Trim();
            }
        }
    }

    public static bool IsListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync("127.0.0.1", port);
            return task.Wait(300) && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunXrayAsync(string binary, string[] args, int timeoutMs)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = binary,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = LinuxPaths.XrayAssets
            };

            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo)!;
            var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            var error = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);

            if (!process.WaitForExit(timeoutMs))
            {
                try
                {
                    process.Kill(true);
                }
                catch
                {
                    // уже завершился
                }

                return (-1, "таймаут проверки конфигурации");
            }

            return (process.ExitCode, (output + "\n" + error).Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    public void Dispose() => _process?.Dispose();
}
