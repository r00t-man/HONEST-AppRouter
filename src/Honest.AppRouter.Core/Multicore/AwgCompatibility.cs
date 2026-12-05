using System;
using System.Collections.Generic;
using System.Linq;

namespace Honest.AppRouter.Core.Multicore;

/// <summary>
/// Точная карта соответствия нативных параметров AmneziaWG и полей mihomo
/// (источник: MetaCubeX/mihomo v1.19.34, adapter/outbound/wireguard.go, struct AmneziaWGOption).
/// </summary>
public sealed record AwgParameter(
    string ConfField,
    string MihomoField,
    AmneziaWgVersion MinimumVersion,
    bool RequiresV3Implementation,
    bool V15Only,
    string Note);

public static class AwgParameterMap
{
    /// <summary>Полная таблица соответствия. Порядок полей = порядок вывода в YAML.</summary>
    public static IReadOnlyList<AwgParameter> All { get; } = new[]
    {
        new AwgParameter("Jc", "jc", AmneziaWgVersion.V1_0, false, false, "v1.0+"),
        new AwgParameter("Jmin", "jmin", AmneziaWgVersion.V1_0, false, false, "v1.0+"),
        new AwgParameter("Jmax", "jmax", AmneziaWgVersion.V1_0, false, false, "v1.0+"),
        new AwgParameter("S1", "s1", AmneziaWgVersion.V1_0, false, false, "v1.0+"),
        new AwgParameter("S2", "s2", AmneziaWgVersion.V1_0, false, false, "v1.0+"),
        new AwgParameter("S3", "s3", AmneziaWgVersion.V1_5, false, false, "v1.5+"),
        new AwgParameter("S4", "s4", AmneziaWgVersion.V1_5, false, false, "v1.5+"),
        new AwgParameter("H1", "h1", AmneziaWgVersion.V1_0, false, false, "uint32; диапазоны в v2+"),
        new AwgParameter("H2", "h2", AmneziaWgVersion.V1_0, false, false, "uint32; диапазоны в v2+"),
        new AwgParameter("H3", "h3", AmneziaWgVersion.V1_0, false, false, "uint32; диапазоны в v2+"),
        new AwgParameter("H4", "h4", AmneziaWgVersion.V1_0, false, false, "uint32; диапазоны в v2+"),
        new AwgParameter("I1", "i1", AmneziaWgVersion.V1_5, false, false, "v1.5+"),
        new AwgParameter("I2", "i2", AmneziaWgVersion.V1_5, false, false, "v1.5+"),
        new AwgParameter("I3", "i3", AmneziaWgVersion.V1_5, false, false, "v1.5+"),
        new AwgParameter("I4", "i4", AmneziaWgVersion.V1_5, false, false, "v1.5+"),
        new AwgParameter("I5", "i5", AmneziaWgVersion.V1_5, false, false, "v1.5+"),
        new AwgParameter("J1", "j1", AmneziaWgVersion.V1_5, false, true, "только v1.5; в v2+ удалено"),
        new AwgParameter("J2", "j2", AmneziaWgVersion.V1_5, false, true, "только v1.5"),
        new AwgParameter("J3", "j3", AmneziaWgVersion.V1_5, false, true, "только v1.5"),
        new AwgParameter("Itime", "itime", AmneziaWgVersion.V1_5, false, true, "только v1.5"),
        new AwgParameter("HeaderProtectionKey", "header-protection-key", AmneziaWgVersion.V3_0, true, false, "v3+, требует version=3"),
        new AwgParameter("ContentPaddingAddition", "content-padding-addition", AmneziaWgVersion.V3_0, true, false, "v3+, требует version=3"),
        new AwgParameter("RandomTrailers", "random-trailers", AmneziaWgVersion.V3_1, true, false, "v3.1+"),
        new AwgParameter("DisableCookies", "disable-cookies", AmneziaWgVersion.V3_1, true, false, "v3.1+")
    };

    /// <summary>Значения для вывода в amnezia-wg-option (пустые/неподдерживаемые опускаются).</summary>
    public static List<(string MihomoField, string Value)> BuildValues(
        AmneziaWgProfileSettings settings,
        AmneziaWgVersion effectiveVersion,
        out List<string> omitted)
    {
        omitted = new List<string>();
        var omittedList = new List<string>();
        var result = new List<(string, string)>();
        var obfuscation = settings.Obfuscation;

        void Add(string field, string? value, AwgParameter parameter)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (parameter.V15Only && effectiveVersion >= AmneziaWgVersion.V2_0)
            {
                // Поле не поддерживается выбранным поколением: не теряем молча — сообщаем.
                omittedList.Add($"{parameter.ConfField} (удалён в AWG {AmneziaWgCompatibilityChecker.FormatVersion(effectiveVersion)})");
                return;
            }

            if (effectiveVersion < parameter.MinimumVersion)
            {
                omittedList.Add($"{parameter.ConfField} (требует AWG {AmneziaWgCompatibilityChecker.FormatVersion(parameter.MinimumVersion)})");
                return;
            }

            result.Add((field, value!));
        }

