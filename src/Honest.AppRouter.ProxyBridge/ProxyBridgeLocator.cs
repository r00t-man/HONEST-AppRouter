using Honest.AppRouter.Infrastructure;

namespace Honest.AppRouter.ProxyBridge;

/// <summary>
/// Поиск установленного ProxyBridge (CLI и ядро). Приложение не устанавливает и не подменяет
/// компонент — используется то, что установлено официальным установщиком либо положено в vendor.
/// </summary>
public static class ProxyBridgeLocator
{
    public const string CliFileName = "ProxyBridge_CLI.exe";

    public const string CoreFileName = "ProxyBridgeCore.dll";

    public static IEnumerable<string> CandidateDirectories(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var dir = File.Exists(configuredPath) ? Path.GetDirectoryName(configuredPath)! : configuredPath;
            if (Directory.Exists(dir))
            {
                yield return dir;
            }
        }

        yield return AppPaths.ProxyBridgeInstallDirectory;

        var baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "proxybridge");
        yield return Path.Combine(baseDir, "vendor", "proxybridge");

        yield return Path.GetFullPath(Path.Combine(
            baseDir, "..", "..", "..", "..", "..", "..", "vendor", "proxybridge"));
    }

    public static string? FindCli(string? configuredPath) =>
        CandidateDirectories(configuredPath)
            .Select(dir => Path.Combine(dir, CliFileName))
            .FirstOrDefault(File.Exists);

    public static string? FindCore(string? configuredPath) =>
        CandidateDirectories(configuredPath)
            .Select(dir => Path.Combine(dir, CoreFileName))
            .FirstOrDefault(File.Exists);

    /// <summary>Каталог установки, если найден (для диагностики).</summary>
    public static string? InstalledDirectory =>
        Directory.Exists(AppPaths.ProxyBridgeInstallDirectory) ? AppPaths.ProxyBridgeInstallDirectory : null;

    /// <summary>Наличие WinDivert рядом с CLI — обязательное условие перехвата.</summary>
    public static bool HasWinDivert(string cliPath)
    {
        var dir = Path.GetDirectoryName(cliPath);
        return dir != null &&
               File.Exists(Path.Combine(dir, "WinDivert.dll")) &&
               (File.Exists(Path.Combine(dir, "WinDivert64.sys")) || File.Exists(Path.Combine(dir, "WinDivert.sys")));
    }
}
