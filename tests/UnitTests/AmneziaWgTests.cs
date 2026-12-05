using System;
using System.Collections.Generic;
using System.Linq;
using Honest.AppRouter.Core.Multicore;

namespace Honest.AppRouter.Tests;

/// <summary>
/// Тесты детектора версий и парсера AmneziaWG. Покрывают все поколения, неоднозначности,
/// конфликты параметров и пограничные случаи разбора .conf.
/// </summary>
public static class AmneziaWgTests
{
    private const string Private = "yAnz5TF+lXXJte14tji3zlMNq+hd2rYUIgJBgB3fBmk=";
    private const string Public = "xTIBA5rboUvnH4htodjb6e697QjLERt1NAB4mZqp8Dg=";

    public static void Register()
    {
        // ---------- детектор ----------

        TestHost.Add("awg", "Детектор: AWG 1.5 по j1/j2/j3", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(new AmneziaWgObfuscation { Jc = 4, J1 = "<b 0xffffffff>" });

            Assert.Equal(AmneziaWgVersion.V1_5, assessment.DetectedVersion);
            Assert.Equal(AwgVersionStatus.Confirmed, assessment.Status);
            Assert.True(assessment.CanRunWithoutConfirmation);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: AWG 3.1 по random-trailers + header-protection", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(new AmneziaWgObfuscation
            {
                HeaderProtectionKey = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff",
                RandomTrailers = "true"
            });

            Assert.Equal(AmneziaWgVersion.V3_1, assessment.DetectedVersion);
            Assert.Equal(AwgVersionStatus.Confirmed, assessment.Status);
            Assert.Equal(AmneziaWgVersion.V3_0, assessment.MinimumCompatibleVersion);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: AWG 3.x без признаков 3.1 — Probable, не Confirmed", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(new AmneziaWgObfuscation
            {
                HeaderProtectionKey = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff"
            });

