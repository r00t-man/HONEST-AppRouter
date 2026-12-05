using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Honest.AppRouter.Core.Multicore;

namespace Honest.AppRouter.Cli;

/// <summary>Мост журнала Core → файловый журнал CLI.</summary>
internal sealed class CoreLogSink : AppLogSink
{
    private readonly AppLog _log;

    public CoreLogSink(AppLog log) => _log = log;

    public void Info(string message) => _log.Info(message);

    public void Warn(string message) => _log.Warn(message);
}

/// <summary>Хостинг AWG-движка (mihomo) на Linux: поиск бинарника, генерация конфигурации, запуск.</summary>
internal sealed class AwgEngineHost
{
    public const string DefaultBinary = "/opt/honest-approuter/awg/mihomo";

    public const string ServiceName = "honest-approuter-awg";

    /// <summary>Манифест модуля, который ставит пакет honest-approuter-awg-engine.</summary>
    public const string ModuleManifestPath = "/opt/honest-approuter/awg/MODULE.json";

    /// <summary>Модуль AWG установлен как отдельный пакет (а не просто бинарник рядом).</summary>
    public static bool ModuleInstalled() => File.Exists(ModuleManifestPath);

    /// <summary>systemctl enable/disable/start/stop для службы AWG.</summary>
    public static (int Code, string Output) ServiceControl(string verb) => Run("systemctl", verb + " " + ServiceName);

