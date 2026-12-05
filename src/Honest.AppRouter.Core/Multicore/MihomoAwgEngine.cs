using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Honest.AppRouter.Core.Multicore;

/// <summary>Описание одного AWG-профиля для генерации конфигурации движка.</summary>
public sealed class AwgProxySpec
{
    public required string ProfileId { get; init; }
    public required string Name { get; init; }
    public required AmneziaWgProfileSettings Settings { get; init; }

    /// <summary>Приватный ключ, полученный из хранилища в момент запуска (не хранится в профиле).</summary>
    public string? PrivateKey { get; init; }

    public string? PresharedKey { get; init; }

    /// <summary>Параметры, не переданные движку (заполняется генератором).</summary>
    public List<string> OmittedParameters { get; set; } = new();

    public int SocksPort { get; init; }
    public int HttpPort { get; init; }
}

/// <summary>
/// AWG-движок на базе mihomo (userspace). Каждый профиль получает собственный outbound
/// и собственные локальные SOCKS5/HTTP listeners; глобальный TUN и системный прокси не используются.
/// </summary>
public sealed class MihomoAwgEngine
{
    public const string EngineId = "awg-mihomo";

    private Process? _process;
    private int? _detachedPid;
    private readonly AppLogSink _log;

    public MihomoAwgEngine(string binaryPath, AppLogSink log)
    {
        BinaryPath = binaryPath;
        _log = log;
    }

    public string BinaryPath { get; }

    public bool IsRunning
    {
        get
        {
            if (_detachedPid is { } pid)
            {
                return Directory.Exists($"/proc/{pid}");
            }

            return _process is { HasExited: false };
        }
    }

    public int? ProcessId => _detachedPid ?? (_process is { HasExited: false } ? _process.Id : null);

    public static VpnEngineCapabilities Capabilities { get; } = new(
        EngineId,
        "AmneziaWG (mihomo userspace)",
        new[] { VpnProtocolFamily.AmneziaWg, VpnProtocolFamily.WireGuard },
        new[]
        {
            AmneziaWgVersion.V1_0, AmneziaWgVersion.V1_5, AmneziaWgVersion.V2_0,
            AmneziaWgVersion.V3_0, AmneziaWgVersion.V3_1
        },
        SupportsUdp: true,
        SupportsIpv6: false,
        RequiresAdministrator: false,
        License: "GPL-3.0 (mihomo)");

