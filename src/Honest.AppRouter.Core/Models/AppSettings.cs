namespace Honest.AppRouter.Core.Models;

/// <summary>Настройки приложения. Секретов не содержит — только политики и пути.</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "ru";

    public bool StartMinimized { get; set; }

    public bool AutostartWithWindows { get; set; }

    public bool MinimizeToTrayOnClose { get; set; } = true;

    public bool ConfirmExitWithActiveRouting { get; set; } = true;

    public string Theme { get; set; } = "dark-violet";

    public string Density { get; set; } = "default";

    public string SidebarState { get; set; } = "expanded";

    // --- Сетевое ядро ---
    public string XrayExecutablePath { get; set; } = string.Empty;

    public string XrayVersionPinned { get; set; } = "v25.9.11";

    public string ProxyBridgeExecutablePath { get; set; } = string.Empty;

    public bool PreferSingleXrayInstance { get; set; } = true;

    public int XrayApiPort { get; set; }

    // --- Политики ---
    public FailurePolicy DefaultFailurePolicy { get; set; } = FailurePolicy.Block;

    public bool AllowDirectFallback { get; set; }

    public bool RouteDnsThroughProxy { get; set; } = true;

    public bool BlockQuicUdpWhenUnsupported { get; set; }

    public bool RouteLocalNetworks { get; set; }

    public bool KillSwitchRequested { get; set; }

    // --- Проверки ---
    public int HealthCheckIntervalSeconds { get; set; } = 60;

    public int HealthCheckTimeoutSeconds { get; set; } = 15;

    public string ExternalIpEndpoint { get; set; } = "https://api.ipify.org";

    // --- Журналы ---
    public string LogLevel { get; set; } = "Info";

    public int LogMaxFileSizeMb { get; set; } = 8;

    public int LogRetentionFiles { get; set; } = 5;

    public bool LogToDisk { get; set; } = true;

    // --- Подписки ---
    public int SubscriptionUpdateMinutes { get; set; } = 360;

    public bool SubscriptionKeepPreviousOnError { get; set; } = true;

    // --- Приватность ---
    public bool TelemetryEnabled { get; set; }

    public bool ScrubSecretsFromReports { get; set; } = true;

    public bool HideSecretsInUi { get; set; } = true;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
