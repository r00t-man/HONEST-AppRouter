using System;
using System.Collections.Generic;
using System.Linq;

namespace Honest.AppRouter.Core.Multicore;

/// <summary>Семейство протокола VPN-профиля. Только утверждённые владельцем семейства.</summary>
public enum VpnProtocolFamily
{
    /// <summary>VLESS (XHTTP/WS/gRPC/TCP, TLS/REALITY) — движок Xray-core.</summary>
    Vless = 0,

    /// <summary>AmneziaWG — движок AWG (mihomo userspace backend).</summary>
    AmneziaWg = 1,

    /// <summary>Обычный WireGuard — опциональный режим совместимости.</summary>
    WireGuard = 2
}

/// <summary>Поколение AmneziaWG, определённое по набору параметров.</summary>
public enum AmneziaWgVersion
{
    Unknown = 0,
    V1_0 = 10,
    V1_5 = 15,
    V2_0 = 20,
    V3_0 = 30,
    V3_1 = 31
}

/// <summary>Насколько уверенно определена версия.</summary>
public enum AmneziaWgDetection
{
    /// <summary>Набор полей однозначно указывает на поколение.</summary>
    Confirmed = 0,

    /// <summary>Поля совместимы с несколькими поколениями.</summary>
    Ambiguous = 1,

    /// <summary>Определить невозможно, требуется указание пользователем.</summary>
    RequiresUserInput = 2
}

/// <summary>Возможности VPN-движка — то, что он реально умеет в этой сборке.</summary>
public sealed record VpnEngineCapabilities(
    string EngineId,
    string DisplayName,
    IReadOnlyList<VpnProtocolFamily> Protocols,
    IReadOnlyList<AmneziaWgVersion> AmneziaWgVersions,
    bool SupportsUdp,
    bool SupportsIpv6,
    bool RequiresAdministrator,
    string License)
{
    public bool Supports(VpnProtocolFamily family) => Protocols.Contains(family);

    public bool SupportsVersion(AmneziaWgVersion version) => AmneziaWgVersions.Contains(version);
}

/// <summary>Параметры обфускации AmneziaWG (все поколения).</summary>
public sealed class AmneziaWgObfuscation
{
    // AWG 1.0+
    public int? Jc { get; set; }
    public int? Jmin { get; set; }
    public int? Jmax { get; set; }
    public int? S1 { get; set; }
    public int? S2 { get; set; }
    public string? H1 { get; set; }
    public string? H2 { get; set; }
    public string? H3 { get; set; }
    public string? H4 { get; set; }

    // AWG 1.5+
    public int? S3 { get; set; }
    public int? S4 { get; set; }
    public string? I1 { get; set; }
    public string? I2 { get; set; }
    public string? I3 { get; set; }
    public string? I4 { get; set; }
    public string? I5 { get; set; }

    // AWG 1.5 only (удалены в 2.0+)
    public string? J1 { get; set; }
    public string? J2 { get; set; }
    public string? J3 { get; set; }
    public int? Itime { get; set; }

    // AWG 3.0+
    public string? HeaderProtectionKey { get; set; }
    public string? ContentPaddingAddition { get; set; }
    public bool? DisableCookies { get; set; }
    public string? RandomTrailers { get; set; }

    public bool HasV3Fields =>
        !string.IsNullOrWhiteSpace(HeaderProtectionKey)
        || !string.IsNullOrWhiteSpace(ContentPaddingAddition)
        || DisableCookies.HasValue
        || !string.IsNullOrWhiteSpace(RandomTrailers);

    public bool HasV15Fields =>
        S3.HasValue || S4.HasValue
        || !string.IsNullOrWhiteSpace(I1) || !string.IsNullOrWhiteSpace(I2)
        || !string.IsNullOrWhiteSpace(I3) || !string.IsNullOrWhiteSpace(I4)
        || !string.IsNullOrWhiteSpace(I5)
        || !string.IsNullOrWhiteSpace(J1) || !string.IsNullOrWhiteSpace(J2)
        || !string.IsNullOrWhiteSpace(J3) || Itime.HasValue;

    public bool HasV10Fields =>
        Jc.HasValue || Jmin.HasValue || Jmax.HasValue
        || S1.HasValue || S2.HasValue
        || !string.IsNullOrWhiteSpace(H1) || !string.IsNullOrWhiteSpace(H2)
        || !string.IsNullOrWhiteSpace(H3) || !string.IsNullOrWhiteSpace(H4);

    public int CountV3OnlyFields()
    {
        var count = 0;

        if (!string.IsNullOrWhiteSpace(HeaderProtectionKey)) count++;
        if (!string.IsNullOrWhiteSpace(ContentPaddingAddition)) count++;
        if (DisableCookies.HasValue) count++;
        if (!string.IsNullOrWhiteSpace(RandomTrailers)) count++;

        return count;
    }
}

/// <summary>Настройки AWG-профиля (без хранения приватных ключей в открытом виде).</summary>
public sealed class AmneziaWgProfileSettings
{
    public string? Server { get; set; }
    public int Port { get; set; }
    public string? Address { get; set; }
    public string? Dns { get; set; }
    public int? Mtu { get; set; }
    public int? ListenPort { get; set; }
    public string? AllowedIps { get; set; }
    public int? PersistentKeepalive { get; set; }

