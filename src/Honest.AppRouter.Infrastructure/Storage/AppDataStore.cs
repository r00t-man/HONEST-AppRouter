using System.Text.Json;
using System.Text.Json.Serialization;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Services;

namespace Honest.AppRouter.Infrastructure.Storage;

/// <summary>
/// Атомарное JSON-хранилище состояния приложения. Секреты (URL подписок) шифруются DPAPI
/// при сохранении и расшифровываются при загрузке; прежняя версия файла сохраняется как backup.
/// </summary>
public sealed class AppDataStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly ISecretProtector _protector;
    private readonly ILogService? _log;

    public AppDataStore(ISecretProtector protector, ILogService? log = null)
    {
        _protector = protector;
        _log = log;
    }

    public AppDatabase Load()
    {
        AppPaths.EnsureCreated();

        if (!File.Exists(AppPaths.DatabaseFile))
        {
            return new AppDatabase();
        }

        try
        {
            var json = File.ReadAllText(AppPaths.DatabaseFile);
            var database = JsonSerializer.Deserialize<AppDatabase>(json, Options) ?? new AppDatabase();
            RestoreSecrets(database);
            _log?.Write(LogLevel.Info, LogCategory.System,
                $"Состояние загружено: профилей {database.Profiles.Count}, прокси {database.Proxies.Count}, правил {database.Rules.Count}.");
            return database;
        }
        catch (Exception ex)
        {
            _log?.Write(LogLevel.Error, LogCategory.System, "Не удалось прочитать базу настроек.", ex.Message);

            if (File.Exists(AppPaths.DatabaseBackupFile))
            {
                try
                {
                    var backup = JsonSerializer.Deserialize<AppDatabase>(File.ReadAllText(AppPaths.DatabaseBackupFile), Options);
                    if (backup != null)
                    {
                        RestoreSecrets(backup);
                        _log?.Write(LogLevel.Warning, LogCategory.System, "Загружена резервная копия состояния.");
                        return backup;
                    }
                }
                catch (Exception backupEx)
                {
                    _log?.Write(LogLevel.Error, LogCategory.System, "Резервная копия тоже повреждена.", backupEx.Message);
                }
            }

            return new AppDatabase();
        }
    }

    public bool Save(AppDatabase database)
    {
        try
        {
            AppPaths.EnsureCreated();
            ProtectSecrets(database);

            var json = JsonSerializer.Serialize(database, Options);
            var temp = AppPaths.DatabaseFile + ".tmp";
            File.WriteAllText(temp, json);

            if (File.Exists(AppPaths.DatabaseFile))
            {
                File.Copy(AppPaths.DatabaseFile, AppPaths.DatabaseBackupFile, overwrite: true);
            }

            File.Move(temp, AppPaths.DatabaseFile, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            _log?.Write(LogLevel.Error, LogCategory.System, "Не удалось сохранить состояние.", ex.Message);
            return false;
        }
    }

    private void ProtectSecrets(AppDatabase database)
    {
        foreach (var subscription in database.Subscriptions)
        {
            if (!string.IsNullOrEmpty(subscription.Url) && _protector.IsAvailable)
            {
                subscription.UrlProtected = _protector.Protect(subscription.Url) ?? string.Empty;
            }
        }
    }

    private void RestoreSecrets(AppDatabase database)
    {
        foreach (var subscription in database.Subscriptions)
        {
            if (!string.IsNullOrEmpty(subscription.UrlProtected))
            {
                subscription.Url = _protector.Unprotect(subscription.UrlProtected)
                    ?? _protector.Unprotect(subscription.UrlProtected) ?? string.Empty;

                if (string.IsNullOrEmpty(subscription.Url))
                {
                    _log?.Write(LogLevel.Warning, LogCategory.Security,
                        $"URL подписки «{subscription.Name}» не удалось расшифровать — требуется повторный ввод.");
                }
            }
        }
    }
}
