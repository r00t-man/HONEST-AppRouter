using System.Text;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Parsing;

namespace Honest.AppRouter.Tests;

/// <summary>JSON-подписки: панель отдаёт массив Xray-конфигов вместо vless://.</summary>
public static class JsonSubscriptionTests
{
    private const string Uuid = "00000000-0000-4000-8000-0000000000aa";

    private static string Config(string remarks, string network, string security, string path = "/x") => $$"""
    [
      {
        "remarks": "{{remarks}}",
        "dns": { "servers": ["1.1.1.1"] },
        "outbounds": [
          {
            "protocol": "vless",
            "tag": "proxy",
            "settings": { "vnext": [ { "address": "node.example.com", "port": 443,
              "users": [ { "id": "{{Uuid}}", "flow": "", "encryption": "none" } ] } ] },
            "streamSettings": {
              "network": "{{network}}",
              "security": "{{security}}",
              "tlsSettings": { "serverName": "sni.example.com", "fingerprint": "chrome", "alpn": ["h2"] },
              "realitySettings": { "serverName": "sni.example.com", "publicKey": "PUBKEY", "shortId": "ab12" },
              "xhttpSettings": { "path": "{{path}}", "mode": "auto" }
            }
          },
          { "protocol": "freedom", "tag": "direct" }
        ],
        "routing": { "rules": [] }
      }
    ]
    """;

    public static void Register()
    {
        TestHost.Add("sub", "JSON-подписка: vless-outbound извлекается в профиль", () =>
        {
            var decoded = SubscriptionDecoder.Decode(Config("Тестовый узел", "xhttp", "reality"));

            Assert.Equal(1, decoded.Profiles.Count);
            var profile = decoded.Profiles[0];
            Assert.Equal("Тестовый узел", profile.Name);
            Assert.Equal("node.example.com", profile.Address);
            Assert.Equal(443, profile.Port);
            Assert.Equal(Uuid, profile.Uuid);
            Assert.Equal(TransportKind.Xhttp, profile.Transport);
            Assert.Equal(SecurityKind.Reality, profile.Security);
            Assert.Equal("sni.example.com", profile.ServerName);
            Assert.Equal("chrome", profile.Fingerprint);
            Assert.Equal("PUBKEY", profile.PublicKey);
            Assert.Equal("ab12", profile.ShortId);
            Assert.Equal("/x", profile.Path);
            return Task.CompletedTask;
        });

        TestHost.Add("sub", "JSON без vless-outbound даёт ошибку, а не пустоту", () =>
        {
            var json = """[ { "remarks": "x", "outbounds": [ { "protocol": "freedom" } ] } ]""";
            var decoded = SubscriptionDecoder.Decode(json);

            Assert.Equal(0, decoded.Profiles.Count);
            Assert.True(decoded.Errors.Any(), "ожидалась ошибка разбора");
            return Task.CompletedTask;
        });

        TestHost.Add("sub", "JSON-подписка: одинаковые узлы схлопываются в один", () =>
        {
            var one = Config("Узел", "xhttp", "reality").Trim();
            var inner = one[1..^1];
            var decoded = SubscriptionDecoder.Decode("[" + inner + "," + inner + "]");

            Assert.Equal(1, decoded.Profiles.Count);
            return Task.CompletedTask;
        });

        TestHost.Add("sub", "Подписка: Base64-тело распознаётся как Base64", () =>
        {
            var plain = "vless://" + Uuid + "@example.com:443?type=ws&security=tls&sni=example.com#Node";
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
            var decoded = SubscriptionDecoder.Decode(encoded);

            Assert.True(decoded.IsBase64, "ожидалось распознавание Base64");
            Assert.Equal(1, decoded.Profiles.Count);
            return Task.CompletedTask;
        });
    }
}