        Add("jc", obfuscation.Jc?.ToString(), Find("Jc"));
        Add("jmin", obfuscation.Jmin?.ToString(), Find("Jmin"));
        Add("jmax", obfuscation.Jmax?.ToString(), Find("Jmax"));
        Add("s1", obfuscation.S1?.ToString(), Find("S1"));
        Add("s2", obfuscation.S2?.ToString(), Find("S2"));
        Add("s3", obfuscation.S3?.ToString(), Find("S3"));
        Add("s4", obfuscation.S4?.ToString(), Find("S4"));
        Add("h1", obfuscation.H1, Find("H1"));
        Add("h2", obfuscation.H2, Find("H2"));
        Add("h3", obfuscation.H3, Find("H3"));
        Add("h4", obfuscation.H4, Find("H4"));
        Add("i1", obfuscation.I1, Find("I1"));
        Add("i2", obfuscation.I2, Find("I2"));
        Add("i3", obfuscation.I3, Find("I3"));
        Add("i4", obfuscation.I4, Find("I4"));
        Add("i5", obfuscation.I5, Find("I5"));
        Add("j1", obfuscation.J1, Find("J1"));
        Add("j2", obfuscation.J2, Find("J2"));
        Add("j3", obfuscation.J3, Find("J3"));
        Add("itime", obfuscation.Itime?.ToString(), Find("Itime"));
        Add("header-protection-key", obfuscation.HeaderProtectionKey, Find("HeaderProtectionKey"));
        Add("content-padding-addition", obfuscation.ContentPaddingAddition, Find("ContentPaddingAddition"));

        if (obfuscation.RandomTrailers != null)
        {
            var parsed = bool.TryParse(obfuscation.RandomTrailers, out var flag) && flag;

            if (parsed && effectiveVersion >= AmneziaWgVersion.V3_1)
            {
                result.Add(("random-trailers", "true"));
            }
            else if (parsed)
            {
                omittedList.Add("RandomTrailers (требует AWG 3.1)");
            }
        }

        if (obfuscation.DisableCookies == true)
        {
            if (effectiveVersion >= AmneziaWgVersion.V3_1)
            {
                result.Add(("disable-cookies", "true"));
            }
            else
            {
                omittedList.Add("DisableCookies (требует AWG 3.1)");
            }
        }

        omitted = omittedList;
        return result;
    }

    private static AwgParameter Find(string confField) =>
        All.First(p => string.Equals(p.ConfField, confField, StringComparison.OrdinalIgnoreCase));

    /// <summary>Требуется ли поле `version: 3` (v3-реализация в mihomo).</summary>
    public static bool RequiresV3Version(AmneziaWgVersion version) => version >= AmneziaWgVersion.V3_0;
}

/// <summary>Единый результат проверки допуска профиля к запуску.</summary>
public sealed record AwgRunEligibility(
    bool Allowed,
    bool RequiresConfirmation,
    AwgProfileState State,
    string Reason,
    IReadOnlyList<string> Checks)
{
    public static AwgRunEligibility Block(AwgProfileState state, string reason, IEnumerable<string> checks) =>
        new(false, false, state, reason, checks.ToList());
}

/// <summary>Состояния AWG-профиля (единая модель для CLI, TUI и WPF).</summary>
public enum AwgProfileState
{
    Imported = 0,
    RequiresConfirmation = 1,
    ConfigurationInvalid = 2,
    UnsupportedVersion = 3,
    EngineMissing = 4,
    EngineStopped = 5,
    ListenerReady = 6,
    Connecting = 7,
    HandshakeConfirmed = 8,
    TunnelVerified = 9,
    Unreachable = 10,
    Degraded = 11
}

