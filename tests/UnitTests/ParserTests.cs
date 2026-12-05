using Honest.AppRouter.Core.Generation;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Parsing;

namespace Honest.AppRouter.Tests;

/// <summary>Юнит-тесты парсера VLESS и подписок.</summary>
public static class ParserTests
{
    private const string Uuid = "a3480f3f-8436-4a63-8a15-2125855a1cf4";

    public static void Register()
    {
        TestHost.Add("unit", "VLESS TCP+TLS: базовые поля", () =>
        {
            var result = VlessUriParser.Parse(
                $"vless://{Uuid}@de1.example.com:443?encryption=none&security=tls&type=tcp&sni=de1.example.com&alpn=h2%2Chttp%2F1.1&fp=chrome&flow=xtls-rprx-vision#Germany%20Frankfurt");

            Assert.True(result.Success, result.Summary);
            var p = result.Profile!;
            Assert.Equal(Uuid, p.Uuid);
            Assert.Equal("de1.example.com", p.Address);
            Assert.Equal(443, p.Port);
            Assert.Equal(SecurityKind.Tls, p.Security);
            Assert.Equal(TransportKind.Tcp, p.Transport);
            Assert.Equal("h2,http/1.1", p.Alpn);
            Assert.Equal("chrome", p.Fingerprint);
            Assert.Equal("xtls-rprx-vision", p.Flow);
            Assert.Equal("Germany Frankfurt", p.Name);
            Assert.False(string.IsNullOrWhiteSpace(p.Id));
        });

        TestHost.Add("unit", "VLESS REALITY: pbk/sid/spx/fp", () =>
        {
            var result = VlessUriParser.Parse(
                $"vless://{Uuid}@nl1.example.com:8443?security=reality&type=tcp&sni=www.microsoft.com&fp=firefox&pbk=PUBKEY_TEST_VALUE&sid=ab12&spx=%2F&flow=xtls-rprx-vision#NL");

            Assert.True(result.Success, result.Summary);
            var p = result.Profile!;
            Assert.Equal(SecurityKind.Reality, p.Security);
            Assert.Equal("www.microsoft.com", p.ServerName);
            Assert.Equal("PUBKEY_TEST_VALUE", p.PublicKey);
            Assert.Equal("ab12", p.ShortId);
            Assert.Equal("/", p.SpiderX);
            Assert.Equal("firefox", p.Fingerprint);
        });

        TestHost.Add("unit", "VLESS XHTTP: path/host/mode", () =>
        {
            var result = VlessUriParser.Parse(
                $"vless://{Uuid}@us1.example.com:443?security=tls&type=xhttp&path=%2Fapi&host=cdn.example.com&mode=packet-up&sni=cdn.example.com#USA");

            Assert.True(result.Success, result.Summary);
            var p = result.Profile!;
            Assert.Equal(TransportKind.Xhttp, p.Transport);
            Assert.Equal("/api", p.Path);
            Assert.Equal("cdn.example.com", p.Host);
            Assert.Equal("packet-up", p.Mode);
        });

        TestHost.Add("unit", "VLESS WebSocket и gRPC", () =>
        {
            var ws = VlessUriParser.Parse(
                $"vless://{Uuid}@ws.example.com:443?security=tls&type=ws&path=%2Fws&host=ws.example.com&sni=ws.example.com#WS");
            Assert.True(ws.Success, ws.Summary);
            Assert.Equal(TransportKind.WebSocket, ws.Profile!.Transport);

            var grpc = VlessUriParser.Parse(
                $"vless://{Uuid}@grpc.example.com:443?security=tls&type=grpc&serviceName=gun&mode=gun&sni=grpc.example.com#GRPC");
            Assert.True(grpc.Success, grpc.Summary);
            Assert.Equal(TransportKind.Grpc, grpc.Profile!.Transport);
            Assert.Equal("gun", grpc.Profile.ServiceName);
        });

        TestHost.Add("unit", "VLESS IPv6 в скобках", () =>
        {
            var result = VlessUriParser.Parse($"vless://{Uuid}@[2001:db8::1]:443?security=tls&type=tcp#IPv6");
            Assert.True(result.Success, result.Summary);
            Assert.Equal("2001:db8::1", result.Profile!.Address);
            Assert.Equal(443, result.Profile.Port);
        });

        TestHost.Add("unit", "Неизвестные параметры сохраняются", () =>
        {
            var result = VlessUriParser.Parse(
                $"vless://{Uuid}@x.example.com:443?security=tls&type=tcp&customParam=hello&another=1#X");
            Assert.True(result.Success, result.Summary);
            Assert.Equal("hello", result.Profile!.Extra["customParam"]);
            Assert.Equal("1", result.Profile.Extra["another"]);
            Assert.True(result.Warnings.Count >= 2, "должны быть предупреждения о неизвестных параметрах");

            var roundTrip = VlessUriParser.ToUri(result.Profile);
            Assert.Contains(roundTrip, "customParam=hello", "экспорт сохраняет неизвестный параметр");
        });

        TestHost.Add("unit", "Отклонение некорректных ссылок", () =>
        {
            Assert.False(VlessUriParser.Parse("").Success);
            Assert.False(VlessUriParser.Parse("http://example.com").Success);
            Assert.False(VlessUriParser.Parse($"vless://not-a-uuid@host:443?type=tcp").Success, "невалидный UUID");
            Assert.False(VlessUriParser.Parse($"vless://{Uuid}@host:99999?type=tcp").Success, "порт вне диапазона");
            Assert.False(VlessUriParser.Parse($"vless://{Uuid}@host:443?security=reality&type=tcp#NoKey").Success, "REALITY без pbk");
            Assert.False(VlessUriParser.Parse($"vless://{Uuid}@host:443?security=tls&type=tcp&flow=xtls-rprx-vision&headerType=http").Success, "headerType не поддерживается");
            Assert.False(VlessUriParser.Parse($"vless://{Uuid}@host:443?security=tls&type=kcp").Success, "mKCP не поддерживается");
            Assert.False(VlessUriParser.Parse($"vless://{Uuid}@host:443?type=tcp&flow=xtls-rprx-vision").Success, "flow без TLS");
        });

        TestHost.Add("unit", "Стабильный идентификатор профиля", () =>
        {
            var uri = $"vless://{Uuid}@stable.example.com:443?security=tls&type=tcp&sni=stable.example.com#Node";
            var first = VlessUriParser.Parse(uri).Profile!;
            var again = VlessUriParser.Parse(uri).Profile!;
            Assert.Equal(first.Id, again.Id);

            var different = VlessUriParser.Parse(uri.Replace(":443", ":8443")).Profile!;
            Assert.False(first.Id == different.Id, "разные порты → разные Id");
        });

        TestHost.Add("unit", "Подписка Base64 с дубликатами", () =>
        {
            var lines = string.Join("\n",
                $"vless://{Uuid}@a.example.com:443?security=tls&type=tcp&sni=a#A",
                $"vless://{Uuid}@b.example.com:443?security=tls&type=tcp&sni=b#B",
                $"vless://{Uuid}@a.example.com:443?security=tls&type=tcp&sni=a#A-duplicate");

            var base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(lines));
            var decoded = SubscriptionDecoder.Decode(base64);

            Assert.True(decoded.Success, string.Join("; ", decoded.Errors));
            Assert.True(decoded.IsBase64, "должен распознать Base64");
            Assert.Equal(2, decoded.Profiles.Count);
        });

        TestHost.Add("unit", "Подписка: мусор отклоняется", () =>
        {
            var decoded = SubscriptionDecoder.Decode("это не подписка");
            Assert.False(decoded.Success);
            Assert.True(decoded.Errors.Count > 0);
        });

        TestHost.Add("unit", "Порт не выдан занятому сокету", () =>
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var busy = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                Assert.False(PortAllocator.IsFree(busy), "занятый порт должен быть не свободен");
                var free = PortAllocator.FindFree(21000);
                Assert.True(free is > 0 and <= 65535, "должен вернуть валидный свободный порт");
                Assert.False(free == busy, "не должен вернуть занятый порт");
            }
            finally
            {
                listener.Stop();
            }
        });

        TestHost.Add("unit", "Определение страны только при явном совпадении", () =>
        {
            Assert.Equal("DE", CountryHints.Detect("Germany Frankfurt"));
            Assert.Equal("NL", CountryHints.Detect("NL-01"));
            Assert.Equal(string.Empty, CountryHints.Detect("node-42"));
        });
    }
}
