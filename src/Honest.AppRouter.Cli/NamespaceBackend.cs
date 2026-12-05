using System.Diagnostics;
using System.Text;

namespace Honest.AppRouter.Cli;

/// <summary>
/// Прозрачный backend: network namespace + Native TUN (Xray tun inbound) + SOCKS outbound
/// к существующему пулу локальных SOCKS5.
///
/// Топология (основной namespace сервера не изменяется):
///   приложение (uid пользователя)
///     → netns: default route в TUN har0
///     → xray (внутри netns): tun inbound → socks outbound
///     → veth: только адрес relay (/30 + /32 маршрут)
///     → host forwarder 10.201.x.1:PORT → 127.0.0.1:&lt;socks профиля&gt;
///     → существующий Xray → VLESS → Internet
///
/// Проверено вручную: приложение без proxy-переменных получает внешний IP профиля,
/// DNS идёт через туннель, при остановке TUN-ядра прямой доступ отсутствует.
/// </summary>
public sealed class NamespaceBackend
{
    private const int ForwarderOffset = 4000;

    private readonly AppLog _log;
    private readonly string _sessionId;
    private readonly string _netns;
    private readonly string _vethHost;
    private readonly string _vethNs;
    private readonly string _tunName;
    private readonly int _gatewayOctet;

    private Process? _forwarder;
    private Process? _dns;
    private Process? _xray;

    public NamespaceBackend(AppLog log)
    {
        _log = log;
        _sessionId = Guid.NewGuid().ToString("N")[..6];
        _netns = $"har{_sessionId}";
        _vethHost = $"hh{_sessionId}";
        _vethNs = $"hn{_sessionId}";
        _tunName = $"hart{_sessionId}";
        _gatewayOctet = 10 + Random.Shared.Next(1, 200);
    }

    public string SessionId => _sessionId;

    public string Netns => _netns;

    public string TunName => _tunName;

    public string HostAddress => $"10.201.{_gatewayOctet}.1";

    public string NamespaceAddress => $"10.201.{_gatewayOctet}.2";

    private int ForwarderPort => 19000 + (_gatewayOctet % 100);

    private string SessionDir => Path.Combine(Path.GetTempPath(), "har-ns-" + _sessionId);

    public async Task<int> RunAsync(
        IReadOnlyList<string> command,
        int socksPort,
        string profileName,
        SessionRegistry registry,
        CancellationToken cancellationToken = default)
    {
        if (!LinuxPaths.IsElevated)
        {
            Console.Error.WriteLine("namespace backend требует root для создания namespace/TUN; сама программа запускается от пользователя");
            return 3;
        }

        var xray = XrayEngine.ResolveXrayBinary();

        if (xray == null)
        {
            Console.Error.WriteLine("xray не найден — TUN backend невозможен");
            return 3;
        }

        var uid = ResolveCallerUid();
        var gid = ResolveCallerGid();
        SessionRegistry.SessionInfo? session = null;

        try
        {
            PrepareNamespace();

            StartForwarder(socksPort);
            StartDns();
            PrepareDns();

            await StartTunBackendAsync(xray, cancellationToken).ConfigureAwait(false);

            session = registry.Start(_sessionId, profileName, "namespace+tun", _netns, command, socksPort);
            _log.Info($"TUN-сессия {_sessionId}: {string.Join(' ', command)} → {profileName} ({_netns}/{_tunName})");

            var exitCode = RunInteractive(command, uid, gid);
            _log.Info($"TUN-сессия {_sessionId} завершена с кодом {exitCode}");
            return exitCode;
        }
        catch (Exception ex)
        {
            _log.Error("namespace backend: " + ex.Message);
            Console.Error.WriteLine("namespace backend: " + ex.Message);
            return 1;
        }
        finally
        {
            if (session != null)
            {
                registry.Finish(_sessionId);
            }

            Cleanup();
        }
    }

    // ---------- namespace ----------

