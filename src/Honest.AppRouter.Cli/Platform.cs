using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Honest.AppRouter.Cli;

/// <summary>Стандартные каталоги Linux-редакции.</summary>
public static class LinuxPaths
{
    public const string Product = "honest-approuter";

    public static string Etc => "/etc/honest-approuter";

    public static string StateFile => Path.Combine(Etc, "state.json");

    public static string OptRoot => "/opt/honest-approuter";

    public static string XrayBinary => Path.Combine(OptRoot, "xray", "xray");

    public static string XrayAssets => Path.Combine(OptRoot, "xray");

    public static string VarLib => "/var/lib/honest-approuter";

    public static string LogDirectory => "/var/log/honest-approuter";

    public static string LogFile => Path.Combine(LogDirectory, "har.log");

    public static string RuntimeDirectory => "/run/honest-approuter";

    public static string SocketPath => Path.Combine(RuntimeDirectory, "control.sock");

    public static string BackupDirectory => Path.Combine(VarLib, "backups");

    public static string AptDropIn => "/etc/apt/apt.conf.d/99-honest-approuter";

    public static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Пользовательский режим: каталоги в профиле (если нет root).</summary>
    public static bool IsElevated => Environment.UserName == "root" || NativeMethods.geteuid() == 0;

    private static bool? _systemPathsUsable;

    /// <summary>
    /// Системные каталоги доступны на запись (root или член группы honest-approuter).
    /// Демон и CLI обязаны видеть одно и то же состояние, поэтому путь выбирается
    /// по фактическому праву записи, а не по имени пользователя.
    /// </summary>
    public static bool SystemPathsUsable
    {
        get
        {
            if (_systemPathsUsable.HasValue)
            {
                return _systemPathsUsable.Value;
            }

            try
            {
                Directory.CreateDirectory(Etc);
                var probe = Path.Combine(Etc, ".har-write-test");
                File.WriteAllText(probe, "probe");
                File.Delete(probe);
                _systemPathsUsable = true;
            }
            catch
            {
                _systemPathsUsable = false;
            }

            return _systemPathsUsable.Value;
        }
    }

    public static string WritableEtc => SystemPathsUsable ? Etc : Path.Combine(UserHome, ".config", Product);

    public static string LocalStateFile => Path.Combine(WritableEtc, "state.json");

    /// <summary>Каталог временных конфигураций: /run при наличии прав, иначе /tmp.</summary>
    public static string WritableRuntime
    {
        get
        {
            if (SystemPathsUsable)
            {
                try
                {
                    Directory.CreateDirectory(RuntimeDirectory);
                    return RuntimeDirectory;
                }
                catch
                {
                    // нет прав на /run — используем /tmp
                }
            }

            var fallback = Path.Combine(Path.GetTempPath(), "har-" + Environment.UserName);
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}

public static class NativeMethods
{
    [DllImport("libc", SetLastError = true)]
    public static extern uint geteuid();

    [DllImport("libc", SetLastError = true)]
    public static extern int chmod(string path, uint mode);
}

/// <summary>Минимальный ANSI-помощник: TrueColor с откатом на 256 цветов.</summary>
public static class Ansi
{
    public static bool UseColor { get; set; } = true;

    public static bool TrueColor { get; set; } = true;

    public static bool Utf8 { get; set; } = true;

    public static string Rgb(byte r, byte g, byte b) => UseColor ? $"\u001b[38;2;{r};{g};{b}m" : string.Empty;

    public static string BgRgb(byte r, byte g, byte b) => UseColor ? $"\u001b[48;2;{r};{g};{b}m" : string.Empty;

    public const string Reset = "\u001b[0m";

    public const string Bold = "\u001b[1m";

    public const string Dim = "\u001b[2m";

    public static readonly string Bg = BgRgb(0x15, 0x15, 0x2D);

    public static readonly string Surface = BgRgb(0x25, 0x23, 0x43);

    public static readonly string Primary = Rgb(0xB8, 0xB4, 0xF4);

    public static readonly string Purple = Rgb(0x88, 0x73, 0xDA);

    public static readonly string Cyan = Rgb(0x00, 0xD9, 0xFF);

    public static readonly string Magenta = Rgb(0xFF, 0x36, 0xAD);

    public static readonly string Gold = Rgb(0xFF, 0xAD, 0x19);

    public static readonly string Green = Rgb(0x32, 0xD5, 0x83);

    public static readonly string Red = Rgb(0xFF, 0x52, 0x77);

    public static readonly string Text = Rgb(0xED, 0xEA, 0xF5);

    public static readonly string Muted = Rgb(0x9A, 0x93, 0xA8);

    /// <summary>Длина строки без ESC-последовательностей.</summary>
    public static int VisibleLength(string text)
    {
        var length = 0;
        var skipping = false;

        foreach (var ch in text)
        {
            if (ch == '\u001b')
            {
                skipping = true;
                continue;
            }

            if (skipping)
            {
                if (ch == 'm')
                {
                    skipping = false;
                }

                continue;
            }

            length++;
        }

        return length;
    }

    public static string Pad(string text, int width)
    {
        var visible = VisibleLength(text);
        return visible >= width ? text : text + new string(' ', width - visible);
    }

    public static string Truncate(string text, int width)
    {
        if (VisibleLength(text) <= width)
        {
            return text;
        }

        var builder = new StringBuilder();
        var visible = 0;
        var skipping = false;

        foreach (var ch in text)
        {
            if (ch == '\u001b')
            {
                skipping = true;
                builder.Append(ch);
                continue;
            }

            if (skipping)
            {
                builder.Append(ch);
                if (ch == 'm')
                {
                    skipping = false;
                }

                continue;
            }

            if (visible >= width - 1)
            {
                break;
            }

            builder.Append(ch);
            visible++;
        }

        return builder + "…" + Reset;
    }
}

/// <summary>Журнал приложения: файл + кольцевой буфер для TUI.</summary>
public sealed class AppLog
{
    private readonly object _sync = new();
    private readonly List<string> _ring = new();
    private readonly bool _toFile;

    public AppLog(bool toFile = true)
    {
        _toFile = toFile && LinuxPaths.IsElevated;

        if (_toFile)
        {
            try
            {
                Directory.CreateDirectory(LinuxPaths.LogDirectory);
            }
            catch
            {
                _toFile = false;
            }
        }
    }

    public void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level,-5}] {message}";

