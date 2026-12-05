using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Core.Services;
using Honest.AppRouter.Network;

namespace Honest.AppRouter.Cli;

/// <summary>
/// Управление подписками в Linux-редакции: добавление URL, загрузка, разбор,
/// применение к профилям, откат. Используется существующий слой:
/// SubscriptionFetcher (загрузка + применение) и SubscriptionDecoder/VlessUriParser (разбор).
///
/// URL хранится только в secrets-хранилище (0700/0600) и никогда не попадает
/// в state.json, журналы и обычные экспорты.
/// </summary>
internal sealed class SubscriptionService
{
    private readonly AppLog _log;
    private readonly StateStore _store;
    private readonly SubscriptionSecretStore _secrets;
    private readonly SubscriptionFetcher _fetcher;

    public SubscriptionService(AppLog log, StateStore store, SubscriptionSecretStore secrets, SubscriptionFetcher? fetcher = null)
    {
        _log = log;
        _store = store;
        _secrets = secrets;
        _fetcher = fetcher ?? new SubscriptionFetcher(new LogAdapter(log));
    }

    public List<SubscriptionEntry> Entries(LinuxState state) => state.Subscriptions;

    public SubscriptionEntry? Find(LinuxState state, string idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return null;
        }

        var key = idOrName.Trim();

        return state.Subscriptions.FirstOrDefault(s =>
                   string.Equals(s.Id, key, StringComparison.OrdinalIgnoreCase)) ??
               state.Subscriptions.FirstOrDefault(s =>
                   string.Equals(s.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Загрузка и разбор подписки без сохранения URL или изменения состояния.</summary>
    public Task<SubscriptionFetcher.FetchOutcome> PreviewAsync(string url, CancellationToken cancellationToken = default)
    {
        var subscription = new Subscription
        {
            Id = "preview",
            Name = "Предпросмотр",
            Group = "HONEST VPN",
            Url = url
        };

        return _fetcher.FetchAsync(subscription, cancellationToken);
    }

    /// <summary>Добавление подписки. Возвращает запись или null с сообщением об ошибке.</summary>
    public SubscriptionEntry? Add(
        LinuxState state,
        string url,
        string? name,
        bool fetchNow,
        out string message,
        SubscriptionFetcher.FetchOutcome? preview = null)
    {
        message = string.Empty;

        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            message = "URL должен начинаться с http:// или https://";
            return null;
        }

        var trimmed = url!.Trim();

        var duplicate = state.Subscriptions.FirstOrDefault(s =>
            string.Equals(SafeUrl(s.Id), trimmed, StringComparison.Ordinal));

        if (duplicate != null)
        {
            message = $"Такая подписка уже есть: {duplicate.Id} «{duplicate.Name}»";
            return null;
        }

        var entry = new SubscriptionEntry
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = string.IsNullOrWhiteSpace(name) ? uri.Host : name!.Trim(),
            Group = "HONEST VPN",
            IsEnabled = true,
            CreatedUtc = DateTime.UtcNow
        };

        _secrets.Initialize();
        _secrets.Set(entry.Id, trimmed);
        state.Subscriptions.Add(entry);

        _log.Info($"sub: добавлена подписка {entry.Id} ({SubscriptionSecretStore.Mask(trimmed)})");
        message = $"Добавлено: {entry.Id} «{entry.Name}» · {SubscriptionSecretStore.Mask(trimmed)}";

        if (fetchNow && preview?.Success == true && preview.Decoded != null)
        {
            entry.LastAttemptUtc = DateTime.UtcNow;
            var applied = _fetcher.Apply(
                state.Profiles.Where(p => !p.IsAwg).Select(p => p.Node),
                entry.Id,
                entry.Group,
                preview.Decoded.Profiles);

            MergeProfiles(state, applied.Profiles);
            entry.NodeCount = applied.Profiles.Count(p => p.SubscriptionId == entry.Id);
            entry.AddedLastUpdate = applied.Added;
            entry.RemovedLastUpdate = applied.Removed;
            entry.LastUpdateUtc = DateTime.UtcNow;
            entry.LastError = string.Empty;
            entry.ContentLength = preview.ContentLength;
            message += " · узлы загружены из предпросмотра";
        }
        else if (fetchNow)
        {
            var refresh = RefreshAsync(state, entry.Id, false, CancellationToken.None)
                .GetAwaiter().GetResult();
            message += refresh > 0
                ? " · узлы загружены"
                : " · загрузка не удалась: " + (entry.LastError == string.Empty ? "см. har logs" : entry.LastError);
        }

        Save(state);
        return entry;
    }

