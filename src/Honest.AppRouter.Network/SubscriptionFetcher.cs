using System.Net;
using System.Net.Http;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Core.Services;

namespace Honest.AppRouter.Network;

/// <summary>Загрузка пользовательской подписки по URL. URL не передаётся третьим сторонам.</summary>
public sealed class SubscriptionFetcher
{
    private readonly ILogService _log;
    private readonly HttpClient _client;

    public SubscriptionFetcher(ILogService log, HttpClient? client = null)
    {
        _log = log;
        _client = client ?? CreateDefaultClient();
    }

    private static HttpClient CreateDefaultClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };

        // Многие панели отдают подписку в зависимости от User-Agent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("v2rayNG/1.9.5");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        return client;
    }

    public sealed class FetchOutcome
    {
        public bool Success { get; set; }

        public string Content { get; set; } = string.Empty;

        public long? ContentLength { get; set; }

        public SubscriptionDecoder.DecodeResult? Decoded { get; set; }

        public string Error { get; set; } = string.Empty;
    }

    public async Task<FetchOutcome> FetchAsync(Subscription subscription, CancellationToken cancellationToken = default)
    {
        var outcome = new FetchOutcome();

        if (string.IsNullOrWhiteSpace(subscription.Url))
        {
            outcome.Error = "URL подписки не задан.";
            return outcome;
        }

        if (!Uri.TryCreate(subscription.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            outcome.Error = "URL подписки должен начинаться с http:// или https://.";
            return outcome;
        }

        try
        {
            using var response = await _client.GetAsync(uri, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                outcome.Error = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
                return outcome;
            }

            outcome.Content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            outcome.ContentLength = response.Content.Headers.ContentLength;

            var decoded = SubscriptionDecoder.Decode(outcome.Content);
            outcome.Decoded = decoded;

            if (!decoded.Success)
            {
                outcome.Error = decoded.Errors.FirstOrDefault() ?? "Не удалось разобрать содержимое подписки.";
                return outcome;
            }

            outcome.Success = true;
            return outcome;
        }
        catch (TaskCanceledException)
        {
            outcome.Error = "Таймаут при загрузке подписки.";
            return outcome;
        }
        catch (Exception ex)
        {
            outcome.Error = ex.Message;
            return outcome;
        }
    }

    /// <summary>Применение подписки к существующему списку профилей с сохранением стабильных Id и портов.</summary>
    public sealed class ApplyOutcome
    {
        public List<VlessProfile> Profiles { get; } = new();

        public int Added { get; set; }

        public int Removed { get; set; }

        public int Updated { get; set; }

        public List<string> Warnings { get; } = new();
    }

    public ApplyOutcome Apply(
        IEnumerable<VlessProfile> existingAll,
        string subscriptionId,
        string groupName,
        IEnumerable<VlessProfile> incoming)
    {
        var outcome = new ApplyOutcome();
        var existing = existingAll.ToList();
        var before = existing.Where(p => p.SubscriptionId == subscriptionId).ToList();
        var beforeById = before.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var profile in incoming)
        {
            profile.SubscriptionId = subscriptionId;
            profile.Group = string.IsNullOrWhiteSpace(groupName) ? profile.Group : groupName;
            profile.Id = ProfileIdentity.Create(profile);

            if (beforeById.TryGetValue(profile.Id, out var old))
            {
                // Сохраняем результаты прошлых проверок.
                profile.TcpLatencyMs = old.TcpLatencyMs;
                profile.HttpsLatencyMs = old.HttpsLatencyMs;
                profile.TunnelVerified = old.TunnelVerified;
                profile.LastStatus = old.LastStatus;
                profile.LastStatusTone = old.LastStatusTone;
                profile.ExternalIp = old.ExternalIp;
                profile.TcpReachable = old.TcpReachable;
                profile.LastCheckUtc = old.LastCheckUtc;
                outcome.Updated++;
            }
            else
            {
                outcome.Added++;
            }

            outcome.Profiles.Add(profile);
        }

        var incomingIds = outcome.Profiles.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        outcome.Removed = before.Count(p => !incomingIds.Contains(p.Id));

        if (outcome.Removed > 0)
        {
            outcome.Warnings.Add($"Из подписки исчезло узлов: {outcome.Removed}. Привязки приложений сохранены и требуют внимания.");
        }

        // Прочие профили (другие подписки и ручные) остаются без изменений.
        outcome.Profiles.AddRange(existing.Where(p => p.SubscriptionId != subscriptionId));

        return outcome;
    }
}
