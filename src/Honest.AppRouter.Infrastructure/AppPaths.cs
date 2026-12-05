namespace Honest.AppRouter.Infrastructure;

/// <summary>Все рабочие каталоги приложения в профиле пользователя.</summary>
public static class AppPaths
{
    public const string ProductName = "HONEST AppRouter";

    public const string VendorFolder = "HONEST";

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        VendorFolder,
        "AppRouter");

    public static string DataDirectory { get; } = Path.Combine(Root, "data");

    public static string LogsDirectory { get; } = Path.Combine(Root, "logs");

    public static string RuntimeDirectory { get; } = Path.Combine(Root, "runtime");

    public static string ReportsDirectory { get; } = Path.Combine(Root, "reports");

    public static string CacheDirectory { get; } = Path.Combine(Root, "cache");

    public static string DatabaseFile { get; } = Path.Combine(DataDirectory, "approuter.json");

    public static string DatabaseBackupFile { get; } = Path.Combine(DataDirectory, "approuter.backup.json");

    /// <summary>Путь к установленному ProxyBridge (стандартный каталог установщика).</summary>
    public static string ProxyBridgeInstallDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ProxyBridge");

    public static void EnsureCreated()
    {
        foreach (var dir in new[] { Root, DataDirectory, LogsDirectory, RuntimeDirectory, ReportsDirectory, CacheDirectory })
        {
            Directory.CreateDirectory(dir);
        }
    }
}
