using System.Text;
using Honest.AppRouter.Core.Models;

namespace Honest.AppRouter.Core.Parsing;

/// <summary>Разбор пользовательских подписок: список ссылок или Base64-контейнер.</summary>
public static class SubscriptionDecoder
{
    public sealed class DecodeResult
    {
        public List<VlessProfile> Profiles { get; } = new();

        public List<string> Errors { get; } = new();

        public List<string> Warnings { get; } = new();

        public bool IsBase64 { get; set; }

        public bool Success => Profiles.Count > 0;
    }

    /// <summary>Декодирует содержимое подписки. Поддерживает plain-text и Base64 (в т.ч. URL-safe).</summary>
    public static DecodeResult Decode(string content)
    {
        var result = new DecodeResult();

        if (string.IsNullOrWhiteSpace(content))
        {
            result.Errors.Add("Пустой ответ подписки.");
            return result;
        }

        var text = content.Trim();

        // JSON-подписка: панель отдаёт массив готовых Xray-конфигов.
        if (JsonSubscriptionDecoder.LooksLikeJson(text))
        {
            var jsonProfiles = JsonSubscriptionDecoder.Decode(text, out var jsonErrors, out var jsonWarnings);

            if (jsonProfiles.Count > 0)
            {
                result.Profiles.AddRange(jsonProfiles);
                result.Warnings.AddRange(jsonWarnings.Select(w => "JSON: " + w));
                result.Errors.AddRange(jsonErrors);
                return result;
            }

            // Не JSON-подписка (например, обычный конфиг) — продолжаем обычным путём.
            result.Warnings.AddRange(jsonErrors.Select(e => "JSON: " + e));
        }

        if (!text.Contains("vless://", StringComparison.OrdinalIgnoreCase))
        {
            var decoded = TryBase64(text);
            if (decoded != null)
            {
                result.IsBase64 = true;
                text = decoded;
            }
        }

        if (!text.Contains("vless://", StringComparison.OrdinalIgnoreCase))
        {
            result.Errors.Add("В содержимом нет ни одной ссылки vless://.");
            return result;
        }

        foreach (var parsed in VlessUriParser.ParseMany(text))
        {
            if (parsed.Success && parsed.Profile != null)
            {
                result.Profiles.Add(parsed.Profile);
                result.Warnings.AddRange(parsed.Warnings.Select(w => $"{parsed.Profile.Name}: {w}"));
            }
            else
            {
                result.Errors.Add(parsed.Summary);
            }
        }

        // Удаление дубликатов по стабильному идентификатору.
        var unique = result.Profiles
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        if (unique.Count != result.Profiles.Count)
        {
            result.Warnings.Add($"Дубликатов удалено: {result.Profiles.Count - unique.Count}.");
        }

        result.Profiles.Clear();
        result.Profiles.AddRange(unique);
        return result;
    }

    private static string? TryBase64(string text)
    {
        var compact = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch))
            {
                compact.Append(ch == '-' ? '+' : ch == '_' ? '/' : ch);
            }
        }

        var candidate = compact.ToString();
        if (candidate.Length < 8)
        {
            return null;
        }

        var padding = (4 - candidate.Length % 4) % 4;
        candidate = candidate.PadRight(candidate.Length + padding, '=');

        try
        {
            var bytes = Convert.FromBase64String(candidate);
            var decoded = Encoding.UTF8.GetString(bytes);
            return decoded.Contains("vless://", StringComparison.OrdinalIgnoreCase) ? decoded : null;
        }
        catch
        {
            return null;
        }
    }
}