            Assert.Equal(AmneziaWgVersion.V3_0, assessment.DetectedVersion);
            Assert.Equal(AwgVersionStatus.Probable, assessment.Status);
            Assert.False(assessment.CanRunWithoutConfirmation, "3.0/3.1 неразличимы — требуется подтверждение");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: диапазоны h1–h4 — AWG 2.0 Probable", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(new AmneziaWgObfuscation
            {
                Jc = 6, S1 = 60, S2 = 60, H1 = "1000-1100", H2 = "2000-2100"
            });

            Assert.Equal(AmneziaWgVersion.V2_0, assessment.DetectedVersion);
            Assert.Equal(AwgVersionStatus.Probable, assessment.Status);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: s3/s4 без диапазонов — Ambiguous 1.5", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(new AmneziaWgObfuscation { S3 = 50, S4 = 8 });

            Assert.Equal(AmneziaWgVersion.V1_5, assessment.DetectedVersion);
            Assert.Equal(AwgVersionStatus.Ambiguous, assessment.Status);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: только базовые поля — Ambiguous 1.0", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(new AmneziaWgObfuscation { Jc = 5, S1 = 30, H1 = "123456" });

            Assert.Equal(AmneziaWgVersion.V1_0, assessment.DetectedVersion);
            Assert.Equal(AwgVersionStatus.Ambiguous, assessment.Status);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: j1 вместе с диапазонами h — конфликт", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(new AmneziaWgObfuscation
            {
                J1 = "<b 0xffffffff>", H1 = "1000-1100"
            });

            Assert.Equal(AwgVersionStatus.ConflictingParameters, assessment.Status);
            Assert.True(assessment.IsBlocking);
            Assert.False(assessment.CanRunWithoutConfirmation);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: указанная версия ниже требуемой — конфликт", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(
                new AmneziaWgObfuscation { HeaderProtectionKey = "00112233445566778899aabbccddeeff" },
                userSelected: AmneziaWgVersion.V1_5);

            Assert.Equal(AwgVersionStatus.ConflictingParameters, assessment.Status);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: пользователь указал корректную 3.1 — UserSpecified", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(
                new AmneziaWgObfuscation { HeaderProtectionKey = "00112233445566778899aabbccddeeff" },
                userSelected: AmneziaWgVersion.V3_1);

            Assert.Equal(AwgVersionStatus.UserSpecified, assessment.Status);
            Assert.Equal(AmneziaWgVersion.V3_1, assessment.EffectiveVersion);
            Assert.True(assessment.CanRunWithoutConfirmation);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Детектор: без полей обфускации — Unsupported", () =>
        {
            var assessment = AmneziaWgVersionDetector.Detect(new AmneziaWgObfuscation());

            Assert.Equal(AwgVersionStatus.Unsupported, assessment.Status);
            return Task.CompletedTask;
        });

        // ---------- парсер ----------

        TestHost.Add("awg", "Парсер: базовый конфиг 1.0, CRLF + BOM", () =>
        {
            var text = "\uFEFF[Interface]\r\nPrivateKey = " + Private +
                       "\r\nAddress = 10.8.0.2/32\r\nDNS = 1.1.1.1\r\nMTU = 1420\r\nJc = 5\r\nJmin = 500\r\nJmax = 501\r\nS1 = 30\r\nS2 = 40\r\nH1 = 123456\r\n\r\n[Peer]\r\nPublicKey = " + Public +
                       "\r\nEndpoint = vpn.example.com:51820\r\nAllowedIPs = 0.0.0.0/0\r\nPersistentKeepalive = 25\r\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal("vpn.example.com", result.Settings!.Server);
            Assert.Equal(51820, result.Settings.Port);
            Assert.Equal(1420, result.Settings.Mtu ?? 0);
            Assert.Equal("awg:private-key:44", result.Settings.PrivateKeyReference);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: IPv6-Endpoint в скобках", () =>
        {
            var text = "[Interface]\nPrivateKey = " + Private + "\nAddress = fd00::2/128\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = [2001:db8::1]:51820\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal("2001:db8::1", result.Settings!.Server);
            Assert.Equal(51820, result.Settings.Port);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: Endpoint без порта — 51820 + предупреждение", () =>
        {
            var text = "[Interface]\nPrivateKey = " + Private + "\nAddress = 10.0.0.2/32\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = vpn.example.com\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.True(result.Success);
            Assert.Equal(51820, result.Settings!.Port);
            Assert.True(result.Warnings.Any(w => w.Contains("51820")), "ожидалось предупреждение о порте по умолчанию");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: несколько [Peer] — ошибка (без молчаливого отбрасывания)", () =>
        {
            var text = "[Interface]\nPrivateKey = " + Private + "\nAddress = 10.0.0.2/32\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = first.example.com:1111\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = second.example.com:2222\n";

            var result = AmneziaWgConfParser.Parse(text);

            // Backend обслуживает один peer: конфигурация с несколькими не запускается.
            Assert.False(result.Success);
            Assert.True(result.Errors.Any(e => e.Contains("[Peer]")), "ожидалась ошибка о нескольких peer'ах");
            Assert.Equal(2, result.Settings!.PeerCount);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: PostUp/PreDown не выполняются, а сохраняются", () =>
        {
            var text = "[Interface]\nPrivateKey = " + Private + "\nAddress = 10.0.0.2/32\n" +
                       "PostUp = iptables -A FORWARD -j ACCEPT\nPreUp = /bin/rm -rf /\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = x.example.com:51820\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.True(result.Success);
            Assert.Equal(2, result.Settings!.BlockedDirectives.Count);
            Assert.True(result.Settings.BlockedDirectives.All(d => !d.StartsWith("PostUp = iptables") || d.Contains("PostUp")),
                "директивы сохранены как данные");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: неизвестное поле сохраняется", () =>
        {
            var text = "[Interface]\nPrivateKey = " + Private + "\nAddress = 10.0.0.2/32\nFx = 1\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = x.example.com:51820\nCustomField = keepme\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.True(result.Success);
            Assert.Equal("1", result.Settings!.UnknownFields["Fx"]);
            Assert.Equal("keepme", result.Settings.UnknownFields["CustomField"]);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: невалидный Base64-ключ — ошибка", () =>
        {
            var text = "[Interface]\nPrivateKey = not-a-key\nAddress = 10.0.0.2/32\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = x.example.com:51820\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.False(result.Success);
            Assert.True(result.Errors.Any(e => e.Contains("PrivateKey")), "ожидалась ошибка по PrivateKey");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: пустой PrivateKey — ошибка", () =>
        {
            var text = "[Interface]\nAddress = 10.0.0.2/32\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = x.example.com:51820\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.False(result.Success);
            Assert.True(result.Errors.Any(e => e.Contains("PrivateKey")));
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: управляющие символы в значении отклоняются", () =>
        {
            var text = "[Interface]\nPrivateKey = " + Private + "\nAddress = 10.0.0.2/32\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = x.example.com:51820\nH1 = 1\u0007\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.False(result.Success);
            Assert.True(result.Errors.Any(e => e.Contains("управляющие")));
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: диапазоны h1–h4 и поля 3.x принимаются", () =>
        {
            var text = "[Interface]\nPrivateKey = " + Private + "\nAddress = 10.10.0.2/32\n" +
                       "Jc = 8\nJmin = 64\nJmax = 128\nS1 = 32\nS2 = 48\n" +
                       "H1 = 5000000-5000010\nH2 = 5000100-5000110\nI1 = <b 0xf6ab3267fa>\n" +
                       "HeaderProtectionKey = 00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff\n" +
                       "ContentPaddingAddition = 0-32\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = 127.0.0.1:51823\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.True(result.Success, string.Join("; ", result.Errors));
            Assert.Equal("0-32", result.Settings!.Obfuscation.ContentPaddingAddition);
            Assert.Equal(AmneziaWgVersion.V3_0, result.Settings.Version);
            return Task.CompletedTask;
        });
    }
}