        lock (_sync)
        {
            _ring.Add(line);

            if (_ring.Count > 500)
            {
                _ring.RemoveAt(0);
            }

            if (_toFile)
            {
                try
                {
                    File.AppendAllText(LinuxPaths.LogFile, line + Environment.NewLine);
                }
                catch
                {
                    // журнал не должен ронять приложение
                }
            }
        }
    }

    public void DebugLine(string message) => Write("DEBUG", message);

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message) => Write("ERROR", message);

    public IReadOnlyList<string> Tail(int count)
    {
        lock (_sync)
        {
            return _ring.TakeLast(count).ToList();
        }
    }
}

/// <summary>Хранилище состояния с правами 0600 и атомарной записью.</summary>
public sealed class StateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly AppLog _log;

    public StateStore(AppLog log)
    {
        _log = log;
        // HAR_STATE позволяет разделить состояние между пользователем и root (sudo).
        Path = Environment.GetEnvironmentVariable("HAR_STATE") ?? LinuxPaths.LocalStateFile;
    }

    public string Path { get; }

    public LinuxState Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return new LinuxState();
            }

            var json = File.ReadAllText(Path);
            var state = JsonSerializer.Deserialize<LinuxState>(json, Options) ?? new LinuxState();
            HydrateFromPayload(state);

            // Автомиграция: файл SchemaVersion 1 обновляется до 2 при первом чтении,
            // чтобы payload сохранялся даже если пользователь ничего не менял.
            if (state.SchemaVersion < 2)
            {
                try
                {
                    Save(state);
                }
                catch
                {
                    // Неудачная автомиграция не должна блокировать чтение.
                }
            }

            return state;
        }
        catch (Exception ex)
        {
            _log.Error($"Не удалось прочитать состояние: {ex.Message}");
            return new LinuxState();
        }
    }

    /// <summary>Выставляет группу honest-approuter, если она существует (для доступа из CLI).</summary>
    private static void HardGroup(string path)
    {
        try
        {
            var directory = new DirectoryInfo(System.IO.Path.GetDirectoryName(path) ?? "/");
            var groupName = "honest-approuter";
            var startInfo = new System.Diagnostics.ProcessStartInfo("chgrp", $"{groupName} \"{path}\"")
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };

            using var process = System.Diagnostics.Process.Start(startInfo);

            process?.WaitForExit(2000);
        }
        catch
        {
            // группа недоступна — права остаются владельцу
        }
    }

    /// <summary>
    /// Миграция SchemaVersion 1 → 2: AWG-настройки дублируются в непрозрачный payload.
    /// Поле Awg сохраняется для обратной совместимости: старая версия не теряет данные.
    /// </summary>
    public static void MigrateToV2(LinuxState state)
    {
        foreach (var profile in state.Profiles)
        {
            if (profile.Awg == null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(profile.ProtocolPayload))
            {
                profile.ProtocolPayload = JsonSerializer.Serialize(profile.Awg);
            }
        }

        if (state.SchemaVersion < 2)
        {
            state.SchemaVersion = 2;
        }
    }

    /// <summary>Гидратация payload обратно в типизированные настройки после чтения.</summary>
    public static void HydrateFromPayload(LinuxState state)
    {
        foreach (var profile in state.Profiles)
        {
            if (profile.Awg != null || string.IsNullOrWhiteSpace(profile.ProtocolPayload))
            {
                continue;
            }

            if (!string.Equals(profile.Family, "awg", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                profile.Awg = JsonSerializer.Deserialize<Honest.AppRouter.Core.Multicore.AmneziaWgProfileSettings>(profile.ProtocolPayload);
            }
            catch
            {
                // Повреждённый payload не должен ломать чтение состояния.
            }
        }
    }
    public bool Save(LinuxState state)
    {
        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path)!;
            Directory.CreateDirectory(directory);

            // Групповой доступ сохраняется: состояние читают пользователи из honest-approuter.
            // 0660 для файла и 0770 для каталога — без world-readable.
            Harden(directory, 0x1F8 /* 0770 */);
            HardGroup(directory);

            MigrateToV2(state);

            var temp = Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, Options));
            Harden(temp, 0x1B0 /* 0660 */);
            HardGroup(temp);
            File.Move(temp, Path, overwrite: true);
            Harden(Path, 0x1B0);
            HardGroup(Path);
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"Не удалось сохранить состояние: {ex.Message}");
            return false;
        }
    }

    /// <summary>Ограничивает права файла (chmod). Не заявляем о шифровании — только права.</summary>
    public static void Harden(string path, uint mode)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                NativeMethods.chmod(path, mode);
            }
        }
        catch
        {
            // права выставит администратор
        }
    }
}
