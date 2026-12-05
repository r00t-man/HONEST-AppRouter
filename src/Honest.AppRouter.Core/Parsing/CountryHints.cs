namespace Honest.AppRouter.Core.Parsing;

/// <summary>
/// Подсказка страны по имени узла. Возвращает код только при однозначном совпадении,
/// чтобы не показывать недостоверный флаг.
/// </summary>
public static class CountryHints
{
    private static readonly (string Code, string[] Tokens)[] Map =
    {
        ("DE", new[] { "germany", "german", "deutschland", "frankfurt", "berlin", "германи", "франкфурт" }),
        ("NL", new[] { "netherlands", "holland", "amsterdam", "нидерланд", "амстердам" }),
        ("US", new[] { "united states", "usa", "america", "new york", "dallas", "seattle", "сша", "америк" }),
        ("GB", new[] { "united kingdom", "england", "london", "britain", "великобритан", "лондон" }),
        ("FR", new[] { "france", "paris", "франци", "париж" }),
        ("FI", new[] { "finland", "helsinki", "финлянд", "хельсинки" }),
        ("SE", new[] { "sweden", "stockholm", "швеци", "стокгольм" }),
        ("PL", new[] { "poland", "warsaw", "польш", "варшав" }),
        ("TR", new[] { "turkey", "istanbul", "турци", "стамбул" }),
        ("EE", new[] { "estonia", "tallinn", "эстони", "таллин" }),
        ("LV", new[] { "latvia", "riga", "латви", "рига" }),
        ("LT", new[] { "lithuania", "vilnius", "литв", "вильнюс" }),
        ("JP", new[] { "japan", "tokyo", "япони", "токио" }),
        ("SG", new[] { "singapore", "сингапур" }),
        ("HK", new[] { "hong kong", "гонконг" }),
        ("CH", new[] { "switzerland", "zurich", "швейцари", "цюрих" }),
        ("AT", new[] { "austria", "vienna", "австри", "вена" }),
        ("ES", new[] { "spain", "madrid", "испани", "мадрид" }),
        ("IT", new[] { "italy", "milan", "итали", "милан" }),
        ("CA", new[] { "canada", "toronto", "канад", "торонто" }),
        ("AE", new[] { "emirates", "dubai", "эмират", "дубай" }),
        ("KZ", new[] { "kazakhstan", "almaty", "казахстан", "алматы" }),
        ("RU", new[] { "russia", "moscow", "росси", "москва" }),
        ("UA", new[] { "ukraine", "kyiv", "kiev", "украин", "киев" })
    };

    /// <summary>Двухбуквенные коды в имени вида «[DE] Node-1» или «Node DE-01».</summary>
    private static readonly string[] StrictCodes =
    {
        "DE", "NL", "US", "GB", "FR", "FI", "SE", "PL", "TR", "EE", "LV", "LT", "JP", "SG",
        "HK", "CH", "AT", "ES", "IT", "CA", "AE", "KZ", "RU", "UA", "CZ", "RO", "MD", "GE", "AM"
    };

    public static string Detect(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var lower = text.ToLowerInvariant();

        foreach (var (code, tokens) in Map)
        {
            if (tokens.Any(lower.Contains))
            {
                return code;
            }
        }

        // Отдельно стоящий код страны: "[DE]", "DE-01", "node_de", " DE ".
        // Сравниваем по токенам, а не по подстрокам: «node-42» не должен давать DE.
        var nameTokens = lower
            .Split(new[] { ' ', '-', '_', '[', ']', '(', ')', '.', ',', '/', '|', ':', ';', '+', '@', '#' },
                StringSplitOptions.RemoveEmptyEntries);

        foreach (var code in StrictCodes)
        {
            var lowerCode = code.ToLowerInvariant();

            if (nameTokens.Any(t => t.Equals(lowerCode, StringComparison.OrdinalIgnoreCase)))
            {
                return code;
            }
        }

        return string.Empty;
    }

    public static string ToFlag(string code) => string.IsNullOrWhiteSpace(code)
        ? "🌐"
        : string.Concat(code.ToUpperInvariant().Select(c => char.ConvertFromUtf32(0x1F1E6 + (c - 'A'))));
}
