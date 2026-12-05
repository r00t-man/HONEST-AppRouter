using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Honest.AppRouter.Cli;

/// <summary>
/// Отдельное хранилище секретов AmneziaWG (private/preshared key).
///
/// Linux: каталог /etc/honest-approuter/secrets (0700, root:honest-approuter), файл 0600.
/// Ключи не попадают в state.json, в журналы, в аргументы процессов и в конфигурацию до запуска.
/// Защита основана на правах Unix — шифрование не применяется (задокументировано в отчёте).
/// </summary>
internal sealed class AwgSecretStore
{
    private readonly AppLog _log;
    private readonly string _directory;
    private readonly string _file;
    private readonly Dictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);

    public AwgSecretStore(AppLog log, string? directory = null)
    {
        _log = log;
        _directory = directory ?? Path.Combine(
            Path.GetDirectoryName(LinuxPaths.StateFile) ?? "/etc/honest-approuter", "secrets");
        _file = Path.Combine(_directory, "awg-secrets.json");
    }

    public string FilePath => _file;

    public void Initialize()
    {
        Directory.CreateDirectory(_directory);

        try
        {
            File.SetUnixFileMode(_directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            if (!File.Exists(_file))
            {
                File.WriteAllText(_file, "{}");
                File.SetUnixFileMode(_file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (Exception ex)
        {
            _log.Warn("awg: не удалось выставить права на хранилище секретов: " + ex.Message);
        }
    }

    public void Set(string profileId, string? privateKey, string? presharedKey)
    {
        Initialize();
        Load();

        if (string.IsNullOrEmpty(privateKey) && string.IsNullOrEmpty(presharedKey))
        {
            return;
        }

        var entry = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrEmpty(privateKey))
        {
            entry["private"] = privateKey!;
        }

        if (!string.IsNullOrEmpty(presharedKey))
        {
            entry["preshared"] = presharedKey!;
        }

        _cache[profileId] = JsonSerializer.Serialize(entry);
        Persist();
    }

    public (string? PrivateKey, string? PresharedKey) Get(string profileId)
    {
        Load();

        if (!_cache.TryGetValue(profileId, out var json))
        {
            return (null, null);
        }

        try
        {
            var entry = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return (entry?.GetValueOrDefault("private"), entry?.GetValueOrDefault("preshared"));
        }
        catch
        {
            return (null, null);
        }
    }

    public bool Remove(string profileId)
    {
        Load();

        if (!_cache.Remove(profileId))
        {
            return false;
        }

        Persist();
        return true;
    }

    private void Load()
    {
        if (_cache.Count > 0 || !File.Exists(_file))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_file);

            foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new())
            {
                _cache[pair.Key] = pair.Value;
            }
        }
        catch (Exception ex)
        {
            _log.Warn("awg: не удалось прочитать хранилище секретов: " + ex.Message);
        }
    }

    private void Persist()
    {
        try
        {
            var json = JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = false });
            File.WriteAllText(_file, json);
            File.SetUnixFileMode(_file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex)
        {
            _log.Warn("awg: не удалось сохранить секреты: " + ex.Message);
        }
    }
}