    /// <summary>Ссылка на секрет в хранилище (DPAPI / файл 0600), не сам ключ.</summary>
    public string? PrivateKeyReference { get; set; }
    public string? PublicKey { get; set; }
    public string? PresharedKeyReference { get; set; }

    public AmneziaWgObfuscation Obfuscation { get; set; } = new();

    /// <summary>Результат консервативной оценки версии (evidence + статус).</summary>
    public AwgVersionAssessment? Assessment { get; set; }

    /// <summary>Признак тестового профиля (синтетическая конфигурация), не рабочий VPN.</summary>
    public bool IsTestFixture { get; set; }

    public int PeerCount { get; set; } = 1;

    public AmneziaWgVersion Version { get; set; } = AmneziaWgVersion.Unknown;
    public AmneziaWgDetection Detection { get; set; } = AmneziaWgDetection.RequiresUserInput;
    public string? DetectionNote { get; set; }

    /// <summary>Неисполняемые директивы (PostUp/PostDown/PreUp/PreDown) — храним, но никогда не выполняем.</summary>
    public List<string> BlockedDirectives { get; } = new();

    /// <summary>Поля, которых нет в модели (сохраняются для повторного экспорта).</summary>
    public Dictionary<string, string> UnknownFields { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Результат проверки совместимости профиля с выбранным движком.</summary>
public sealed record AmneziaWgCompatibility(
    bool IsSupported,
    string Reason,
    IReadOnlyList<string> BlockingFields,
    IReadOnlyList<string> Warnings);

/// <summary>Правила совместимости профиля и возможностей движка.</summary>
public static class AmneziaWgCompatibilityChecker
{
    public static AmneziaWgCompatibility Check(
        AmneziaWgProfileSettings settings,
        VpnEngineCapabilities engine)
    {
        var blocking = new List<string>();
        var warnings = new List<string>();

        if (settings.Assessment is { IsBlocking: true } blocked)
        {
            blocking.AddRange(blocked.Evidence.DefaultIfEmpty("параметры несовместимы"));

            return new AmneziaWgCompatibility(false,
                blocked.Status == AwgVersionStatus.ConflictingParameters
                    ? "Конфликтующие параметры конфигурации"
                    : "Поколение AmneziaWG не поддерживается",
                blocking, warnings);
        }

        if (settings.Version == AmneziaWgVersion.Unknown)
        {
            warnings.Add("поколение AmneziaWG не определено — профиль трактуется как обычный WireGuard");

            return upstreamEngineSupportsWireGuard(engine)
                ? new AmneziaWgCompatibility(true, "Обычный WireGuard (поколение AWG не определено)", blocking, warnings)
                : new AmneziaWgCompatibility(false, "Движок не поддерживает WireGuard", blocking, warnings);
        }

        if (settings.Assessment is { CanRunWithoutConfirmation: false } && settings.Detection != AmneziaWgDetection.Confirmed)
        {
            warnings.Add("версия определена неуверенно (" + (settings.Assessment?.Status.ToString() ?? "?") +
                         ") — подтвердите поколение перед реальными испытаниями");
        }

        if (!engine.SupportsVersion(settings.Version))
        {
            blocking.Add($"движок {engine.DisplayName} не поддерживает AWG {FormatVersion(settings.Version)}");
        }

        var obfuscation = settings.Obfuscation;

        if (settings.Version <= AmneziaWgVersion.V1_5 && obfuscation.HasV3Fields)
        {
            warnings.Add("в конфигурации есть поля AWG 3.x при заявленном поколении 1.x — вероятно, версия определена неверно");
        }

        if (settings.Version >= AmneziaWgVersion.V2_0 &&
            (obfuscation.J1 != null || obfuscation.J2 != null || obfuscation.J3 != null || obfuscation.Itime.HasValue))
        {
            warnings.Add("поля j1/j2/j3/itime относятся к AWG 1.5 и игнорируются в 2.0+");
        }

        if (settings.Version <= AmneziaWgVersion.V2_0 && obfuscation.CountV3OnlyFields() > 0)
        {
            warnings.Add("в конфигурации присутствуют поля AWG 3.x");
        }

        foreach (var directive in settings.BlockedDirectives)
        {
            warnings.Add("директива не выполняется из соображений безопасности: " + directive);
        }

        var reason = blocking.Count == 0
            ? $"Совместимо: AWG {FormatVersion(settings.Version)} на движке {engine.DisplayName}"
            : string.Join("; ", blocking);

        return new AmneziaWgCompatibility(blocking.Count == 0, reason, blocking, warnings);
    }

    private static bool upstreamEngineSupportsWireGuard(VpnEngineCapabilities engine)
    {
        return engine.Protocols.Contains(VpnProtocolFamily.WireGuard);
    }

    public static string FormatVersion(AmneziaWgVersion version) => version switch
    {
        AmneziaWgVersion.V1_0 => "1.0",
        AmneziaWgVersion.V1_5 => "1.5",
        AmneziaWgVersion.V2_0 => "2.0",
        AmneziaWgVersion.V3_0 => "3.0",
        AmneziaWgVersion.V3_1 => "3.1",
        _ => "не определена"
    };
}
