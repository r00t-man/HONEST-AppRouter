using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Honest.AppRouter.Core.Multicore;

/// <summary>Результат разбора .conf AmneziaWG.</summary>
public sealed class AmneziaWgParseResult
{
    public bool Success { get; set; }
    public AmneziaWgProfileSettings? Settings { get; init; }
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();

    public static AmneziaWgParseResult Fail(string error)
    {
        var result = new AmneziaWgParseResult { Success = false };
        result.Errors.Add(error);
        return result;
    }
}

/// <summary>
/// Разбор нативных конфигураций AmneziaWG (.conf). Секреты не попадают в модель — только ссылки.
/// Директивы PostUp/PostDown/PreUp/PreDown сохраняются как данные и НИКОГДА не выполняются.
/// Значения с переводами строк и YAML-спецсимволами отклоняются, чтобы исключить инъекцию
/// директив в генерируемый конфиг движка.
/// </summary>
public static class AmneziaWgConfParser
{
    private static readonly string[] ForbiddenDirectives = { "PostUp", "PostDown", "PreUp", "PreDown" };

    private static readonly Regex Base64KeyPattern = new("^[A-Za-z0-9+/]{42,44}=?$", RegexOptions.Compiled);

    private static readonly string[] KnownInterfaceKeys =
    {
        "privatekey", "address", "dns", "mtu", "listenport"
    };

    private static readonly string[] KnownPeerKeys =
    {
        "publickey", "presharedkey", "endpoint", "allowedips", "persistentkeepalive"
    };

    private static readonly string[] ObfuscationKeys =
    {
        "jc", "jmin", "jmax", "s1", "s2", "s3", "s4", "h1", "h2", "h3", "h4",
        "i1", "i2", "i3", "i4", "i5", "j1", "j2", "j3", "itime",
        "headerprotectionkey", "contentpaddingaddition", "disablecookies", "randomtrailers"
    };

    public static AmneziaWgParseResult Parse(string text, AmneziaWgVersion? userSelectedVersion = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AmneziaWgParseResult.Fail("Пустая конфигурация");
        }

        // BOM и переводы строк нормализуются до разбора.
        text = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');

        var settings = new AmneziaWgProfileSettings();
        var result = new AmneziaWgParseResult { Success = true, Settings = settings };
        var section = string.Empty;
        var peerCount = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? privateKey = null;
        string? presharedKey = null;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();

            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim().ToLowerInvariant();

                if (section == "peer")
                {
                    peerCount++;
                }

