using System;
using System.Linq;
using Honest.AppRouter.Core.Multicore;

namespace Honest.AppRouter.Tests;

/// <summary>
/// Тесты полного соответствия параметров AWG, генерации конфигурации движка
/// и централизованного допуска к запуску.
/// </summary>
public static class AwgCompatibilityTests
{
    private const string Private = "yAnz5TF+lXXJte14tji3zlMNq+hd2rYUIgJBgB3fBmk=";
    private const string Public = "xTIBA5rboUvnH4htodjb6e697QjLERt1NAB4mZqp8Dg=";
    private const string HeaderKey = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    public static void Register()
    {
        TestHost.Add("awg", "Карта параметров: все поля 1.0/1.5 выводятся в YAML", () =>
        {
            var settings = Mutable();
            settings.Obfuscation.Jc = 4;
            settings.Obfuscation.Jmin = 40;
            settings.Obfuscation.Jmax = 70;
            settings.Obfuscation.S1 = 12;
            settings.Obfuscation.S2 = 24;
            settings.Obfuscation.S3 = 48;
            settings.Obfuscation.S4 = 8;
            settings.Obfuscation.H1 = "1";
            settings.Obfuscation.I1 = "<b 0xf6ab>";
            settings.Obfuscation.J1 = "<b 0xffffffff>";
            settings.Obfuscation.Itime = 60;

            var values = AwgParameterMap.BuildValues(settings, AmneziaWgVersion.V1_5, out var omitted);
            var fields = values.Select(v => v.Item1).ToList();

            foreach (var expected in new[] { "jc", "jmin", "jmax", "s1", "s2", "s3", "s4", "h1", "i1", "j1", "itime" })
            {
                Assert.True(fields.Contains(expected), "в YAML отсутствует поле " + expected);
            }

            Assert.Equal(0, omitted.Count);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Карта параметров: j1/itime не выводятся для 2.0 (и не теряются молча)", () =>
        {
            var settings = Mutable();
            settings.Obfuscation.J1 = "<b 0xffffffff>";
            settings.Obfuscation.Itime = 60;
            settings.Obfuscation.H1 = "100-200";

            var values = AwgParameterMap.BuildValues(settings, AmneziaWgVersion.V2_0, out var omitted);
            var fields = values.Select(v => v.Item1).ToList();

            Assert.False(fields.Contains("j1"), "j1 не должен попадать в конфиг AWG 2.0");
            Assert.False(fields.Contains("itime"), "itime не должен попадать в конфиг AWG 2.0");
            Assert.True(omitted.Any(o => o.Contains("J1")), "пропуск J1 должен быть зафиксирован");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Генератор: v3-поля дают version: 3, 3.1-флаги выводятся", () =>
        {
            var settings = Mutable();
            settings.Obfuscation.HeaderProtectionKey = HeaderKey;
            settings.Obfuscation.ContentPaddingAddition = "0-32";
            settings.Obfuscation.RandomTrailers = "true";
            settings.Obfuscation.DisableCookies = true;
            settings.Assessment = AmneziaWgVersionDetector.Detect(settings.Obfuscation);

            var spec = new AwgProxySpec
            {
                ProfileId = "p1", Name = "AWG 3.1", Settings = settings,
                PrivateKey = Private, SocksPort = 10821, HttpPort = 11821
            };

            var yaml = MihomoAwgEngine.GenerateConfig(new[] { spec });

            Assert.Contains(yaml, "version: 3");
            Assert.Contains(yaml, "header-protection-key:");
            Assert.Contains(yaml, "content-padding-addition: \"0-32\"");
            Assert.Contains(yaml, "random-trailers: true");
            Assert.Contains(yaml, "disable-cookies: true");
            Assert.False(yaml.Contains("j1:"), "v3-конфиг не должен содержать j1");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Генератор: 1.5-конфиг не содержит version: 3", () =>
        {
            var settings = Mutable();
            settings.Obfuscation.J1 = "<b 0xffffffff>";
            settings.Obfuscation.S3 = 48;
            settings.Assessment = AmneziaWgVersionDetector.Detect(settings.Obfuscation);

            var spec = new AwgProxySpec
            {
                ProfileId = "p2", Name = "AWG 1.5", Settings = settings,
                PrivateKey = Private, SocksPort = 10823, HttpPort = 11823
            };

            var yaml = MihomoAwgEngine.GenerateConfig(new[] { spec });

            Assert.False(yaml.Contains("version: 3"), "для 1.5 нельзя включать v3-реализацию");
            Assert.Contains(yaml, "j1:");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Генератор: каждый профиль даёт свои listeners и outbound", () =>
        {
            var yaml = MihomoAwgEngine.GenerateConfig(new[]
            {
                Spec("a", "AWG-A", 10821, 11821),
                Spec("b", "AWG-B", 10823, 11823)
            });

            foreach (var port in new[] { "10821", "11821", "10823", "11823" })
            {
                Assert.Contains(yaml, port);
            }

            Assert.False(yaml.Contains("MATCH,DIRECT,fallback"), "DIRECT-фолбэка быть не должно");
            Assert.Contains(yaml, "MATCH,DIRECT");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Допуск: конфликт параметров блокирует запуск", () =>
        {
            var settings = Mutable();
            settings.Obfuscation.J1 = "<b 0xffffffff>";
            settings.Obfuscation.H1 = "100-200";

            var assessment = AmneziaWgVersionDetector.Detect(settings.Obfuscation);
            settings.Assessment = assessment;
            settings.Version = assessment.EffectiveVersion;

            var eligibility = AwgRunEligibilityValidator.Check(settings, MihomoAwgEngine.Capabilities, true, Private);

            Assert.False(eligibility.Allowed);
            Assert.Equal(AwgProfileState.ConfigurationInvalid, eligibility.State);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Допуск: неоднозначная версия требует подтверждения", () =>
        {
            var settings = Mutable();
            settings.Obfuscation.Jc = 5;
            settings.Obfuscation.S1 = 30;

            var assessment = AmneziaWgVersionDetector.Detect(settings.Obfuscation);
            settings.Assessment = assessment;
            settings.Version = assessment.EffectiveVersion;

            var eligibility = AwgRunEligibilityValidator.Check(settings, MihomoAwgEngine.Capabilities, true, Private);

            Assert.False(eligibility.Allowed);
            Assert.True(eligibility.RequiresConfirmation);
            Assert.Equal(AwgProfileState.RequiresConfirmation, eligibility.State);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Допуск: подтверждённая версия + движок => разрешено", () =>
        {
            var settings = Confirmed31();

            var eligibility = AwgRunEligibilityValidator.Check(settings, MihomoAwgEngine.Capabilities, true, Private);

            Assert.True(eligibility.Allowed, eligibility.Reason);
            Assert.False(eligibility.RequiresConfirmation);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Допуск: отсутствие движка блокирует", () =>
        {
            var eligibility = AwgRunEligibilityValidator.Check(
                Confirmed31(), MihomoAwgEngine.Capabilities, engineInstalled: false, Private);

            Assert.False(eligibility.Allowed);
            Assert.Equal(AwgProfileState.EngineMissing, eligibility.State);
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Допуск: несколько peer'ов блокируются", () =>
        {
            var settings = Confirmed31();
            settings.PeerCount = 2;

            var eligibility = AwgRunEligibilityValidator.Check(settings, MihomoAwgEngine.Capabilities, true, Private);

            Assert.False(eligibility.Allowed);
            Assert.Contains(eligibility.Reason, "peers");
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Ключи: длина и Base64 проверяются", () =>
        {
            Assert.True(WireGuardKey.IsValid(Private), "публичный тестовый ключ должен быть валиден");
            Assert.Equal(32, WireGuardKey.DecodedLength(Private));
            Assert.False(WireGuardKey.IsValid("not-a-key"));
            Assert.False(WireGuardKey.IsValid(Convert.ToBase64String(new byte[16])));
            return Task.CompletedTask;
        });

        TestHost.Add("awg", "Парсер: несколько [Peer] — ошибка, а не молчаливое отбрасывание", () =>
        {
            var text = "[Interface]\nPrivateKey = " + Private + "\nAddress = 10.0.0.2/32\nJ1 = \"<b 1>\"\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = a.example.com:1111\n" +
                       "[Peer]\nPublicKey = " + Public + "\nEndpoint = b.example.com:2222\n";

            var result = AmneziaWgConfParser.Parse(text);

            Assert.False(result.Success);
            Assert.True(result.Errors.Any(e => e.Contains("[Peer]")), "ожидалась ошибка о нескольких peer'ах");
            Assert.Equal(2, result.Settings!.PeerCount);
            return Task.CompletedTask;
        });
    }

    private static AmneziaWgProfileSettings Mutable() => new()
    {
        Server = "vpn.example.com",
        Port = 51820,
        Address = "10.8.0.2/32",
        PublicKey = Public
    };

    private static AmneziaWgProfileSettings Confirmed31()
    {
        var settings = Mutable();
        settings.Obfuscation.HeaderProtectionKey = HeaderKey;
        settings.Obfuscation.RandomTrailers = "true";

        var assessment = AmneziaWgVersionDetector.Detect(settings.Obfuscation);
        settings.Assessment = assessment;
        settings.Version = assessment.EffectiveVersion;
        settings.Detection = AmneziaWgDetection.Confirmed;

        return settings;
    }

    private static AwgProxySpec Spec(string id, string name, int socks, int http) => new()
    {
        ProfileId = id,
        Name = name,
        Settings = Mutable(),
        PrivateKey = Private,
        SocksPort = socks,
        HttpPort = http
    };
}