    /// <summary>Включён ли автозапуск службы (enabled).</summary>
    public static bool ServiceEnabled()
    {
        var (code, output) = Run("systemctl", "is-enabled " + ServiceName);
        return code == 0 && output.Trim().StartsWith("enabled", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Движок доступен: модуль установлен и бинарник на месте.</summary>
    public static bool EngineAvailable() => File.Exists(DefaultBinary);

    /// <summary>Штатное управление через systemd, если unit установлен.</summary>
    public static bool ServiceInstalled => File.Exists("/etc/systemd/system/" + ServiceName + ".service");

    private readonly AppLog _log;
    private readonly CoreLogSink _sink;
    private MihomoAwgEngine? _engine;

    public AwgEngineHost(AppLog log)
    {
        _log = log;
        _sink = new CoreLogSink(log);
    }

    public string? BinaryPath { get; private set; }

    public string ConfigPath => Path.Combine(LinuxPaths.RuntimeDirectory, "awg-engine.yaml");

    public string PidPath => Path.Combine(LinuxPaths.RuntimeDirectory, "awg.pid");

    public static IEnumerable<string> CandidateBinaries()
    {
        yield return DefaultBinary;
        yield return "/usr/local/bin/mihomo";
        yield return "/usr/bin/mihomo";

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

        foreach (var directory in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            yield return Path.Combine(directory, "mihomo");
        }
    }

    public bool TryLocate()
    {
        foreach (var candidate in CandidateBinaries())
        {
            if (File.Exists(candidate) && (File.GetUnixFileMode(candidate) & UnixFileMode.UserExecute) != 0)
            {
                BinaryPath = candidate;
                return true;
            }
        }

        return false;
    }

    public MihomoAwgEngine EnsureEngine()
    {
        if (!TryLocate())
        {
            throw new InvalidOperationException(
                "AWG-движок (mihomo) не найден. Установите: /opt/honest-approuter/awg/mihomo или mihomo в PATH");
        }

        return _engine ??= new MihomoAwgEngine(BinaryPath!, _sink);
    }

    public async Task<int?> RunningPidAsync()
    {
        if (ServiceInstalled)
        {
            var (code, output) = Run("systemctl", "show -p MainPID --value " + ServiceName);

            if (code == 0 && int.TryParse(output.Trim(), out var mainPid) && mainPid > 0)
            {
                return mainPid;
            }

            return null;
        }

        if (!File.Exists(PidPath))
        {
            return null;
        }

        if (int.TryParse(File.ReadAllText(PidPath).Trim(), out var pid) && Directory.Exists($"/proc/{pid}"))
        {
            return pid;
        }

        return null;
    }

    /// <summary>Собирает спеки AWG-профилей и генерирует конфигурацию движка.</summary>
    public (string Yaml, int Profiles) GenerateConfig(LinuxState state)
    {
        var specs = new List<AwgProxySpec>();

        foreach (var profile in state.Profiles.Where(p => p.IsAwg && p.Enabled && p.Awg != null))
        {
            var compatibility = AmneziaWgCompatibilityChecker.Check(profile.Awg!, MihomoAwgEngine.Capabilities);

            if (!compatibility.IsSupported)
            {
                _log.Warn($"awg: профиль «{profile.DisplayName}» пропущен: {compatibility.Reason}");
                continue;
            }

            if (profile.Awg!.Assessment is { IsBlocking: true })
            {
                _log.Warn($"awg: профиль «{profile.DisplayName}» пропущен: конфликтующие параметры");
                continue;
            }

            // Профиль без подтверждённого поколения не попадает в конфигурацию движка.
            if (profile.Awg.Assessment is { CanRunWithoutConfirmation: false })
            {
                _log.Warn($"awg: профиль «{profile.DisplayName}» пропущен: требуется подтверждение поколения");
                continue;
            }

            var secrets = new AwgSecretStore(_log).Get(profile.Id);

            specs.Add(new AwgProxySpec
            {
                ProfileId = profile.Id,
                Name = profile.DisplayName,
                Settings = profile.Awg!,
                PrivateKey = secrets.PrivateKey,
                PresharedKey = secrets.PresharedKey,
                SocksPort = profile.SocksPort,
                HttpPort = profile.HttpPort
            });
        }

        var yaml = MihomoAwgEngine.GenerateConfig(specs);
        return (yaml, specs.Count);
    }

    public async Task<(bool Ok, string Output)> ValidateAsync(CancellationToken cancellationToken = default)
    {
        var engine = EnsureEngine();
        return await engine.ValidateAsync(ConfigPath, cancellationToken).ConfigureAwait(false);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (ServiceInstalled)
        {
            var (startCode, startOutput) = Run("systemctl", "start " + ServiceName);

            if (startCode != 0)
            {
                throw new InvalidOperationException("systemctl start " + ServiceName + ": " + startOutput);
            }

            _log.Info("awg: служба " + ServiceName + " запущена (systemd)");
            return;
        }

        var engine = EnsureEngine();
        await engine.StartAsync(ConfigPath, cancellationToken).ConfigureAwait(false);
        File.WriteAllText(PidPath, (engine.ProcessId ?? 0).ToString());

        var pid = engine.ProcessId ?? 0;
        try
        {
            File.SetUnixFileMode(PidPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
            // права не критичны
        }

        _log.Info($"awg: движок запущен (pid {pid}), конфигурация {ConfigPath}");
    }

    public async Task StopAsync()
    {
        if (ServiceInstalled)
        {
            Run("systemctl", "stop " + ServiceName);
            _log.Info("awg: служба " + ServiceName + " остановлена (systemd)");
            return;
        }

        if (_engine != null)
        {
            await _engine.StopAsync().ConfigureAwait(false);
        }

        if (File.Exists(PidPath))
        {
            File.Delete(PidPath);
        }
    }

    /// <summary>Состояние службы systemd или null, если unit не установлен.</summary>
    public static string? ServiceState()
    {
        if (!ServiceInstalled)
        {
            return null;
        }

        var (code, output) = Run("systemctl", "is-active " + ServiceName);
        return output.Trim();
    }

    private static (int Code, string Output) Run(string file, string arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);

            if (process == null)
            {
                return (-1, "не удалось запустить " + file);
            }

            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(15000);
            return (process.ExitCode, output);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    /// <summary>Проверка, что listener реально слушает порт.</summary>
    public static bool IsListening(int port)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            var task = client.ConnectAsync("127.0.0.1", port);
            return task.Wait(600) && client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
