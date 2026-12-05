using System.Diagnostics;

namespace Honest.AppRouter.Xray;

/// <summary>Поиск исполняемого файла Xray-core и определение версии.</summary>
public static class XrayLocator
{
    private static string? _cachedPath;
    private static string? _cachedVersion;

    /// <summary>Кандидаты в порядке приоритета: настройка, каталог приложения, vendor, PATH.</summary>
    public static IEnumerable<string> Candidates(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
        {
            yield return configuredPath;
        }

        var baseDir = AppContext.BaseDirectory;

        yield return Path.Combine(baseDir, "xray", "xray.exe");
        yield return Path.Combine(baseDir, "vendor", "xray", "xray.exe");
        yield return Path.Combine(baseDir, "xray.exe");

        // Рядом с репозиторием (режим разработки): bin/Debug/net8.0-windows → корень репозитория.
        var dev = Path.GetFullPath(Path.Combine(
            baseDir, "..", "..", "..", "..", "..", "..", "vendor", "xray", "xray.exe"));
        yield return dev;

        foreach (var pathEntry in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                 .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(pathEntry.Trim(), "xray.exe");
            }
            catch
            {
                continue;
            }

            yield return candidate;
        }
    }

    public static string? Find(string? configuredPath, bool refresh = false)
    {
        if (!refresh && _cachedPath != null && File.Exists(_cachedPath))
        {
            return _cachedPath;
        }

        foreach (var candidate in Candidates(configuredPath))
        {
            if (File.Exists(candidate))
            {
                _cachedPath = candidate;
                return candidate;
            }
        }

        return null;
    }

    public static async Task<string?> GetVersionAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        if (_cachedVersion != null)
        {
            return _cachedVersion;
        }

        var result = await Infrastructure.ProcessRunner
            .RunAsync(executablePath, new[] { "version" }, 8000, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!result.Success)
        {
            return null;
        }

        // Первая строка вида: Xray 25.9.11 (Xray, Penetrates Everything.)
        var firstLine = result.StandardOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim();

        if (!string.IsNullOrWhiteSpace(firstLine))
        {
            var version = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
            _cachedVersion = version ?? firstLine;
            return _cachedVersion;
        }

        return null;
    }

    public static void ResetCache()
    {
        _cachedPath = null;
        _cachedVersion = null;
    }

    /// <summary>Проверка, что файл действительно исполняемый PE-файл.</summary>
    public static bool LooksLikeXray(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var info = new FileInfo(path);
            if (info.Length < 1024 * 1024) return false; // настоящий xray весит десятки МБ

            using var stream = File.OpenRead(path);
            var header = new byte[2];
            return stream.Read(header, 0, 2) == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Версия процесса, если он запущен (для футера).</summary>
    public static string? GetRunningProcessVersion()
    {
        try
        {
            var process = Process.GetProcessesByName("xray").FirstOrDefault();
            return process?.MainModule?.FileVersionInfo.FileVersion;
        }
        catch
        {
            return null;
        }
    }
}
