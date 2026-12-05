using System.Text;

namespace Honest.AppRouter.Core.Parsing;

/// <summary>
/// Подготовка отображаемых строк. Импортированные названия профилей содержат emoji,
/// keycap-последовательности и региональные индикаторы, которые на Windows 10
/// отображаются квадратами. Оригинальное название не изменяется и показывается в подсказке,
/// а для списков используется очищенный вариант.
/// </summary>
public static class TextSanitizer
{
    /// <summary>Убирает emoji, вариационные селекторы, ZWJ и модификаторы из строки.</summary>
    public static string CleanDisplayName(string? value, int maxLength = 64)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        var previousWasSpace = false;
        var skipNext = false;

        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];

            // Региональные индикаторы (флаги) — два суррогата подряд.
            if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                var codePoint = char.ConvertToUtf32(ch, value[i + 1]);
                i++;

                if (IsEmojiCodePoint(codePoint))
                {
                    skipNext = true;
                    continue;
                }

                builder.Append(char.ConvertFromUtf32(codePoint));
                skipNext = false;
                continue;
            }

            // Вариационные селекторы, ZWJ, keycap, скин-тоны.
            if (ch is '\uFE0F' or '\uFE0E' or '\u200D' or '\u20E3' or '\u200B')
            {
                continue;
            }

            if (ch is >= '\u2600' and <= '\u27BF' or >= '\u2B00' and <= '\u2BFF')
            {
                skipNext = true;
                continue;
            }

            if (skipNext && ch == ' ')
            {
                skipNext = false;
                continue;
            }

            skipNext = false;

            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }

                continue;
            }

            previousWasSpace = false;
            builder.Append(ch);
        }

        var cleaned = builder.ToString().Trim().Trim('·', '•', '-', '|', '/').Trim();

        if (cleaned.Length == 0)
        {
            cleaned = value.Trim();
        }

        return cleaned.Length > maxLength ? cleaned[..maxLength].TrimEnd() + "…" : cleaned;
    }

    private static bool IsEmojiCodePoint(int codePoint) => codePoint switch
    {
        >= 0x1F000 and <= 0x1FAFF => true, // пиктограммы, флаги (региональные индикаторы), символы
        >= 0x2600 and <= 0x27BF => true,   // разные символы
        >= 0x2B00 and <= 0x2BFF => true,
        >= 0xFE00 and <= 0xFE0F => true,
        >= 0xE0020 and <= 0xE007F => true, // теги
        _ => false
    };

    /// <summary>Короткий код страны для чипа: две латинские буквы, иначе пусто.</summary>
    public static string CountryChip(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length != 2)
        {
            return string.Empty;
        }

        return code.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            ? code.ToUpperInvariant()
            : string.Empty;
    }
}