    /// <summary>Версия движка из `-v`.</summary>
    public async Task<string?> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var startInfo = new ProcessStartInfo(BinaryPath, "-v")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);

            if (process == null)
            {
                return null;
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            var firstLine = output.Split('\n').FirstOrDefault(l => l.Contains("Mihomo", StringComparison.OrdinalIgnoreCase));
            return firstLine?.Trim();
        }
        catch (Exception ex)
        {
            _log.Warn("awg: не удалось определить версию движка: " + ex.Message);
            return null;
        }
    }

    /// <summary>Генерирует YAML-конфигурацию mihomo: по одному outbound и паре listeners на профиль.</summary>
    public static string GenerateConfig(IEnumerable<AwgProxySpec> specs, string? secretFileName = null, string? secretMappingsFile = null)
    {
        var list = specs.ToList();
        var builder = new StringBuilder();

        builder.AppendLine("# HONEST AppRouter — AmneziaWG engine (mihomo)");
        builder.AppendLine("# Сгенерировано автоматически. Не редактировать: файл перезаписывается при запуске.");
        builder.AppendLine("allow-lan: false");
        builder.AppendLine("mode: rule");
        builder.AppendLine("log-level: warning");
        builder.AppendLine("ipv6: false");
        builder.AppendLine("unified-delay: false");
        builder.AppendLine("find-process-mode: off");
        builder.AppendLine();
        builder.AppendLine("profile:");
        builder.AppendLine("  store-selected: false");
        builder.AppendLine("  store-fake-ip: false");
        builder.AppendLine();
        builder.AppendLine("proxies:");

        foreach (var spec in list)
        {
            AppendProxy(builder, spec);
        }

        builder.AppendLine();
        builder.AppendLine("listeners:");

        foreach (var spec in list)
        {
            builder.AppendLine($"  - name: socks-{spec.ProfileId}");
            builder.AppendLine("    type: socks");
            builder.AppendLine("    port: " + spec.SocksPort);
            builder.AppendLine("    listen: 127.0.0.1");
            builder.AppendLine("    udp: true");
            builder.AppendLine($"    proxy: {Quote(spec.Name)}");
            builder.AppendLine($"  - name: http-{spec.ProfileId}");
            builder.AppendLine("    type: http");
            builder.AppendLine("    port: " + spec.HttpPort);
            builder.AppendLine("    listen: 127.0.0.1");
            builder.AppendLine($"    proxy: {Quote(spec.Name)}");
        }

        builder.AppendLine();
        builder.AppendLine("rules:");
        builder.AppendLine("  - MATCH,DIRECT");
        builder.AppendLine();
        builder.AppendLine("# Прямой выход разрешён только для служебного трафика самого движка;");
        builder.AppendLine("# пользовательские listeners привязаны к конкретному outbound, DIRECT-fallback отсутствует.");

        return builder.ToString();
    }

    private static void AppendProxy(StringBuilder builder, AwgProxySpec spec)
    {
        var settings = spec.Settings;
        var obfuscation = settings.Obfuscation;

        builder.AppendLine($"  - name: {Quote(spec.Name)}");
        builder.AppendLine("    type: wireguard");
        builder.AppendLine($"    server: {settings.Server}");
        builder.AppendLine($"    port: {settings.Port}");
        builder.AppendLine($"    ip: {Quote(settings.Address ?? "10.0.0.2/32")}");

        if (!string.IsNullOrWhiteSpace(spec.PrivateKey))
        {
            builder.AppendLine($"    private-key: {Quote(spec.PrivateKey!)}");
        }

        if (!string.IsNullOrWhiteSpace(settings.PublicKey))
        {
            builder.AppendLine($"    public-key: {Quote(settings.PublicKey!)}");
        }

        if (!string.IsNullOrWhiteSpace(spec.PresharedKey))
        {
            builder.AppendLine($"    pre-shared-key: {Quote(spec.PresharedKey!)}");
        }

        if (settings.Mtu.HasValue)
        {
            builder.AppendLine($"    mtu: {settings.Mtu.Value}");
        }

        if (settings.PersistentKeepalive.HasValue)
        {
            builder.AppendLine($"    persistent-keepalive: {settings.PersistentKeepalive.Value}");
        }

        if (!string.IsNullOrWhiteSpace(settings.Dns))
        {
            builder.AppendLine($"    remote-dns-resolve: true");
            builder.AppendLine($"    dns: [{string.Join(", ", settings.Dns.Split(',').Select(d => Quote(d.Trim())))}]");
        }

        if (!string.IsNullOrWhiteSpace(settings.AllowedIps))
        {
            builder.AppendLine("    allowed-ips: [" + string.Join(", ", settings.AllowedIps
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(v => Quote(v.Trim()))) + "]");
        }

        builder.AppendLine("    udp: true");

        // Полная карта параметров: ничего не теряем молча.
        var effectiveVersion = spec.Settings.Assessment?.EffectiveVersion ?? spec.Settings.Version;
        var values = AwgParameterMap.BuildValues(spec.Settings, effectiveVersion, out var omitted);

        spec.OmittedParameters = omitted;

        if (values.Count > 0)
        {
            builder.AppendLine("    amnezia-wg-option:");

            if (AwgParameterMap.RequiresV3Version(effectiveVersion))
            {
                builder.AppendLine("      version: 3");
            }

            foreach (var (field, value) in values)
            {
                var isString = field is "h1" or "h2" or "h3" or "h4" or "i1" or "i2" or "i3" or "i4" or "i5"
                    or "j1" or "j2" or "j3" or "header-protection-key" or "content-padding-addition";

                builder.AppendLine(isString ? $"      {field}: {Quote(value)}" : $"      {field}: {value}");
            }
        }
    }
    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>Проверка конфигурации встроенным механизмом движка (`-t`).</summary>
    public async Task<(bool Ok, string Output)> ValidateAsync(string configPath, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(BinaryPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("-t");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add(configPath);

        using var process = Process.Start(startInfo);

        if (process == null)
        {
            return (false, "не удалось запустить движок");
        }

        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        output += await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        return (process.ExitCode == 0 && output.Contains("test is successful", StringComparison.OrdinalIgnoreCase), output.Trim());
    }

    public async Task StartAsync(string configPath, CancellationToken cancellationToken = default)
    {
        if (IsRunning)
        {
            return;
        }

        var directory = Path.GetDirectoryName(configPath) ?? Path.GetTempPath();
        var logPath = Path.Combine(directory, "awg-engine.log");

        if (OperatingSystem.IsWindows())
        {
            var windowsStart = new ProcessStartInfo(BinaryPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = directory
            };

            windowsStart.ArgumentList.Add("-f");
            windowsStart.ArgumentList.Add(configPath);

            _process = Process.Start(windowsStart)
                ?? throw new InvalidOperationException("Не удалось запустить AWG-движок");
        }
        else
        {
            // Движок должен переживать завершение CLI: запускаем отдельной сессией через setsid -f.
            var shell = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = directory
            };

            shell.ArgumentList.Add("-c");
            shell.ArgumentList.Add($"exec setsid -f '{BinaryPath}' -f '{configPath}' >> '{logPath}' 2>&1");

            using var launcher = Process.Start(shell)
                ?? throw new InvalidOperationException("Не удалось запустить AWG-движок");

            launcher.WaitForExit(5000);
        }

        await Task.Delay(1200, cancellationToken).ConfigureAwait(false);

        if (!OperatingSystem.IsWindows())
        {
            _detachedPid = FindPid(configPath);

            if (_detachedPid == null)
            {
                throw new InvalidOperationException("AWG-движок не запустился (нет процесса). Журнал: " + logPath);
            }
        }
        else if (_process is { HasExited: true })
        {
            throw new InvalidOperationException($"AWG-движок завершился при старте (код {_process.ExitCode})");
        }

        _log.Info($"awg: движок запущен (pid {ProcessId}), журнал: {logPath}");
    }

    /// <summary>Поиск PID запущенного движка по пути конфигурации.</summary>
    private static int? FindPid(string configPath)
    {
        try
        {
            foreach (var procDirectory in Directory.GetDirectories("/proc"))
            {
                var name = Path.GetFileName(procDirectory);

                if (!int.TryParse(name, out var pid))
                {
                    continue;
                }

                try
                {
                    var cmdline = File.ReadAllText(Path.Combine(procDirectory, "cmdline")).Replace('\0', ' ');

                    if (cmdline.Contains("mihomo", StringComparison.OrdinalIgnoreCase) &&
                        cmdline.Contains(configPath, StringComparison.Ordinal))
                    {
                        return pid;
                    }
                }
                catch
                {
                    // процесс завершился во время чтения
                }
            }
        }
        catch
        {
            // /proc недоступен
        }

        return null;
    }

    public async Task StopAsync()
    {
        if (_detachedPid is { } detached)
        {
            try
            {
                using var kill = Process.Start(new ProcessStartInfo("kill", $"-TERM {detached}") { UseShellExecute = false });
                kill?.WaitForExit(2000);
            }
            catch
            {
                // процесс уже завершён
            }

            _detachedPid = null;
        }

        if (_process is not { } process)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // процесс уже завершён
        }
        finally
        {
            process.Dispose();
            _process = null;
        }
    }
}

/// <summary>Минимальный журнал движка (не зависит от платформы).</summary>
public interface AppLogSink
{
    void Info(string message);

    void Warn(string message);
}
