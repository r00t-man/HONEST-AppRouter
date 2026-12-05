using System;
using System.Collections.Generic;
using System.Linq;

namespace Honest.AppRouter.Core.Multicore;

/// <summary>Статус определения версии AmneziaWG.</summary>
public enum AwgVersionStatus
{
    /// <summary>Набор полей однозначно определяет поколение.</summary>
    Confirmed = 0,

    /// <summary>Поля указывают на поколение с высокой вероятностью, но есть альтернатива.</summary>
    Probable = 1,

    /// <summary>Несколько поколений совместимы с набором полей.</summary>
    Ambiguous = 2,

    /// <summary>Пользователь явно указал версию.</summary>
    UserSpecified = 3,

    /// <summary>Поколение не поддерживается выбранным движком.</summary>
    Unsupported = 4,

    /// <summary>Поля противоречат друг другу (например, j1 вместе с диапазонами h1–h4).</summary>
    ConflictingParameters = 5
}

/// <summary>Результат консервативной оценки версии AmneziaWG.</summary>
public sealed record AwgVersionAssessment(
    AmneziaWgVersion DetectedVersion,
    AmneziaWgVersion MinimumCompatibleVersion,
    AmneziaWgVersion? UserSelectedVersion,
    AwgVersionStatus Status,
    double Confidence,
    IReadOnlyList<string> Evidence)
{
    /// <summary>Можно ли запускать профиль без вмешательства пользователя.</summary>
    public bool CanRunWithoutConfirmation =>
        Status is AwgVersionStatus.Confirmed or AwgVersionStatus.UserSpecified;

    /// <summary>Блокирует запуск: только противоречивые параметры. Отсутствие полей AWG — не ошибка.</summary>
    public bool IsBlocking => Status is AwgVersionStatus.ConflictingParameters;

    public AmneziaWgVersion EffectiveVersion => UserSelectedVersion ?? DetectedVersion;

    public string Summary => $"{AmneziaWgCompatibilityChecker.FormatVersion(EffectiveVersion)} · {Status} · " +
                             $"{Math.Round(Confidence * 100)}%";
}