                continue;
            }

            var separator = line.IndexOf('=');

            if (separator <= 0)
            {
                settings.UnknownFields[line] = string.Empty;
                continue;
            }

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            var keyLower = key.ToLowerInvariant();

            if (ForbiddenDirectives.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                // сохраняем как неисполняемые данные, но не пробрасываем в движок
                settings.BlockedDirectives.Add($"{key} = {value}");
                result.Warnings.Add($"Директива {key} не будет выполнена (безопасность)");
                continue;
            }

            if (ContainsControlCharacters(value))
            {
                result.Errors.Add($"Значение параметра {key} содержит недопустимые управляющие символы");
                continue;
            }

            if (!seen.Add($"{section}:{keyLower}"))
            {
                result.Warnings.Add($"Повторяющийся параметр {key} в [{section}] — используется последнее значение");
            }

            switch (section)
            {
                case "interface":
                    ApplyInterface(settings, key, value, ref privateKey, result);
                    break;

                case "peer":
                    // Несколько peer'ов backend не обслуживает — не отбрасываем их молча.
                    if (peerCount > 1)
                    {
                        break;
                    }

                    ApplyPeer(settings, key, value, ref presharedKey, result);
                    break;

                default:
                    settings.UnknownFields[key] = value;

                    if (keyLower is "interface" or "peer")
                    {
                        result.Errors.Add("Параметр вне ожидаемой секции: " + key);
                    }

                    break;
            }
        }

        ValidateInterface(settings, privateKey, result);

        settings.PeerCount = peerCount;

        if (peerCount == 0)
        {
            result.Errors.Add("Не найдена секция [Peer]");
        }
        else if (peerCount > 1)
        {
            result.Errors.Add($"Найдено секций [Peer]: {peerCount}. Движок обслуживает один peer — " +
                              "профиль не запускается, чтобы не отбрасывать конфигурации молча");
        }

        if (settings.PublicKey != null && !LooksLikeKey(settings.PublicKey))
        {
            result.Errors.Add("PublicKey не похож на валидный Base64-ключ WireGuard");
        }

        if (privateKey != null && !LooksLikeKey(privateKey))
        {
            result.Errors.Add("PrivateKey не похож на валидный Base64-ключ WireGuard");
        }

        if (presharedKey != null && !LooksLikeKey(presharedKey))
        {
            result.Errors.Add("PresharedKey не похож на валидный Base64-ключ WireGuard");
        }

        settings.PrivateKeyReference = privateKey == null ? null : SecretReference("private-key", privateKey);
        settings.PresharedKeyReference = presharedKey == null ? null : SecretReference("preshared-key", presharedKey);

        if (result.Errors.Count > 0)
        {
            result.Success = false;
            return result;
        }

        var assessment = AmneziaWgVersionDetector.Detect(settings.Obfuscation, userSelectedVersion);
        settings.Assessment = assessment;
        settings.Version = assessment.EffectiveVersion;
        settings.Detection = assessment.Status switch
        {
            AwgVersionStatus.Confirmed => AmneziaWgDetection.Confirmed,
            AwgVersionStatus.UserSpecified => AmneziaWgDetection.Confirmed,
            AwgVersionStatus.Probable => AmneziaWgDetection.Ambiguous,
            _ => AmneziaWgDetection.RequiresUserInput
        };
        settings.DetectionNote = string.Join(". ", assessment.Evidence);

        foreach (var evidence in assessment.Evidence)
        {
            result.Warnings.Add(evidence);
        }

        if (assessment.Status == AwgVersionStatus.Unsupported)
        {
            result.Warnings.Add("Поля обфускации отсутствуют: профиль будет обработан как обычный WireGuard");
        }

        if (assessment.IsBlocking)
        {
            result.Warnings.Add("Параметры несовместимы: " + string.Join("; ", assessment.Evidence));
        }

        result.Success = result.Errors.Count == 0;
        return result;
    }

    private static void ValidateInterface(AmneziaWgProfileSettings settings, string? privateKey, AmneziaWgParseResult result)
    {
        if (string.IsNullOrWhiteSpace(privateKey))
        {
            result.Errors.Add("Не найден PrivateKey в секции [Interface]");
        }

        if (string.IsNullOrWhiteSpace(settings.Server))
        {
            result.Errors.Add("Не найден Endpoint сервера (секция [Peer])");
        }

        if (settings.Port is <= 0 or > 65535)
        {
            result.Errors.Add("Некорректный порт в Endpoint");
        }

        if (string.IsNullOrWhiteSpace(settings.Address))
        {
            result.Errors.Add("Не найден Address в секции [Interface]");
        }

        if (settings.Mtu is < 576 or > 65535)
        {
            result.Errors.Add("MTU вне допустимого диапазона (576…65535)");
        }
    }

    private static void ApplyInterface(
        AmneziaWgProfileSettings settings,
        string key,
        string value,
        ref string? privateKey,
        AmneziaWgParseResult result)
    {
        switch (key.ToLowerInvariant())
        {
            case "privatekey":
                privateKey = value;
                break;
            case "address":
                settings.Address = value;
                break;
            case "dns":
                settings.Dns = value;
                break;
            case "mtu":
                settings.Mtu = ParseInt(value, key, result);
                break;
            case "listenport":
                settings.ListenPort = ParseInt(value, key, result);
                break;
            default:
                if (!ApplyObfuscation(settings.Obfuscation, key, value))
                {
                    settings.UnknownFields[key] = value;
                }

                break;
        }
    }

    private static void ApplyPeer(
        AmneziaWgProfileSettings settings,
        string key,
        string value,
        ref string? presharedKey,
        AmneziaWgParseResult result)
    {
        switch (key.ToLowerInvariant())
        {
            case "publickey":
                settings.PublicKey = value;
                break;
            case "presharedkey":
                presharedKey = value;
                break;
            case "endpoint":
                SplitEndpoint(value, settings, result);
                break;
            case "allowedips":
                settings.AllowedIps = value;
                break;
            case "persistentkeepalive":
                settings.PersistentKeepalive = ParseInt(value, key, result);
                break;
            default:
                if (!ApplyObfuscation(settings.Obfuscation, key, value))
                {
                    settings.UnknownFields[key] = value;
                }

                break;
        }
    }

    /// <summary>Возвращает true, если параметр относится к обфускации AmneziaWG.</summary>
    private static bool ApplyObfuscation(AmneziaWgObfuscation target, string key, string value)
    {
        switch (key.ToLowerInvariant())
        {
            case "jc": target.Jc = ParseIntLoose(value); return true;
            case "jmin": target.Jmin = ParseIntLoose(value); return true;
            case "jmax": target.Jmax = ParseIntLoose(value); return true;
            case "s1": target.S1 = ParseIntLoose(value); return true;
            case "s2": target.S2 = ParseIntLoose(value); return true;
            case "s3": target.S3 = ParseIntLoose(value); return true;
            case "s4": target.S4 = ParseIntLoose(value); return true;
            case "h1": target.H1 = value; return true;
            case "h2": target.H2 = value; return true;
            case "h3": target.H3 = value; return true;
            case "h4": target.H4 = value; return true;
            case "i1": target.I1 = value; return true;
            case "i2": target.I2 = value; return true;
            case "i3": target.I3 = value; return true;
            case "i4": target.I4 = value; return true;
            case "i5": target.I5 = value; return true;
            case "j1": target.J1 = value; return true;
            case "j2": target.J2 = value; return true;
            case "j3": target.J3 = value; return true;
            case "itime": target.Itime = ParseIntLoose(value); return true;
            case "headerprotectionkey": target.HeaderProtectionKey = value; return true;
            case "contentpaddingaddition": target.ContentPaddingAddition = value; return true;
            case "disablecookies": target.DisableCookies = ParseBoolLoose(value); return true;
            case "randomtrailers": target.RandomTrailers = value; return true;
            default: return false;
        }
    }

    private static void SplitEndpoint(string value, AmneziaWgProfileSettings settings, AmneziaWgParseResult result)
    {
        var trimmed = value.Trim().Trim('"');

        // [IPv6]:port
        if (trimmed.StartsWith('['))
        {
            var closing = trimmed.IndexOf(']');

            if (closing > 0)
            {
                var host = trimmed[1..closing];
                var rest = trimmed[(closing + 1)..];

                if (rest.StartsWith(':') && int.TryParse(rest[1..], out var port))
                {
                    settings.Server = host;
                    settings.Port = port;
                    return;
                }
            }

            result.Errors.Add("Некорректный IPv6-Endpoint (ожидается [адрес]:порт)");
            return;
        }

        var lastColon = trimmed.LastIndexOf(':');

        if (lastColon > 0 && int.TryParse(trimmed[(lastColon + 1)..], out var simplePort))
        {
            settings.Server = trimmed[..lastColon];
            settings.Port = simplePort;
            return;
        }

        // Домен без порта — допустимо, порт по умолчанию 51820.
        settings.Server = trimmed;
        settings.Port = 51820;
        result.Warnings.Add("Порт не указан в Endpoint — используется 51820");
    }

    private static bool LooksLikeKey(string value) => WireGuardKey.IsValid(value);

    private static bool ContainsControlCharacters(string value) =>
        value.Any(c => c < ' ' && c != '\t');

    private static int? ParseInt(string value, string key, AmneziaWgParseResult result)
    {
        if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        result.Errors.Add($"Параметр {key} не является целым числом: «{value}»");
        return null;
    }

    private static int? ParseIntLoose(string value) =>
        int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static bool? ParseBoolLoose(string value) =>
        bool.TryParse(value.Trim(), out var parsed) ? parsed : null;

    private static string SecretReference(string kind, string value) => $"awg:{kind}:{value.Length}";

    /// <summary>Диагностическое описание профиля без секретов.</summary>
    public static string Describe(AmneziaWgProfileSettings settings)
    {
        var builder = new StringBuilder();
        builder.Append("AWG ").Append(AmneziaWgCompatibilityChecker.FormatVersion(settings.Version))
            .Append(" · ").Append(settings.Server).Append(':').Append(settings.Port);

        if (settings.Mtu.HasValue)
        {
            builder.Append(" · MTU ").Append(settings.Mtu.Value);
        }

        var parts = new List<string>();

        if (settings.Obfuscation.Jc.HasValue) parts.Add("jc");
        if (settings.Obfuscation.S1.HasValue) parts.Add("s1");
        if (settings.Obfuscation.S3.HasValue) parts.Add("s3");
        if (settings.Obfuscation.I1 != null) parts.Add("i1");
        if (settings.Obfuscation.HeaderProtectionKey != null) parts.Add("hdr-prot");

        builder.Append(" · obf: ").Append(parts.Count == 0 ? "нет" : string.Join(',', parts));
        return builder.ToString();
    }
}