/// <summary>
/// Централизованный валидатор допуска к запуску. Используется CLI, TUI, WPF, генератором
/// конфигурации и будущим failover — правила допуска не дублируются в компонентах.
/// </summary>
public static class AwgRunEligibilityValidator
{
    public static AwgRunEligibility Check(
        AmneziaWgProfileSettings settings,
        VpnEngineCapabilities engine,
        bool engineInstalled = true,
        string? privateKey = null,
        string? presharedKey = null)
    {
        var checks = new List<string>();

        // 1. Оценка версии
        var assessment = settings.Assessment ?? AmneziaWgVersionDetector.Detect(settings.Obfuscation);

        if (assessment.Status == AwgVersionStatus.ConflictingParameters)
        {
            checks.Add("конфликт параметров: " + string.Join("; ", assessment.Evidence));
            return AwgRunEligibility.Block(AwgProfileState.ConfigurationInvalid, "Конфликтующие параметры AWG", checks);
        }

        if (assessment.Status == AwgVersionStatus.Confirmed || assessment.Status == AwgVersionStatus.UserSpecified)
        {
            checks.Add($"версия {AmneziaWgCompatibilityChecker.FormatVersion(assessment.EffectiveVersion)} ({assessment.Status})");
        }
        else
        {
            checks.Add($"версия не подтверждена ({assessment.Status}, {Math.Round(assessment.Confidence * 100)}%)");
        }

        // 2. Поддержка версии движком
        if (assessment.EffectiveVersion != AmneziaWgVersion.Unknown &&
            !engine.SupportsVersion(assessment.EffectiveVersion))
        {
            checks.Add($"{engine.DisplayName} не поддерживает AWG {AmneziaWgCompatibilityChecker.FormatVersion(assessment.EffectiveVersion)}");

            return AwgRunEligibility.Block(AwgProfileState.UnsupportedVersion, "Поколение AWG не поддерживается движком", checks);
        }

        // 3. Наличие движка
        if (!engineInstalled)
        {
            checks.Add($"движок {engine.DisplayName} не найден");
            return AwgRunEligibility.Block(AwgProfileState.EngineMissing, "AWG-движок не установлен", checks);
        }

        // 4. Ключи
        if (!string.IsNullOrWhiteSpace(privateKey) && !WireGuardKey.IsValid(privateKey!))
        {
            checks.Add("PrivateKey имеет неверный формат или длину");
            return AwgRunEligibility.Block(AwgProfileState.ConfigurationInvalid, "Некорректный PrivateKey", checks);
        }

        if (!string.IsNullOrWhiteSpace(presharedKey) && !WireGuardKey.IsValid(presharedKey!))
        {
            checks.Add("PresharedKey имеет неверный формат или длину");
            return AwgRunEligibility.Block(AwgProfileState.ConfigurationInvalid, "Некорректный PresharedKey", checks);
        }

        checks.Add("ключи проверены");

        // 5. Многопировые конфигурации движок не поддерживает
        if (settings.PeerCount > 1)
        {
            checks.Add($"секций [Peer]: {settings.PeerCount} — движок обслуживает один peer");

            return AwgRunEligibility.Block(AwgProfileState.ConfigurationInvalid,
                "Несколько peers не поддерживаются: не отбрасываем их молча", checks);
        }

        // 6. Что будет опущено при генерации
        var values = AwgParameterMap.BuildValues(settings, assessment.EffectiveVersion, out var omitted);

        if (omitted.Count > 0)
        {
            checks.Add("не передаётся в движок: " + string.Join(", ", omitted));
        }

        if (values.Count == 0 && settings.Obfuscation.HasV10Fields == false)
        {
            checks.Add("поля обфускации отсутствуют — профиль будет запущен как обычный WireGuard");
        }

        // 7. Требуется подтверждение версии
        if (!assessment.CanRunWithoutConfirmation)
        {
            return new AwgRunEligibility(false, true, AwgProfileState.RequiresConfirmation,
                "Требуется подтверждение поколения AWG", checks);
        }

        checks.Add("допуск разрешён");
        return new AwgRunEligibility(true, false, AwgProfileState.Imported, "Профиль готов к запуску", checks);
    }
}

/// <summary>Проверка ключей WireGuard: Base64 и 32 байта после декодирования.</summary>
public static class WireGuardKey
{
    public static bool IsValid(string value)
    {
        var trimmed = value.Trim();

        if (trimmed.Length is < 42 or > 45)
        {
            return false;
        }

        try
        {
            var bytes = Convert.FromBase64String(trimmed);
            return bytes.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Длина секрета без раскрытия значения (для диагностики).</summary>
    public static int DecodedLength(string value)
    {
        try
        {
            return Convert.FromBase64String(value.Trim()).Length;
        }
        catch (FormatException)
        {
            return -1;
        }
    }
}