    private void PrepareNamespace()
    {
        RunHost($"ip netns add {_netns}");
        RunHost($"ip link add {_vethHost} type veth peer name {_vethNs}");
        RunHost($"ip link set {_vethNs} netns {_netns}");
        RunHost($"ip addr add {HostAddress}/30 dev {_vethHost}");
        RunHost($"ip link set {_vethHost} up");

        RunNs($"ip addr add {NamespaceAddress}/30 dev {_vethNs}");
        RunNs($"ip link set {_vethNs} up");
        RunNs("ip link set lo up");
        RunNs("sysctl -w net.ipv6.conf.all.disable_ipv6=1");

        Directory.CreateDirectory(SessionDir);
    }

    /// <summary>DNS namespace через штатный механизм /etc/netns/&lt;ns&gt;/resolv.conf.</summary>
    private void PrepareDns()
    {
        var directory = Path.Combine("/etc/netns", _netns);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "resolv.conf"), $"nameserver {HostAddress}\noptions timeout:2 attempts:2\n");
    }

    // ---------- helpers ----------

    private void StartForwarder(int socksPort)
    {
        _forwarder = StartSelf($"__forward --listen {HostAddress}:{ForwarderPort} --target 127.0.0.1:{socksPort}");
    }

    private void StartDns()
    {
        _dns = StartSelf($"__dns --listen {HostAddress}:53 --relay {HostAddress}:{ForwarderPort} --resolver 1.1.1.1:53");
    }

    /// <summary>Запускает TUN-ядро внутри namespace и настраивает маршрут по умолчанию.</summary>
    private async Task StartTunBackendAsync(string xray, CancellationToken cancellationToken)
    {
        var configPath = Path.Combine(SessionDir, "tun.json");

        var config =
            "{\n" +
            "  \"log\": { \"loglevel\": \"warning\" },\n" +
            "  \"inbounds\": [{\n" +
            "    \"tag\": \"tun-in\",\n" +
            "    \"protocol\": \"tun\",\n" +
            "    \"settings\": {\n" +
            $"      \"name\": \"{_tunName}\",\n" +
            "      \"mtu\": 1500,\n" +
            "      \"gateway\": [ \"10.77.0.1/16\" ]\n" +
            "    },\n" +
            "    \"sniffing\": { \"enabled\": true, \"destOverride\": [\"http\", \"tls\", \"quic\"] }\n" +
            "  }],\n" +
            "  \"outbounds\": [{\n" +
            "    \"tag\": \"via-socks\",\n" +
            "    \"protocol\": \"socks\",\n" +
            $"    \"settings\": {{ \"servers\": [ {{ \"address\": \"{HostAddress}\", \"port\": {ForwarderPort} }} ] }}\n" +
            "  }]\n" +
            "}\n";

        File.WriteAllText(configPath, config);

        var (testCode, testOutput) = Exec("/bin/sh", new[] { "-c", $"{xray} run -test -c {configPath} 2>&1 | tail -2" });

        if (testCode != 0)
        {
            throw new InvalidOperationException("конфигурация TUN отклонена: " + testOutput);
        }

        // Маршрут до relay специфичнее default, поэтому служебный трафик Xray не уходит в TUN.
        RunNs($"ip route add {HostAddress}/32 dev {_vethNs}");

        _xray = StartSelf(
            $"run -c {configPath}",
            inNamespace: true,
            executable: xray,
            captureOutput: true);

        // Ждём появления tun-устройства.
        var ready = false;

        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);

            if (_xray.HasExited)
            {
                throw new InvalidOperationException("TUN-ядро завершилось при старте");
            }

            var (code, output) = Exec("/bin/sh", new[] { "-c", $"ip netns exec {_netns} ip link show {_tunName} 2>/dev/null | head -1" });

            if (code == 0 && output.Contains(_tunName))
            {
                ready = true;
                break;
            }
        }

        if (!ready)
        {
            throw new InvalidOperationException($"TUN-устройство {_tunName} не появилось");
        }

        // Xray не добавляет маршрут сам — направляем весь трафик приложения в TUN.
        RunNs($"ip route add default dev {_tunName}");
        _log.Info($"TUN {_tunName} поднят, default route → {_tunName} (relay {HostAddress}:{ForwarderPort})");
    }

    private Process StartSelf(string arguments, bool inNamespace = false, string? executable = null, bool captureOutput = true)
    {
        var self = executable ?? Environment.ProcessPath ?? "/opt/honest-approuter/app/har";

        var startInfo = new ProcessStartInfo
        {
            FileName = inNamespace ? "ip" : self,
            UseShellExecute = false,
            RedirectStandardError = captureOutput,
            RedirectStandardOutput = captureOutput,
            RedirectStandardInput = captureOutput
        };

        if (inNamespace)
        {
            startInfo.ArgumentList.Add("netns");
            startInfo.ArgumentList.Add("exec");
            startInfo.ArgumentList.Add(_netns);
            startInfo.ArgumentList.Add(self);
        }

        foreach (var part in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            startInfo.ArgumentList.Add(part);
        }

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("не удалось запустить процесс");

        if (captureOutput)
        {
            process.OutputDataReceived += (_, e) => { if (e.Data != null) _log.DebugLine("helper: " + e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) _log.DebugLine("helper: " + e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        return process;
    }

    // ---------- запуск команды ----------

    private int RunInteractive(IReadOnlyList<string> command, int uid, int gid)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "ip",
            UseShellExecute = false
        };

        startInfo.ArgumentList.Add("netns");
        startInfo.ArgumentList.Add("exec");
        startInfo.ArgumentList.Add(_netns);
        startInfo.ArgumentList.Add("setpriv");
        startInfo.ArgumentList.Add("--reuid");
        startInfo.ArgumentList.Add(uid.ToString());
        startInfo.ArgumentList.Add("--regid");
        startInfo.ArgumentList.Add(gid.ToString());
        startInfo.ArgumentList.Add("--init-groups");
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add("/bin/sh");
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("exec \"$@\"");
        startInfo.ArgumentList.Add("sh");

        foreach (var item in command)
        {
            startInfo.ArgumentList.Add(item);
        }

        // Терминал наследуется: работают интерактивные и полноэкранные программы.
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("не удалось запустить команду");
        process.WaitForExit();
        return process.ExitCode;
    }

    private static int ResolveCallerUid()
    {
        var value = Environment.GetEnvironmentVariable("SUDO_UID");
        return int.TryParse(value, out var uid) ? uid : 1000;
    }

    private static int ResolveCallerGid()
    {
        var value = Environment.GetEnvironmentVariable("SUDO_GID");
        return int.TryParse(value, out var gid) ? gid : 1000;
    }

    // ---------- утилиты ----------

    private static (int Code, string Output) Exec(string file, IEnumerable<string> args, int timeoutMs = 20000)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = file,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            foreach (var argument in args)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(timeoutMs);
            return (process.ExitCode, output.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private void RunHost(string commandLine)
    {
        var (code, output) = Exec("/bin/sh", new[] { "-c", commandLine });

        if (code != 0)
        {
            throw new InvalidOperationException($"{commandLine}: {output}");
        }
    }

    private void RunNs(string commandLine)
    {
        var (code, output) = Exec("/bin/sh", new[] { "-c", $"ip netns exec {_netns} {commandLine}" });

        if (code != 0 && !commandLine.StartsWith("sysctl"))
        {
            _log.Warn($"ns: {commandLine} → {output}");
        }
    }

    /// <summary>Останавливает только свои процессы и удаляет только свои ресурсы.</summary>
    public void Cleanup()
    {
        foreach (var process in new[] { _xray, _dns, _forwarder })
        {
            try
            {
                if (process is { HasExited: false })
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }

                process?.Dispose();
            }
            catch
            {
                // процесс уже завершён
            }
        }

        _xray = _dns = _forwarder = null;

        Exec("/bin/sh", new[] { "-c", $"ip netns delete {_netns} 2>/dev/null" });
        Exec("/bin/sh", new[] { "-c", $"ip link delete {_vethHost} 2>/dev/null" });

        try
        {
            var resolv = Path.Combine("/etc/netns", _netns);

            if (Directory.Exists(resolv))
            {
                Directory.Delete(resolv, recursive: true);
            }

            if (Directory.Exists(SessionDir))
            {
                Directory.Delete(SessionDir, recursive: true);
            }
        }
        catch
        {
            // временные файлы не критичны
        }
    }
}