/// <summary>
/// Консервативный детектор AmneziaWG.
/// Источник истины — документация mihomo (`amnezia-wg-option`) и реализация amneziawg-go.
/// Правила намеренно не делают оптимистичных выводов: при малейшей неоднозначности статус
/// остаётся Ambiguous/Probable, а не Confirmed.
/// </summary>
public static class AmneziaWgVersionDetector
{
    public static AwgVersionAssessment Detect(AmneziaWgObfuscation obfuscation, AmneziaWgVersion? userSelected = null)
    {
        var evidence = new List<string>();

        var hasJ = !string.IsNullOrWhiteSpace(obfuscation.J1)
                   || !string.IsNullOrWhiteSpace(obfuscation.J2)
                   || !string.IsNullOrWhiteSpace(obfuscation.J3);
        var hasItime = obfuscation.Itime.HasValue;
        var hasHeaderRanges = HasRanges(obfuscation.H1) || HasRanges(obfuscation.H2)
                              || HasRanges(obfuscation.H3) || HasRanges(obfuscation.H4);
        var hasHeaderProtection = !string.IsNullOrWhiteSpace(obfuscation.HeaderProtectionKey);
        var hasContentPadding = !string.IsNullOrWhiteSpace(obfuscation.ContentPaddingAddition);
        var hasRandomTrailers = !string.IsNullOrWhiteSpace(obfuscation.RandomTrailers);
        var hasDisableCookies = obfuscation.DisableCookies.HasValue;
        var hasV15Fields = obfuscation.S3.HasValue || obfuscation.S4.HasValue
                           || !string.IsNullOrWhiteSpace(obfuscation.I1)
                           || !string.IsNullOrWhiteSpace(obfuscation.I2)
                           || !string.IsNullOrWhiteSpace(obfuscation.I3)
                           || !string.IsNullOrWhiteSpace(obfuscation.I4)
                           || !string.IsNullOrWhiteSpace(obfuscation.I5);
        var hasBase = obfuscation.HasV10Fields;

        // 1. Противоречия: поле 1.5-only вместе с полями 2.0+/3.x
        if (hasJ || hasItime)
        {
            if (hasHeaderRanges)
            {
                evidence.Add("j1/j2/j3/itime относятся к AWG 1.5, а диапазоны h1–h4 — к 2.0+");
                return Assessment(AmneziaWgVersion.V1_5, AmneziaWgVersion.V1_5, userSelected,
                    AwgVersionStatus.ConflictingParameters, 0.0, evidence);
            }

            if (hasHeaderProtection || hasContentPadding || hasRandomTrailers || hasDisableCookies)
            {
                evidence.Add("j1/j2/j3/itime (AWG 1.5) вместе с полями AWG 3.x");
                return Assessment(AmneziaWgVersion.V1_5, AmneziaWgVersion.V1_5, userSelected,
                    AwgVersionStatus.ConflictingParameters, 0.0, evidence);
            }

            evidence.Add("обнаружены j1/j2/j3/itime — уникальны для AWG 1.5");
            return Assessment(AmneziaWgVersion.V1_5, AmneziaWgVersion.V1_5, userSelected,
                AwgVersionStatus.Confirmed, 0.95, evidence);
        }

        // 2. AWG 3.1: признаки 3.1+ (random-trailers, disable-cookies)
        if (hasRandomTrailers || hasDisableCookies)
        {
            evidence.Add("обнаружены random-trailers / disable-cookies — признаки AWG 3.1+");

            if (!hasHeaderProtection && !hasContentPadding)
            {
                evidence.Add("но отсутствуют header-protection-key / content-padding-addition (обязательны для 3.x)");
                return Assessment(AmneziaWgVersion.V3_1, AmneziaWgVersion.V3_0, userSelected,
                    AwgVersionStatus.ConflictingParameters, 0.2, evidence);
            }

            return Assessment(AmneziaWgVersion.V3_1, AmneziaWgVersion.V3_0, userSelected,
                AwgVersionStatus.Confirmed, 0.9, evidence);
        }

        // 3. AWG 3.x без признаков 3.1: 3.0 и 3.1 неразличимы
        if (hasHeaderProtection || hasContentPadding)
        {
            evidence.Add("обнаружены header-protection-key / content-padding-addition — AWG 3.x");
            evidence.Add("признаков 3.1 (random-trailers/disable-cookies) нет — это не доказывает 3.0");
            return Assessment(AmneziaWgVersion.V3_0, AmneziaWgVersion.V3_0, userSelected,
                AwgVersionStatus.Probable, 0.6, evidence);
        }

        // 4. Диапазоны h1–h4: 2.0+, но не доказывают именно 2.0 (3.x тоже допускает диапазоны)
        if (hasHeaderRanges)
        {
            evidence.Add("диапазоны в h1–h4 — признак AWG 2.0+; поля 3.x отсутствуют");

            if (hasV15Fields)
            {
                evidence.Add("также присутствуют поля 1.5+ (s3/s4/i1–i5)");
            }

            return Assessment(AmneziaWgVersion.V2_0, AmneziaWgVersion.V2_0, userSelected,
                AwgVersionStatus.Probable, 0.75, evidence);
        }

        // 5. Поля 1.5+, но без признаков 2.0/3.x
        if (hasV15Fields)
        {
            evidence.Add("обнаружены s3/s4 или i1–i5 — эти поля есть и в 1.5, и в 2.0");
            return Assessment(AmneziaWgVersion.V1_5, AmneziaWgVersion.V1_5, userSelected,
                AwgVersionStatus.Ambiguous, 0.4, evidence);
        }

        // 6. Только базовые поля
        if (hasBase)
        {
            evidence.Add("только базовые поля (jc/jmin/jmax/s1/s2/h*) — совместимы и с 1.0, и с 2.0");
            return Assessment(AmneziaWgVersion.V1_0, AmneziaWgVersion.V1_0, userSelected,
                AwgVersionStatus.Ambiguous, 0.35, evidence);
        }

        evidence.Add("параметры обфускации отсутствуют — это обычный WireGuard или неизвестное поколение");
        return Assessment(AmneziaWgVersion.Unknown, AmneziaWgVersion.Unknown, userSelected,
            AwgVersionStatus.Unsupported, 0.0, evidence);
    }

    private static AwgVersionAssessment Assessment(
        AmneziaWgVersion detected,
        AmneziaWgVersion minimum,
        AmneziaWgVersion? userSelected,
        AwgVersionStatus status,
        double confidence,
        List<string> evidence)
    {
        // Пользовательский выбор имеет приоритет, но не отменяет объективных противоречий.
        if (userSelected.HasValue)
        {
            if (status is AwgVersionStatus.ConflictingParameters)
            {
                evidence.Add("даже при указанной версии параметры противоречат друг другу");
                return new AwgVersionAssessment(detected, minimum, userSelected, status, 0.0, evidence);
            }

            if ((int)userSelected.Value < (int)minimum)
            {
                evidence.Add($"указана версия {AmneziaWgCompatibilityChecker.FormatVersion(userSelected.Value)}, " +
                             $"но параметры требуют минимум {AmneziaWgCompatibilityChecker.FormatVersion(minimum)}");
                return new AwgVersionAssessment(detected, minimum, userSelected,
                    AwgVersionStatus.ConflictingParameters, 0.0, evidence);
            }

            evidence.Add("версия указана пользователем");
            return new AwgVersionAssessment(detected, minimum, userSelected,
                AwgVersionStatus.UserSpecified, 1.0, evidence);
        }

        return new AwgVersionAssessment(detected, minimum, null, status, confidence, evidence);
    }

    private static bool HasRanges(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value!.Contains('-');
}