    /// <summary>Обновление одной подписки или всех. Возвращает число успешно обновлённых.</summary>
    public async Task<int> RefreshAsync(LinuxState state, string? idOrName, bool all, CancellationToken cancellationToken)
    {
        var targets = all || string.IsNullOrWhiteSpace(idOrName)
            ? state.Subscriptions.Where(s => s.IsEnabled).ToList()
            : new List<SubscriptionEntry> { Find(state, idOrName!)! }.Where(s => s != null).Cast<SubscriptionEntry>().ToList();

        if (targets.Count == 0)
        {
            _log.Warn("sub: нечего обновлять");
            return 0;
        }

        var ok = 0;

        foreach (var entry in targets)
        {
            var url = SafeUrl(entry.Id);

            if (string.IsNullOrWhiteSpace(url))
            {
                entry.LastError = "URL не найден в хранилище секретов";
                entry.LastAttemptUtc = DateTime.UtcNow;
                _log.Warn($"sub: {entry.Id} — URL отсутствует в secrets");
                continue;
            }

            entry.LastAttemptUtc = DateTime.UtcNow;

            var subscription = new Subscription
            {
                Id = entry.Id,
                Name = entry.Name,
                Group = entry.Group,
                Url = url,
                AutoUpdateMinutes = entry.AutoUpdateMinutes
            };

            SubscriptionFetcher.FetchOutcome outcome;

            try
            {
                outcome = await _fetcher.FetchAsync(subscription, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                entry.LastError = ex.Message;
                _log.Error($"sub: {entry.Id} — ошибка загрузки: {ex.Message}");
                continue;
            }

            if (!outcome.Success || outcome.Decoded == null)
            {
                entry.LastError = outcome.Error;
                _log.Warn($"sub: {entry.Id} — {SubscriptionSecretStore.Mask(url)}: {outcome.Error}");
                continue;
            }

            // Снимок текущего списка до применения — для откатa.
            TakeSnapshot(state, entry.Id);

            var incoming = outcome.Decoded.Profiles;
            var applied = _fetcher.Apply(
                state.Profiles.Where(p => !p.IsAwg).Select(p => p.Node),
                entry.Id,
                entry.Group,
                incoming);

            MergeProfiles(state, applied.Profiles);

            entry.NodeCount = applied.Profiles.Count(p => p.SubscriptionId == entry.Id);
            entry.AddedLastUpdate = applied.Added;
            entry.RemovedLastUpdate = applied.Removed;
            entry.LastUpdateUtc = DateTime.UtcNow;
            entry.LastError = string.Empty;
            entry.ContentLength = outcome.ContentLength;

            foreach (var warning in applied.Warnings)
            {
                _log.Warn("sub: " + warning);
            }

            _log.Info($"sub: {entry.Id} обновлена — узлов {entry.NodeCount} (+{applied.Added} / -{applied.Removed})");
            ok++;
        }

        Save(state);
        return ok;
    }

    public bool Remove(LinuxState state, string idOrName, out string message)
    {
        var entry = Find(state, idOrName);

        if (entry == null)
        {
            message = "Подписка не найдена";
            return false;
        }

        var removed = state.Profiles.RemoveAll(p => !p.IsAwg &&
            string.Equals(p.Node.SubscriptionId, entry.Id, StringComparison.OrdinalIgnoreCase));

        state.SubscriptionSnapshots.RemoveAll(s => string.Equals(s.SubscriptionId, entry.Id, StringComparison.OrdinalIgnoreCase));
        state.Subscriptions.Remove(entry);
        _secrets.Remove(entry.Id);
        Save(state);

        message = $"Удалено: {entry.Id} «{entry.Name}», профилей: {removed}";
        _log.Info("sub: " + message);
        return true;
    }

    public bool Rollback(LinuxState state, string idOrName, out string message)
    {
        var entry = Find(state, idOrName);

        if (entry == null)
        {
            message = "Подписка не найдена";
            return false;
        }

        var snapshot = state.SubscriptionSnapshots.FirstOrDefault(s =>
            string.Equals(s.SubscriptionId, entry.Id, StringComparison.OrdinalIgnoreCase));

        if (snapshot == null || snapshot.Profiles.Count == 0)
        {
            message = "Снимок для отката отсутствует";
            return false;
        }

        state.Profiles.RemoveAll(p => !p.IsAwg &&
            string.Equals(p.Node.SubscriptionId, entry.Id, StringComparison.OrdinalIgnoreCase));

        state.Profiles.AddRange(snapshot.Profiles);
        entry.NodeCount = snapshot.Profiles.Count;
        Save(state);

        message = $"Откат выполнен: {entry.Id} «{entry.Name}», профилей восстановлено: {snapshot.Profiles.Count} " +
                  $"(снимок {snapshot.TakenUtc:yyyy-MM-dd HH:mm} UTC)";
        _log.Info("sub: " + message);
        return true;
    }

    private string? SafeUrl(string subscriptionId)
    {
        try
        {
            return _secrets.Get(subscriptionId);
        }
        catch
        {
            return null;
        }
    }

    private void TakeSnapshot(LinuxState state, string subscriptionId)
    {
        var current = state.Profiles
            .Where(p => !p.IsAwg && string.Equals(p.Node.SubscriptionId, subscriptionId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        state.SubscriptionSnapshots.RemoveAll(s =>
            string.Equals(s.SubscriptionId, subscriptionId, StringComparison.OrdinalIgnoreCase));

        if (current.Count == 0)
        {
            return;
        }

        state.SubscriptionSnapshots.Add(new SubscriptionSnapshot
        {
            SubscriptionId = subscriptionId,
            TakenUtc = DateTime.UtcNow,
            Profiles = Clone(current)
        });
    }

    private void MergeProfiles(LinuxState state, IEnumerable<VlessProfile> applied)
    {
        var existingByNodeId = state.Profiles
            .Where(p => !p.IsAwg)
            .ToDictionary(p => p.Node.Id, StringComparer.OrdinalIgnoreCase);

        var rebuilt = new List<LinuxProfile>();

        // Резервируем занятые порты, чтобы двум новым узлам не достался один и тот же.
        var used = new HashSet<int>(
            state.Profiles.SelectMany(p => new[] { p.SocksPort, p.HttpPort }).Where(p => p > 0));
        var cursor = 10841;

        foreach (var node in applied)
        {
            if (existingByNodeId.TryGetValue(node.Id, out var known))
            {
                known.Node = node;
                rebuilt.Add(known);
                continue;
            }

            var socks = TakePort(ref cursor, used);
            var http = TakePort(ref cursor, used);

            rebuilt.Add(new LinuxProfile
            {
                Node = node,
                SocksPort = socks,
                HttpPort = http,
                Enabled = true,
                Family = "vless"
            });
        }

        // Профили, применённые из подписки, заменяются целиком; остальные не трогаем.
        var appliedIds = applied.Select(p => p.SubscriptionId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        state.Profiles.RemoveAll(p => !p.IsAwg && appliedIds.Contains(p.Node.SubscriptionId ?? string.Empty, StringComparer.OrdinalIgnoreCase));
        state.Profiles.AddRange(rebuilt);
    }

    /// <summary>Следующий свободный порт с учётом уже выданных в этом проходе.</summary>
    private static int TakePort(ref int cursor, HashSet<int> used)
    {
        while (true)
        {
            var candidate = PortAllocator.FindFree(cursor);

            if (used.Add(candidate))
            {
                cursor = candidate + 1;
                return candidate;
            }

            cursor = candidate + 1;
        }
    }

    private static List<LinuxProfile> Clone(List<LinuxProfile> source) =>
        JsonSerializer.Deserialize<List<LinuxProfile>>(JsonSerializer.Serialize(source))
        ?? new List<LinuxProfile>();

    private void Save(LinuxState state)
    {
        if (!_store.Save(state))
        {
            _log.Error("sub: состояние не сохранено");
        }
    }

    /// <summary>Адаптер журнала CLI в интерфейс Core.</summary>
    private sealed class LogAdapter : ILogService
    {
        private readonly AppLog _log;

        public LogAdapter(AppLog log) => _log = log;

        public event Action<LogEntry>? EntryAdded
        {
            add { }
            remove { }
        }

        public LogLevel MinimumLevel { get; set; } = LogLevel.Info;

        public void Write(LogLevel level, LogCategory category, string message, string? detail = null)
        {
            switch (level)
            {
                case LogLevel.Error:
                case LogLevel.Critical:
                    _log.Error(message);
                    break;
                case LogLevel.Warning:
                    _log.Warn(message);
                    break;
                default:
                    _log.Info(message);
                    break;
            }
        }

        public IReadOnlyList<LogEntry> Snapshot() => Array.Empty<LogEntry>();

        public void Clear()
        {
        }
    }
}
