using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Honest.AppRouter.Cli;

/// <summary>
/// Отдельное хранилище URL подписок (секрет).
///
/// Linux: каталог /etc/honest-approuter/secrets (0700, root:honest-approuter), файл 0600.
/// URL не попадает в state.json, журналы, обычные экспорты и аргументы процессов.
/// Защита основана на правах Unix — шифрование не применяется (Windows использует DPAPI).
/// </summary>
internal sealed class SubscriptionSecretStore
{
    private readonly AppLog _log;
    private readonly string _directory;
    private readonly string _file;
    private Dictionary<string, string>? _cache;

    public SubscriptionSecretStore(AppLog log, string? directory = null)
    {
        _log = log;
        _directory = directory ?? Path.Combine(
            Path.GetDirectoryName(LinuxPaths.StateFile) ?? "/etc/honest-approuter", "secrets");
        _file = Path.Combine(_directory, "subscriptions.json");
    }

    public string FilePath => _file;

    public void Initialize()
    {
        try
        {
            Directory.CreateDirectory(_directory);

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            if (!File.Exists(_file))
            {
                File.WriteAllText(_file, "{}");

                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(_file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn("sub: не удалось подготовить хранилище URL: " + ex.Message);
        }
    }

    public void Set(string subscriptionId, string url)
    {
        var map = Load();
        map[subscriptionId] = url;
        Save(map);
    }

    public string? Get(string subscriptionId)
    {
        var map = Load();
        return map.TryGetValue(subscriptionId, out var url) ? url : null;
    }

    public bool Remove(string subscriptionId)
    {
        var map = Load();

        if (!map.Remove(subscriptionId))
        {
            return false;
        }

        Save(map);
        return true;
    }

    public int Count => Load().Count;

    private Dictionary<string, string> Load()
    {
        if (_cache != null)
        {
            return _cache;
        }

        try
        {
            if (File.Exists(_file))
            {
                var json = File.ReadAllText(_file);
                _cache = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                         ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                _cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex)
        {
            _log.Warn("sub: хранилище URL не прочитано: " + ex.Message);
            _cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        return _cache;
    }

    private void Save(Dictionary<string, string> map)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(tmp, _file, overwrite: true);
            _cache = map;
        }
        catch (Exception ex)
        {
            _log.Error("sub: не удалось сохранить URL подписки: " + ex.Message);
            throw;
        }
    }

    /// <summary>Безопасное представление URL: только схема и хост, без пути и токена.</summary>
    public static string Mask(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return "—";
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.Scheme + "://" + uri.Host + "/…"
            : "…";
    }
}
