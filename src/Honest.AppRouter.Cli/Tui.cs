using System.Text;
using Honest.AppRouter.Core.Models;
using Honest.AppRouter.Core.Net;
using Honest.AppRouter.Core.Parsing;
using Honest.AppRouter.Core.Multicore;
using Honest.AppRouter.Network;

namespace Honest.AppRouter.Cli;

/// <summary>
/// Интерактивный TUI. Реализован собственным ANSI-рендерером: так одинаково работают
/// заголовок, боковое меню, таблицы и подвал на любом терминале (MobaXterm, Windows Terminal,
/// tmux), а зависимости остаются минимальными. TrueColor с откатом на 256 цветов.
/// </summary>
public static class Tui
{
    private static readonly AppLog Log = new();

    private static readonly (string Key, string Title)[] Sections =
    {
        ("connect", "Подключение"),
        ("subs", "Подписки"),
        ("profiles", "Профили"),
        ("link", "Вставить/проверить ссылку"),
        ("modules", "Модули протоколов"),
        ("doctor", "Диагностика"),
        ("settings", "Настройки режима"),
        ("engines", "VPN-движки"),
        ("proxies", "Локальные прокси"),
        ("rules", "Правила"),
        ("apt", "APT-маршрут"),
        ("run", "Запуск команды"),
        ("logs", "Журнал"),
        ("overview", "Обзор"),
        ("about", "О программе")
    };

    private static int _menuIndex;

    private static string _lastInspection = string.Empty;
    private static int _itemIndex;
    private static bool _listFocus;
    private static string _statusValue = "Готово";
    private static readonly Dictionary<string, string> SectionMessages = new(StringComparer.Ordinal);
    private static string _status
    {
        get => _statusValue;
        set
        {
            _statusValue = value;

            if (_menuIndex >= 0 && _menuIndex < Sections.Length)
            {
                SectionMessages[Sections[_menuIndex].Key] = value;
            }
        }
    }
    private static bool _running = true;
    private static List<string> _doctorCache = new();

    public static async Task<int> RunAsync()
    {
        if (Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("TUI требует интерактивный терминал. Используйте: har --help");
            return 3;
        }

        Ansi.TrueColor = Environment.GetEnvironmentVariable("COLORTERM")?.Contains("truecolor") == true
                         || (Environment.GetEnvironmentVariable("TERM") ?? string.Empty).Contains("256");
        Ansi.UseColor = Environment.GetEnvironmentVariable("NO_COLOR") == null;

        var state = new StateStore(Log).Load();

        Console.Write("\u001b[?1049h");   // alternate screen
        Console.Write("\u001b[?25l");     // hide cursor
        Console.Write("\u001b[2J");

        try
        {
            var lastRefresh = DateTime.MinValue;
            Render(state);

            while (_running)
            {
                // Перерисовываем только по событию: непрерывный redraw даёт мерцание в терминале.
                if (!Console.KeyAvailable)
                {
                    await Task.Delay(80).ConfigureAwait(false);
                    continue;
                }

                var key = Console.ReadKey(intercept: true);

                switch (key.Key)
                {
                    case ConsoleKey.Q:
                        _running = false;
                        break;

                    case ConsoleKey.Escape:
                        if (_listFocus)
                        {
                            _listFocus = false;
                            _status = "Фокус возвращён в меню";
                        }
                        else
                        {
                            _running = false;
                        }
                        break;

                    case ConsoleKey.UpArrow:
                        Move(-1, state);
                        break;

                    case ConsoleKey.DownArrow:
                        Move(1, state);
                        break;

                    case ConsoleKey.Tab:
                        _listFocus = !_listFocus;
                        _itemIndex = ClampItemIndex(state);
                        _status = _listFocus ? "Фокус: содержимое" : "Фокус: меню";
                        break;

                    case ConsoleKey.LeftArrow:
                        _listFocus = false;
                        _status = "Фокус: меню";
                        break;

                    case ConsoleKey.RightArrow:
                        _listFocus = true;
                        _itemIndex = ClampItemIndex(state);
                        _status = "Фокус: содержимое";
                        break;

                    case ConsoleKey.Enter:
                        await HandleEnterAsync(state).ConfigureAwait(false);
                        break;

                    case ConsoleKey.F5:
                        state = RefreshState(state, ref lastRefresh);
                        _status = "Обновлено";
                        break;

                    default:
                        await HandleKeyAsync(key, state).ConfigureAwait(false);
                        break;
                }

                // Обновляем состояние (могло измениться) и перерисовываем один раз.
                state = new StateStore(Log).Load();
                _itemIndex = ClampItemIndex(state);
                Render(state);
            }
        }
        finally
        {
            Console.Write("\u001b[?25h");
            Console.Write("\u001b[?1049l");
            Console.WriteLine("HONEST AppRouter · Linux Edition — выход. Xray и прокси продолжают работать в демоне.");
        }

        return 0;
    }

    private static LinuxState RefreshState(LinuxState state, ref DateTime lastRefresh)
    {
        lastRefresh = DateTime.UtcNow;
        return new StateStore(Log).Load();
    }

    private static void Move(int delta, LinuxState? state = null)
    {
        if (_listFocus)
        {
            var count = state == null ? int.MaxValue : ItemCount(Sections[_menuIndex].Key, state);
            _itemIndex = count == int.MaxValue
                ? Math.Max(0, _itemIndex + delta)
                : TuiNavigation.Move(_itemIndex, delta, count);
            return;
        }

        _menuIndex = TuiNavigation.Move(_menuIndex, delta, Sections.Length);
        _itemIndex = 0;
        _statusValue = $"Раздел: {Sections[_menuIndex].Title}";
    }

    private static int ItemCount(string section, LinuxState state) => section switch
    {
        "subs" => state.Subscriptions.Count,
        "profiles" or "proxies" or "apt" => state.Profiles.Count,
        "rules" => state.Rules.Count,
        _ => 0
    };

    private static int ClampItemIndex(LinuxState state)
    {
        var count = ItemCount(Sections[_menuIndex].Key, state);
        return count == 0 ? 0 : Math.Clamp(_itemIndex, 0, count - 1);
    }

    private static async Task HandleEnterAsync(LinuxState state)
    {
        if (!_listFocus)
        {
            _listFocus = true;
            _itemIndex = ClampItemIndex(state);
            _status = "Фокус: содержимое. Esc — вернуться в меню";
            return;
        }

        var section = Sections[_menuIndex].Key;

        if (section == "link")
        {
            await InspectAsync(state).ConfigureAwait(false);
            return;
        }

        if (section == "profiles" && state.Profiles.Count > 0)
        {
            var profile = state.Profiles[ClampItemIndex(state)];
            _status = $"Выбран профиль «{profile.DisplayName}»";
            return;
        }

        if (section == "subs" && state.Subscriptions.Count > 0)
        {
            var subscription = state.Subscriptions[ClampItemIndex(state)];
            _status = $"Выбрана подписка «{subscription.Name}»";
            return;
        }

        _status = "Для этого раздела отдельного действия Enter нет";
    }

    /// <summary>Скрытый ввод строки: символы не отображаются (URL, ссылки).</summary>
    private static string? ReadSecretLine(string prompt)
    {
        Console.WriteLine();
        Console.Write(prompt);

        var buffer = new System.Text.StringBuilder();

        while (true)
        {
            var key = Console.ReadKey(intercept: true);

            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return buffer.ToString();
            }

            if (key.Key == ConsoleKey.Escape)
            {
                Console.WriteLine();
                return null;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                    Console.Write("\b \b");
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
                Console.Write('*');
            }
        }
    }

    /// <summary>Инспектор ссылок: офлайн-разбор и опциональный импорт.</summary>
    /// <summary>
    /// Инспектор ссылок: офлайн-разбор (текст, Base64/Base64URL, JSON-массив Xray-конфигов),
    /// сводка до сохранения, затем импорт по подтверждению. URL и ссылки вводятся скрыто.
    /// </summary>
    private static async Task InspectAsync(LinuxState state)
    {
        var input = ReadSecretLine("Вставьте URL подписки или VLESS-ссылки (Esc — отмена): ");

        if (input == null)
        {
            _status = "ввод отменён";
            return;
        }

        input = input.Trim();

        if (input.Length == 0)
        {
            _status = "пустой ввод";
            return;
        }

        if (input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            await AddSubscriptionFromUrlAsync(state, input).ConfigureAwait(false);
            return;
        }

        var decoded = SubscriptionDecoder.Decode(input);

        if (decoded.Profiles.Count == 0)
        {
            _lastInspection = "не распознано: " + (decoded.Errors.FirstOrDefault() ?? "нет ни одного узла");
            _status = _lastInspection;
            return;
        }

        var known = state.Profiles.Select(p => p.Node.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newNodes = decoded.Profiles.Count(p => !known.Contains(p.Id));
        var duplicates = decoded.Profiles.Count - newNodes;
        var transports = string.Join(", ", decoded.Profiles
            .GroupBy(p => p.Transport)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key}×{g.Count()}"));

        var format = decoded.IsBase64 ? "Base64" : JsonSubscriptionDecoder.LooksLikeJson(input) ? "JSON" : "текст";

        _lastInspection = $"формат {format} · узлов {decoded.Profiles.Count} · новых {newNodes}" +
                          (duplicates > 0 ? $" · уже есть {duplicates}" : string.Empty);

        Console.WriteLine();
        Console.WriteLine("  ── результат разбора ──");
        Console.WriteLine($"  Формат:      {format}");
        Console.WriteLine($"  Узлов:       {decoded.Profiles.Count} (новых {newNodes}, уже есть {duplicates})");
        Console.WriteLine($"  Транспорты:  {transports}");
        Console.WriteLine($"  Предупрежд.: {decoded.Warnings.Count} · ошибок: {decoded.Errors.Count}");
        Console.WriteLine();

        foreach (var profile in decoded.Profiles.Take(6))
        {
            Console.WriteLine($"    · {profile.Name} — {profile.Transport}/{profile.Security}");
        }

        if (decoded.Profiles.Count > 6)
        {
            Console.WriteLine($"    … и ещё {decoded.Profiles.Count - 6}");
        }

        foreach (var warning in decoded.Warnings.Take(2))
        {
            Console.WriteLine("  ! " + warning);
        }

        foreach (var error in decoded.Errors.Take(3))
        {
            Console.WriteLine("  x " + error);
        }

        Console.WriteLine();
        Console.Write("  a — импортировать · Esc — отмена: ");
        var answer = Console.ReadKey(intercept: true);
        Console.WriteLine();

        if (char.ToLowerInvariant(answer.KeyChar) != 'a')
        {
            _status = "импорт отменён";
            return;
        }

        if (newNodes == 0)
        {
            _status = "Все узлы уже есть в профилях — импорт не требуется";
            return;
        }

        var before = state.Profiles.Count;
        var code = Program.ImportProfiles(state, new StateStore(Log), input);
        var dedupe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removed = state.Profiles.Where(p => !dedupe.Add(p.Node.Id)).ToList();

        if (removed.Count > 0)
        {
            foreach (var duplicate in removed)
            {
                state.Profiles.Remove(duplicate);
            }

            new StateStore(Log).Save(state);
        }

        _status = code == 0
            ? $"импортировано: +{state.Profiles.Count - before + removed.Count} (дубликатов убрано {removed.Count})"
            : "импорт не выполнен: код " + code;
    }

    /// <summary>Предпросмотр и добавление подписки по URL без раскрытия секрета.</summary>
    private static async Task AddSubscriptionFromUrlAsync(LinuxState state, string url)
    {
        if (!LinuxPaths.IsElevated)
        {
            _status = "URL подписки хранится в secrets 0600: запустите TUI через sudo";
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            _status = "URL должен начинаться с http:// или https://";
            return;
        }

        var service = new SubscriptionService(Log, new StateStore(Log), CreateSecrets());
        _status = $"Проверка подписки {uri.Scheme}://{uri.Host}/…";
        Render(state);
        var preview = await service.PreviewAsync(url, CancellationToken.None).ConfigureAwait(false);

        if (!preview.Success || preview.Decoded == null)
        {
            _lastInspection = "подписка не сохранена: " + preview.Error;
            _status = _lastInspection;
            return;
        }

        var transports = string.Join(", ", preview.Decoded.Profiles
            .GroupBy(p => p.Transport)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key}×{g.Count()}"));

        Console.WriteLine();
        Console.WriteLine("  ── предпросмотр подписки ──");
        Console.WriteLine($"  Источник:     {uri.Scheme}://{uri.Host}/…");
        Console.WriteLine($"  Узлов:        {preview.Decoded.Profiles.Count}");
        Console.WriteLine($"  Транспорты:   {transports}");
        Console.WriteLine($"  Предупрежд.:  {preview.Decoded.Warnings.Count} · ошибок: {preview.Decoded.Errors.Count}");

        foreach (var profile in preview.Decoded.Profiles.Take(6))
        {
            Console.WriteLine($"    · {profile.Name} — {profile.Transport}/{profile.Security}");
        }

        if (preview.Decoded.Profiles.Count > 6)
        {
            Console.WriteLine($"    … и ещё {preview.Decoded.Profiles.Count - 6}");
        }

        Console.WriteLine();
        Console.Write("  a — сохранить и импортировать · Esc — отмена: ");
        var answer = Console.ReadKey(intercept: true);
        Console.WriteLine();

        if (char.ToLowerInvariant(answer.KeyChar) != 'a')
        {
            _status = "Подписка проверена, сохранение отменено";
            return;
        }

        var entry = service.Add(state, url, null, true, out var message, preview);

        if (entry == null)
        {
            _status = message;
            return;
        }

        _lastInspection = $"подписка «{entry.Name}» · узлов {entry.NodeCount}";

        Console.WriteLine();
        Console.WriteLine($"  Подписка сохранена: {entry.Name}");
        Console.WriteLine($"  Узлов найдено:     {entry.NodeCount}");

        if (!string.IsNullOrWhiteSpace(entry.LastError))
        {
            Console.WriteLine("  Ошибка загрузки:   " + entry.LastError);
        }

        var sample = state.Profiles
            .Where(p => string.Equals(p.Node.SubscriptionId, entry.Id, StringComparison.OrdinalIgnoreCase))
            .Take(5)
            .ToList();

        foreach (var profile in sample)
        {
            Console.WriteLine($"    · {profile.DisplayName} → socks {profile.SocksPort}");
        }

        Console.WriteLine();
        Console.WriteLine("  Обновить: r в разделе «Подписки» · Проверить узел: p в «Профилях»");
        _status = $"подписка «{entry.Name}»: узлов {entry.NodeCount}";
    }
    /// <summary>Добавление подписки из TUI (URL вводится скрыто).</summary>
    private static async Task AddSubscriptionAsync(LinuxState state)
    {
        if (!LinuxPaths.IsElevated)
        {
            _status = "подписки хранятся в secrets 0600: запустите TUI через sudo";
            return;
        }

        var url = ReadSecretLine("URL подписки (Esc — отмена): ");

        if (string.IsNullOrWhiteSpace(url))
        {
            _status = "ввод отменён";
            return;
        }

        await AddSubscriptionFromUrlAsync(state, url.Trim()).ConfigureAwait(false);
    }

    private static SubscriptionSecretStore CreateSecrets()
    {
        var secrets = new SubscriptionSecretStore(Log);
        secrets.Initialize();
        return secrets;
    }

    /// <summary>Включение/выключение модуля AWG из TUI (только по действию пользователя).</summary>
    private static Task AwgToggleAsync(bool enable)
    {
        if (!AwgEngineHost.ModuleInstalled())
        {
            _status = "модуль AWG не установлен (опционален)";
            return Task.CompletedTask;
        }

        if (!LinuxPaths.IsElevated)
        {
            _status = "требуется root: sudo har awg " + (enable ? "enable" : "disable");
            return Task.CompletedTask;
        }

        if (enable)
        {
            AwgEngineHost.ServiceControl("enable");
            AwgEngineHost.ServiceControl("start");
            _status = "AWG включён и запущен";
        }
        else
        {
            AwgEngineHost.ServiceControl("stop");
            AwgEngineHost.ServiceControl("disable");
            _status = "AWG остановлен и выключен";
        }

        return Task.CompletedTask;
    }

    private static async Task HandleKeyAsync(ConsoleKeyInfo key, LinuxState state)
    {
        var section = Sections[_menuIndex].Key;

        // Быстрый переход по цифрам.
        if (key.KeyChar >= '1' && key.KeyChar <= '9')
        {
            _menuIndex = key.KeyChar - '1';
            _itemIndex = 0;
            _statusValue = $"Раздел: {Sections[_menuIndex].Title}";
            return;
        }

        switch (char.ToLowerInvariant(key.KeyChar))
        {
            case 'r' when section == "subs":
                await RefreshSubsAsync(state).ConfigureAwait(false);
                break;

            case 'r' when section == "doctor":
                _doctorCache.Clear();
                _status = "Диагностика обновлена";
                break;

            case 'r':
                _status = "Состояние обновлено с диска";
                break;

            case 'u' when section == "subs":
                await RollbackSubAsync(state).ConfigureAwait(false);
                break;

            case 'd' when section == "subs":
                await DeleteSubAsync(state).ConfigureAwait(false);
                break;

            case 'c' when section == "profiles":
                ConnectSelected(state);
                break;

            case 'x' when section == "profiles":
                StopXray();
                break;

            case 'v' when section == "link":
                await InspectAsync(state).ConfigureAwait(false);
                break;

            case 'w' when section == "subs":
                await AddSubscriptionAsync(state).ConfigureAwait(false);
                break;

            case 'e' when section == "modules":
                await AwgToggleAsync(true).ConfigureAwait(false);
                break;

            case 'x' when section == "modules":
                await AwgToggleAsync(false).ConfigureAwait(false);
                break;

            case 'p' when section == "profiles":
                await TestSelectedAsync(state).ConfigureAwait(false);
                break;

            case 'i' when section == "profiles":
                await ImportAsync(state).ConfigureAwait(false);
                break;

            case 'd' when section == "profiles":
                await RemoveSelectedAsync(state).ConfigureAwait(false);
                break;

            case 's' when section == "connect":
                StartXray(state);
                break;

            case 'x' when section == "connect":
                StopXray();
                break;

            case 'a' when section == "apt":
                ConfigureApt(state);
                break;

            case 'c' when section == "apt":
                ClearApt(state);
                break;

            case 'e' when section == "run":
                _status = "Пример: har run --via <профиль> -- codex";
                break;
        }
    }

    /// <summary>Обновление всех подписок с итогом: узлы, добавленные, удалённые, ошибки.</summary>
    private static async Task RefreshSubsAsync(LinuxState state)
    {
        if (state.Subscriptions.Count == 0)
        {
            _status = "Подписок нет: w — добавить URL";
            return;
        }

        if (!LinuxPaths.IsElevated)
        {
            _status = "URL подписок в secrets 0600: запустите TUI через sudo";
            return;
        }

        _status = "Обновление подписок…";
        Render(state);

        var service = new SubscriptionService(Log, new StateStore(Log), CreateSecrets());
        var ok = await service.RefreshAsync(state, null, true, CancellationToken.None).ConfigureAwait(false);

        var added = state.Subscriptions.Sum(s => s.AddedLastUpdate);
        var removed = state.Subscriptions.Sum(s => s.RemovedLastUpdate);
        var failed = state.Subscriptions.Count(s => !string.IsNullOrWhiteSpace(s.LastError));
        var nodes = state.Subscriptions.Sum(s => s.NodeCount);

        _status = $"Обновлено: {ok} · узлов {nodes} · +{added} / -{removed}" +
                  (failed > 0 ? $" · ошибок {failed}" : string.Empty);
    }

    /// <summary>Откат подписки к предыдущему снимку узлов (с подтверждением).</summary>
    private static Task RollbackSubAsync(LinuxState state)
    {
        if (state.Subscriptions.Count == 0)
        {
            _status = "Подписок нет";
            return Task.CompletedTask;
        }

        if (!LinuxPaths.IsElevated)
        {
            _status = "Откат меняет состояние: запустите TUI через sudo";
            return Task.CompletedTask;
        }

        var target = state.Subscriptions[Math.Clamp(_itemIndex, 0, state.Subscriptions.Count - 1)];

        Console.WriteLine();
        Console.Write($"  Откатить «{target.Name}» к предыдущему снимку? (y/N): ");
        var answer = Console.ReadKey(intercept: true);
        Console.WriteLine();

        if (char.ToLowerInvariant(answer.KeyChar) != 'y')
        {
            _status = "Откат отменён";
            return Task.CompletedTask;
        }

        var service = new SubscriptionService(Log, new StateStore(Log), CreateSecrets());
        service.Rollback(state, target.Id, out var message);
        _status = message;
        return Task.CompletedTask;
    }

    /// <summary>Удаление подписки вместе с её узлами (снимок сохраняется).</summary>
    private static Task DeleteSubAsync(LinuxState state)
    {
        if (state.Subscriptions.Count == 0)
        {
            _status = "Подписок нет";
            return Task.CompletedTask;
        }

        if (!LinuxPaths.IsElevated)
        {
            _status = "Удаление меняет состояние: запустите TUI через sudo";
            return Task.CompletedTask;
        }

        var target = state.Subscriptions[Math.Clamp(_itemIndex, 0, state.Subscriptions.Count - 1)];

        Console.WriteLine();
        Console.Write($"  Удалить «{target.Name}» и её узлы ({target.NodeCount})? (y/N): ");
        var answer = Console.ReadKey(intercept: true);
        Console.WriteLine();

        if (char.ToLowerInvariant(answer.KeyChar) != 'y')
        {
            _status = "Удаление отменено";
            return Task.CompletedTask;
        }

        var service = new SubscriptionService(Log, new StateStore(Log), CreateSecrets());
        service.Remove(state, target.Id, out var message);
        _status = message;
        return Task.CompletedTask;
    }

    /// <summary>Подключение выбранного профиля: включить в состоянии и запустить через демон.</summary>
    private static void ConnectSelected(LinuxState state)
    {
        if (state.Profiles.Count == 0)
        {
            _status = "Нет профилей";
            return;
        }

        var profile = state.Profiles[Math.Clamp(_itemIndex, 0, state.Profiles.Count - 1)];

        if (profile.IsAwg && !AwgEngineHost.ModuleInstalled())
        {
            _status = "AWG-модуль не установлен: профиль недоступен";
            return;
        }

        profile.Enabled = true;
        new StateStore(Log).Save(state);

        var response = ControlClient.IsAvailable ? ControlClient.Send(new ControlRequest { Method = "start" }) : null;
        _status = response?.Message ?? $"«{profile.DisplayName}» включён; демон не запущен: sudo systemctl start honest-approuter";
    }

    private static void StartXray(LinuxState state)
    {
        var response = ControlClient.IsAvailable ? ControlClient.Send(new ControlRequest { Method = "start" }) : null;
        _status = response?.Message ?? "Демон не запущен: sudo systemctl start honest-approuter";
    }

    private static void StopXray()
    {
        var response = ControlClient.IsAvailable ? ControlClient.Send(new ControlRequest { Method = "stop" }) : null;
        _status = response?.Message ?? "Демон не запущен";
    }

    private static async Task TestSelectedAsync(LinuxState state)
    {
        if (state.Profiles.Count == 0)
        {
            _status = "Нет профилей";
            return;
        }

        var profile = state.Profiles[Math.Clamp(_itemIndex, 0, state.Profiles.Count - 1)];
        _status = $"Проверка «{profile.DisplayName}»…";
        Render(state);

        var response = ControlClient.IsAvailable
            ? ControlClient.Send(new ControlRequest { Method = "test", Target = profile.Id }, 120000)
            : null;

        if (response != null)
        {
            _status = response.Message;
            return;
        }

        var engine = new XrayEngine(Log, new StateStore(Log));
        var snapshot = await engine.ProbeAsync(profile, state.Settings).ConfigureAwait(false);
        profile.Health = snapshot;
        profile.LastCheckUtc = DateTime.UtcNow;
        new StateStore(Log).Save(state);
        _status = $"{profile.DisplayName}: {snapshot.Verdict} · {snapshot.LatencyText} · {snapshot.ExitText}";
    }

    private static async Task RemoveSelectedAsync(LinuxState state)
    {
        if (state.Profiles.Count == 0)
        {
            return;
        }

        var profile = state.Profiles[Math.Clamp(_itemIndex, 0, state.Profiles.Count - 1)];
        var confirmed = Prompt($"Удалить «{profile.DisplayName}»? (y/N) ");

        if (!confirmed.Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            _status = "Удаление отменено";
            return;
        }

        state.Profiles.Remove(profile);
        state.Rules.RemoveAll(r => r.ViaProfileId == profile.Id);
        var store = new StateStore(Log);
        store.Save(state);
        _itemIndex = Math.Max(0, _itemIndex - 1);
        _status = "Профиль удалён";
        await Task.CompletedTask;
    }

    private static async Task ImportAsync(LinuxState state)
    {
        await InspectAsync(state).ConfigureAwait(false);
    }

    private static void ConfigureApt(LinuxState state)
    {
        if (state.Profiles.Count == 0)
        {
            _status = "Нет профилей";
            return;
        }

        var profile = state.Profiles[Math.Clamp(_itemIndex, 0, state.Profiles.Count - 1)];
        var result = new AptAdapter(Log).Configure(profile, permanent: true);

        if (result.Ok)
        {
            state.Apt.ViaProfileId = profile.Id;
            new StateStore(Log).Save(state);
        }

        _status = result.Message;
    }

    private static void ClearApt(LinuxState state)
    {
        var result = new AptAdapter(Log).Clear();
        state.Apt.ViaProfileId = null;
        new StateStore(Log).Save(state);
        _status = result.Message;
    }

    private static string Prompt(string label, bool secret = false)
    {
        Console.Write("\u001b[?25h");
        Console.Write("\n" + Ansi.Cyan + label + Ansi.Reset);
        var builder = new StringBuilder();

        while (true)
        {
            var key = Console.ReadKey(intercept: true);

            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Escape)
            {
                builder.Clear();
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (builder.Length > 0)
                {
                    builder.Length--;
                    Console.Write("\b \b");
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                builder.Append(key.KeyChar);
                Console.Write(secret ? "*" : key.KeyChar.ToString());
            }
        }

        Console.WriteLine();
        Console.Write("\u001b[?25l");
        return builder.ToString();
    }

    // ---------- рендер ----------

    private static void Render(LinuxState state)
    {
        var width = Math.Max(1, Console.WindowWidth);
        var height = Math.Max(1, Console.WindowHeight);

        if (width < 64 || height < 16)
        {
            RenderCompact(width, height);
            return;
        }

        var builder = new StringBuilder();
        builder.Append("\u001b[H");

        var inner = width - 2;

        // Заголовок
        builder.Append(Ansi.Surface).Append(Ansi.Reset);
        builder.Append(Ansi.Bold).Append(Ansi.Primary).Append(" HONEST AppRouter").Append(Ansi.Reset);
        builder.Append(Ansi.Muted).Append(" · Linux Edition ").Append(Program.Version).Append(Ansi.Reset);
        builder.Append("   ");
        builder.Append(Ansi.Muted).Append(Environment.MachineName).Append(" · ").Append(Environment.UserName).Append(Ansi.Reset);
        builder.Append("   ");
        builder.Append(Badge(ControlClient.IsAvailable ? "DAEMON" : "DAEMON", ControlClient.IsAvailable ? "green" : "muted"));
        builder.Append(Badge("XRAY", state.Profiles.Any(p => XrayEngine.IsListening(p.SocksPort)) ? "green" : "muted"));
        builder.Append(Badge("EBPF", "muted"));
        var header = builder.ToString().Replace("\u001b[H", string.Empty);
        builder.Clear();
        builder.Append("\u001b[H").Append(Ansi.Truncate(header, width - 1)).Append("\u001b[K").AppendLine();

        builder.Append(Ansi.Muted).Append(new string('─', Math.Min(inner, width))).Append(Ansi.Reset).Append("\u001b[K").AppendLine();

        // Левое меню
        const int menuWidth = 22;
        var contentWidth = width - menuWidth - 1;
        var bodyHeight = height - 6;

        var menuLines = new List<string>();
        var menuStart = TuiNavigation.WindowStart(_menuIndex, Sections.Length, bodyHeight);

        for (var row = 0; row < bodyHeight; row++)
        {
            var i = menuStart + row;

            if (i >= Sections.Length)
            {
                menuLines.Add(string.Empty);
                continue;
            }

            var selected = i == _menuIndex;
            var prefix = $"{i + 1:00} ";
            // Длинные названия обрезаются: иначе они перекрывают разделитель и правую панель.
            var title = Sections[i].Title;
            var limit = menuWidth - prefix.Length - 2;

            if (title.Length > limit)
            {
                title = title[..Math.Max(1, limit - 1)] + "…";
            }

            var text = prefix + title;

            menuLines.Add(selected && !_listFocus
                ? Ansi.BgRgb(0x51, 0x41, 0x9A) + Ansi.Text + Ansi.Bold + Ansi.Pad(" " + text, menuWidth - 1) + Ansi.Reset
                : (selected ? Ansi.Purple : Ansi.Muted) + Ansi.Pad(" " + text, menuWidth - 1) + Ansi.Reset);
        }

        var content = BuildContent(Sections[_menuIndex].Key, state, contentWidth - 2);

        if (_listFocus && content.Count > 0)
        {
            content[0] = Ansi.BgRgb(0x24, 0x55, 0x66) + Ansi.Text + Ansi.Bold +
                         Ansi.Pad(" " + Ansi.Truncate(content[0], contentWidth - 4), contentWidth - 2) + Ansi.Reset;
        }

        for (var i = 0; i < bodyHeight; i++)
        {
            var left = i < menuLines.Count ? menuLines[i] : new string(' ', menuWidth - 1);
            var right = i < content.Count ? content[i] : string.Empty;
            var divider = _listFocus ? Ansi.Cyan : Ansi.Muted;
            builder.Append(Ansi.Pad(left, menuWidth - 1)).Append(divider).Append("│").Append(Ansi.Reset).Append(' ').Append(Ansi.Truncate(right, contentWidth - 2)).Append("\u001b[K").AppendLine();
        }

        // Подвал
        builder.Append(Ansi.Muted).Append(new string('─', Math.Min(inner, width))).Append(Ansi.Reset).Append("\u001b[K").AppendLine();
        // Подсказки зависят от раздела: пользователь видит только доступные здесь клавиши.
        var focus = _listFocus ? "[СОДЕРЖИМОЕ]" : "[МЕНЮ]";
        var footer = $" {focus} Tab/Shift+Tab — панель · " + SectionHints(Sections[_menuIndex].Key) + " · q — выход";
        builder.Append(Ansi.Muted).Append(Ansi.Truncate(footer, width - 2)).Append(Ansi.Reset).Append("\u001b[K").AppendLine();
        builder.Append(Ansi.Cyan).Append(" ").Append(Ansi.Truncate(_status, width - 2)).Append(Ansi.Reset).Append("\u001b[K").AppendLine();
        builder.Append("\u001b[0J");

        Console.Write(builder.ToString());
    }

    private static void RenderCompact(int width, int height)
    {
        var lines = new[]
        {
            Ansi.Bold + Ansi.Primary + " HONEST AppRouter" + Ansi.Reset,
            Ansi.Gold + " Окно терминала слишком мало" + Ansi.Reset,
            $" Нужно: 64×16 · сейчас: {width}×{height}",
            " Увеличьте окно; q — выход"
        };

        var builder = new StringBuilder("\u001b[H");

        for (var i = 0; i < height; i++)
        {
            var line = i < lines.Length ? lines[i] : string.Empty;
            builder.Append(Ansi.Truncate(line, width)).Append("\u001b[K");

            if (i + 1 < height)
            {
                builder.AppendLine();
            }
        }

        Console.Write(builder.ToString());
    }

    private static string Badge(string text, string tone)
    {
        var color = tone switch
        {
            "green" => Ansi.Green,
            "gold" => Ansi.Gold,
            "red" => Ansi.Red,
            _ => Ansi.Muted
        };

        return $" {color}● {text}{Ansi.Reset} ";
    }

    private static List<string> BuildContent(string section, LinuxState state, int width)
    {
        var lines = new List<string>();

        switch (section)
        {
            case "overview":
                lines.Add(Ansi.Bold + "Обзор" + Ansi.Reset);
                lines.Add(string.Empty);
                lines.Add($"  Профилей:        {state.Profiles.Count} (включено {state.Profiles.Count(p => p.Enabled)})");
                lines.Add($"  Подтверждено:    {state.Profiles.Count(p => p.Health?.Verified == true)}");
                lines.Add($"  Локальных прокси:{state.Profiles.Count(p => XrayEngine.IsListening(p.SocksPort)) * 2} портов");
                lines.Add($"  Правил:          {state.Rules.Count}");
                lines.Add($"  APT:             {state.Apt.ViaProfileId ?? "напрямую"}");
                lines.Add($"  Xray:            {XrayEngine.GetVersion() ?? "не найден"}");
                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  Проверки выполняются через временный экземпляр Xray;" + Ansi.Reset);
                lines.Add(Ansi.Muted + "  «зелёный» статус — только после HTTPS через туннель." + Ansi.Reset);
                break;

            case "profiles":
                lines.Add(Ansi.Bold + "VPN-профили" + Ansi.Reset);

                if (state.Profiles.Count == 0)
                {
                    lines.Add(string.Empty);
                    lines.Add(Ansi.Muted + "  Профилей нет. i — импорт VLESS, w — импорт AmneziaWG (путь к .conf)." + Ansi.Reset);
                    break;
                }

                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  #  профиль              транспорт   socks  http   статус" + Ansi.Reset);

                const int window = 7;
                var start = Math.Clamp(_itemIndex - window / 2, 0, Math.Max(0, state.Profiles.Count - window));
                var end = Math.Min(state.Profiles.Count, start + window);

                if (start > 0)
                {
                    lines.Add(Ansi.Muted + $"  … выше ещё {start}" + Ansi.Reset);
                }

                for (var i = start; i < end; i++)
                {
                    var profile = state.Profiles[i];
                    var health = profile.Health;
                    var selected = i == _itemIndex && _listFocus;
                    var color = health?.Tone switch
                    {
                        "success" => Ansi.Green,
                        "warning" => Ansi.Gold,
                        "error" => Ansi.Red,
                        _ => Ansi.Muted
                    };

                    var row = $"  {i + 1:00} {Fit(profile.DisplayName, 20)} {Fit(profile.Node.ProtocolLabel, 11)} {profile.SocksPort,-6} {profile.HttpPort,-6} {Fit(health?.Verdict ?? "не проверен", 14)}";

                    lines.Add(selected
                        ? Ansi.BgRgb(0x51, 0x41, 0x9A) + Ansi.Pad(row, width) + Ansi.Reset
                        : color + row + Ansi.Reset);
                }

                if (end < state.Profiles.Count)
                {
                    lines.Add(Ansi.Muted + $"  … ниже ещё {state.Profiles.Count - end}" + Ansi.Reset);
                }

                lines.Add(string.Empty);

                if (state.Profiles.Count > 0)
                {
                    var current = state.Profiles[Math.Clamp(_itemIndex, 0, state.Profiles.Count - 1)];
                    lines.Add(Ansi.Muted + "  ── выбранный профиль ──" + Ansi.Reset);
                    var listening = XrayEngine.IsListening(current.SocksPort);
                    var verification = current.Health?.Verified == true
                        ? "E2E: туннель подтверждён"
                        : listening ? "только локально: listener поднят" : "не проверен";

                    lines.Add($"  {current.DisplayName} · {current.Node.ProtocolLabel} · {current.Node.Address}:{current.Node.Port}");
                    lines.Add($"  socks5 127.0.0.1:{current.SocksPort} · http 127.0.0.1:{current.HttpPort} · path «{current.Node.Path}»");
                    var statusLine = verification == "не проверен"
                        ? "не проверен"
                        : $"{(string.IsNullOrWhiteSpace(current.Health?.Verdict) ? "проверен" : current.Health!.Verdict)} · {verification}";

                    lines.Add("  " + statusLine);
                    lines.Add(Ansi.Muted + $"  DNS/TCP {current.Health?.DnsState ?? "—"}/{current.Health?.TcpState ?? "—"} · проверка {(current.LastCheckUtc?.ToLocalTime().ToString("dd.MM HH:mm") ?? "—")}" + Ansi.Reset);

                    if (!string.IsNullOrEmpty(current.Health?.Error))
                    {
                        lines.Add(Ansi.Red + "  Ошибка: " + Ansi.Truncate(current.Health!.Error, width - 12) + Ansi.Reset);
                    }
                }

                break;

            case "connect":
            {
                lines.Add(Ansi.Bold + "Подключение и активный профиль" + Ansi.Reset);
                lines.Add(string.Empty);

                var active = state.Profiles.FirstOrDefault(p => p.Enabled) ?? state.Profiles.FirstOrDefault();
                var listening = state.Profiles.Count(p => XrayEngine.IsListening(p.SocksPort));
                var daemonUp = listening > 0;

                lines.Add("  режим по умолчанию: namespace (fail-closed)");
                lines.Add($"  listener'ы: {listening} из {state.Profiles.Count} профилей · включено {state.Profiles.Count(p => p.Enabled)}");
                lines.Add(string.Empty);

                if (active == null)
                {
                    lines.Add(Ansi.Muted + "  Профилей нет: добавьте подписку или ссылку." + Ansi.Reset);
                    break;
                }

                var checkedUtc = active.LastCheckUtc;
                var freshness = checkedUtc == null
                    ? "unknown"
                    : (DateTime.UtcNow - checkedUtc.Value).TotalMinutes <= 2 ? "live"
                    : (DateTime.UtcNow - checkedUtc.Value).TotalMinutes <= 60 ? "cached" : "stale";

                lines.Add($"  активный: {active.DisplayName} · {active.ProtocolLabel}");
                lines.Add($"  порты:    SOCKS5 {active.SocksPort} · HTTP {active.HttpPort}");
                lines.Add($"  проверка: {freshness} · {checkedUtc?.ToString("dd.MM HH:mm") ?? "нет данных"} UTC · {active.Health?.Verdict ?? "не проверен"}");

                if (active.IsAwg && !AwgEngineHost.ModuleInstalled())
                {
                    lines.Add(Ansi.Cyan + "  AWG: модуль не установлен — профиль сохранён, но недоступен" + Ansi.Reset);
                }

                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  Запуск: sudo har run --via <профиль> -- <команда>" + Ansi.Reset);
                break;
            }

            case "link":
            {
                lines.Add(Ansi.Bold + "Вставить/проверить ссылку" + Ansi.Reset);
                lines.Add(string.Empty);
                lines.Add("  Принимается: URL подписки, ссылки vless://, текст, Base64, JSON.");
                lines.Add("  Формат определяется автоматически; ввод скрыт.");
                lines.Add(string.Empty);
                lines.Add(_lastInspection.Length == 0 ? "  Прошлая проверка: —" : "  Прошлая проверка: " + _lastInspection);
                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  v — вставить и проверить (ввод скрыт)" + Ansi.Reset);
                lines.Add(Ansi.Muted + "  Проверка формата офлайн; доступность узлов — отдельно (har test)." + Ansi.Reset);
                break;
            }

            case "modules":
            {
                lines.Add(Ansi.Bold + "Модули протоколов" + Ansi.Reset);
                lines.Add(string.Empty);

                var awgInstalled = AwgEngineHost.ModuleInstalled();
                var awgEngine = AwgEngineHost.EngineAvailable();
                var awgService = AwgEngineHost.ServiceState();
                var awgEnabled = AwgEngineHost.ServiceEnabled();

                lines.Add($"  {"модуль",-24} {"установлен",-11} {"включён",-9} состояние");
                lines.Add($"  {"VLESS (Xray)",-24} {"встроен",-11} {"да",-9} xray {XrayEngine.GetVersion() ?? "не найден"}");
                lines.Add($"  {"AmneziaWG (mihomo)",-24} {(awgInstalled ? "да" : "нет"),-11} {(awgEnabled ? "да" : "нет"),-9} {awgService ?? "служба не создана"}");

                lines.Add(string.Empty);

                if (!awgInstalled)
                {
                    lines.Add(Ansi.Muted + "  AWG опционален: базовый пакет работает без него." + Ansi.Reset);
                    lines.Add(Ansi.Muted + "  Установка: sudo apt install ./honest-approuter-awg-engine_<версия>_amd64.deb" + Ansi.Reset);
                }
                else if (!awgEnabled)
                {
                    lines.Add(Ansi.Muted + "  Модуль установлен, но выключен. Включить: sudo har awg enable" + Ansi.Reset);
                }
                else
                {
                    lines.Add(Ansi.Muted + "  Модуль включён. Выключить: sudo har awg disable" + Ansi.Reset);
                }

                lines.Add(Ansi.Muted + $"  движок на месте: {(awgEngine ? "да" : "нет")}" + Ansi.Reset);
                break;
            }

            case "settings":
            {
                lines.Add(Ansi.Bold + "Настройки режима" + Ansi.Reset);
                lines.Add(string.Empty);
                lines.Add("  По умолчанию: namespace (fail-closed) — выхода мимо TUN нет.");
                lines.Add("  env: только явно (--mode env), без гарантии перехвата трафика приложений.");
                lines.Add("  Автопереключения namespace → env нет.");
                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  Пример: sudo har run --via <профиль> -- curl https://api.ipify.org" + Ansi.Reset);
                lines.Add(Ansi.Muted + "  URL подписок — secrets 0600: refresh требует sudo." + Ansi.Reset);
                break;
            }
            case "subs":
            {
                lines.Add(Ansi.Bold + "Подписки" + Ansi.Reset);
                lines.Add(string.Empty);

                if (state.Subscriptions.Count == 0)
                {
                    lines.Add(Ansi.Muted + "  Подписок нет." + Ansi.Reset);
                    lines.Add(Ansi.Muted + "  Добавить: har sub add <url>   (URL хранится в secrets 0600)" + Ansi.Reset);
                    break;
                }

                lines.Add(Ansi.Muted + "  id        имя               узлов обновлено  статус" + Ansi.Reset);
                const int subscriptionWindow = 7;
                var subscriptionStart = TuiNavigation.WindowStart(_itemIndex, state.Subscriptions.Count, subscriptionWindow);
                var subscriptionEnd = Math.Min(state.Subscriptions.Count, subscriptionStart + subscriptionWindow);

                if (subscriptionStart > 0)
                {
                    lines.Add(Ansi.Muted + $"  … выше ещё {subscriptionStart}" + Ansi.Reset);
                }

                for (var i = subscriptionStart; i < subscriptionEnd; i++)
                {
                    var s = state.Subscriptions[i];
                    var updated = s.LastUpdateUtc?.ToString("dd.MM HH:mm") ?? "никогда";
                    var status = string.IsNullOrWhiteSpace(s.LastError) ? "ok" : "ошибка";
                    var row = $"  {s.Id,-9} {Fit(s.Name, 16)} {s.NodeCount,5} {Fit(updated, 11)} {status}";
                    lines.Add(i == _itemIndex && _listFocus
                        ? Ansi.BgRgb(0x51, 0x41, 0x9A) + Ansi.Pad(row, width) + Ansi.Reset
                        : row);
                }

                if (subscriptionEnd < state.Subscriptions.Count)
                {
                    lines.Add(Ansi.Muted + $"  … ниже ещё {state.Subscriptions.Count - subscriptionEnd}" + Ansi.Reset);
                }

                lines.Add(string.Empty);
                var selectedSub = state.Subscriptions[ClampItemIndex(state)];
                lines.Add(Ansi.Muted + "  ── выбранная подписка ──" + Ansi.Reset);
                lines.Add($"  {selectedSub.Name} · узлов {selectedSub.NodeCount} · id {selectedSub.Id}");
                lines.Add($"  Последняя попытка: {selectedSub.LastAttemptUtc?.ToLocalTime().ToString("dd.MM HH:mm") ?? "—"}");

                if (!string.IsNullOrWhiteSpace(selectedSub.LastError))
                {
                    lines.Add(Ansi.Red + "  Ошибка: " + Ansi.Truncate(selectedSub.LastError, width - 12) + Ansi.Reset);
                }

                lines.Add(Ansi.Muted + "  r — обновить · u — откатить · d — удалить" + Ansi.Reset);
                lines.Add(Ansi.Muted + "  URL подписок не показываются и хранятся отдельно от state.json." + Ansi.Reset);
                break;
            }

            case "engines":
            {
                lines.Add(Ansi.Bold + "VPN-движки" + Ansi.Reset);
                lines.Add(string.Empty);

                var xrayVersion = XrayEngine.GetVersion();
                var vlessCount = state.Profiles.Count(p => !p.IsAwg);
                var awgCount = state.Profiles.Count(p => p.IsAwg);
                var awgHost = new AwgEngineHost(Log);
                var awgFound = awgHost.TryLocate();
                var awgService = AwgEngineHost.ServiceState();

                lines.Add($"  {"Xray-core",-22} {(xrayVersion != null ? "найден" : "нет"),-10} профилей: {vlessCount}");
                lines.Add(Ansi.Muted + $"    {(xrayVersion ?? "—")}" + Ansi.Reset);
                lines.Add(string.Empty);
                lines.Add($"  {"AmneziaWG (mihomo)",-22} {(awgFound ? "найден" : "нет"),-10} профилей: {awgCount}");

                if (awgFound)
                {
                    lines.Add(Ansi.Muted + $"    поддержка: AWG 1.0–3.1 · служба: {awgService ?? "не установлена"}" + Ansi.Reset);
                    lines.Add(Ansi.Muted + "    управление: har awg start|stop|restart|status, har engines status" + Ansi.Reset);
                }
                else
                {
                    lines.Add(Ansi.Cyan + "    движок не установлен: /opt/honest-approuter/awg/mihomo" + Ansi.Reset);
                }

                if (awgCount > 0)
                {
                    lines.Add(string.Empty);
                    lines.Add(Ansi.Muted + "  профиль                      версия  состояние              допуск" + Ansi.Reset);

                    foreach (var profile in state.Profiles.Where(p => p.IsAwg))
                    {
                        var gate = profile.Awg == null
                            ? "нет настроек"
                            : AwgRunEligibilityValidator.Check(profile.Awg, MihomoAwgEngine.Capabilities, awgFound).State.ToString();

                        lines.Add($"  {Fit(profile.DisplayName, 28)} {Fit(AmneziaWgCompatibilityChecker.FormatVersion(profile.Awg?.Version ?? AmneziaWgVersion.Unknown), 7)} {Fit(gate, 20)} {profile.SocksPort}/{profile.HttpPort}");
                    }
                }

                break;
            }

            case "proxies":
                lines.Add(Ansi.Bold + "Локальные прокси" + Ansi.Reset);
                lines.Add(string.Empty);

                var proxyWindow = 11;
                var proxyStart = Math.Clamp(_itemIndex - proxyWindow / 2, 0, Math.Max(0, state.Profiles.Count - proxyWindow));
                var proxyEnd = Math.Min(state.Profiles.Count, proxyStart + proxyWindow);

                if (proxyStart > 0)
                {
                    lines.Add(Ansi.Muted + $"  … выше ещё {proxyStart}" + Ansi.Reset);
                }

                for (var i = proxyStart; i < proxyEnd; i++)
                {
                    var profile = state.Profiles[i];
                    var listening = XrayEngine.IsListening(profile.SocksPort);
                    var mark = listening ? Ansi.Green + "●" + Ansi.Reset : Ansi.Muted + "○" + Ansi.Reset;
                    var row = $"  {mark} {Fit(profile.DisplayName, 24)} {Fit("socks " + profile.SocksPort, 12)} {Fit("http " + profile.HttpPort, 11)}";
                    lines.Add(i == _itemIndex && _listFocus
                        ? Ansi.BgRgb(0x51, 0x41, 0x9A) + Ansi.Pad(row, width) + Ansi.Reset
                        : row);
                }

                if (proxyEnd < state.Profiles.Count)
                {
                    lines.Add(Ansi.Muted + $"  … ниже ещё {state.Profiles.Count - proxyEnd}" + Ansi.Reset);
                }

                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  Проверка: curl --socks5-hostname 127.0.0.1:10801 https://api.ipify.org" + Ansi.Reset);
                break;

            case "rules":
                lines.Add(Ansi.Bold + "Правила маршрутизации" + Ansi.Reset);
                lines.Add(string.Empty);

                if (state.Rules.Count == 0)
                {
                    lines.Add(Ansi.Muted + "  Правил нет. Добавление: har rule add codex --via <профиль>" + Ansi.Reset);
                }
                else
                {
                    foreach (var rule in state.Rules)
                    {
                        var target = rule.Mode switch
                        {
                            RouteMode.Direct => "DIRECT",
                            RouteMode.Block => "BLOCK",
                            _ => state.FindProfile(rule.ViaProfileId ?? string.Empty)?.DisplayName ?? "—"
                        };

                        lines.Add($"  {Fit(rule.Pattern, 24)} → {Fit(target, 24)} {(rule.Enabled ? "вкл" : "выкл")}");
                    }
                }

                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  Правила применяются: har run --via auto -- <команда>" + Ansi.Reset);
                break;

            case "apt":
                lines.Add(Ansi.Bold + "APT-маршрут" + Ansi.Reset);
                lines.Add(string.Empty);
                var configured = File.Exists(LinuxPaths.AptDropIn);
                lines.Add($"  Файл:    {LinuxPaths.AptDropIn}");
                lines.Add($"  Состояние: {(configured ? Ansi.Green + "настроен" + Ansi.Reset : Ansi.Muted + "напрямую" + Ansi.Reset)}");

                if (state.Profiles.Count > 0)
                {
                    var selectedProfile = state.Profiles[ClampItemIndex(state)];
                    lines.Add($"  Профиль для действия: {selectedProfile.DisplayName} (↑/↓ — выбрать)");
                }
                else
                {
                    lines.Add(Ansi.Muted + "  Профилей для маршрута нет" + Ansi.Reset);
                }

                if (configured)
                {
                    try
                    {
                        foreach (var line in File.ReadAllLines(LinuxPaths.AptDropIn).Where(l => l.Contains("Proxy")))
                        {
                            lines.Add("    " + line.Trim());
                        }
                    }
                    catch
                    {
                        lines.Add(Ansi.Red + "    нет прав на чтение (нужен root)" + Ansi.Reset);
                    }
                }

                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  a — направить через выбранный профиль, c — очистить" + Ansi.Reset);
                lines.Add(Ansi.Muted + "  Затем: sudo apt update / sudo apt install <пакет>" + Ansi.Reset);
                break;

            case "run":
                lines.Add(Ansi.Bold + "Запуск команды через VPN" + Ansi.Reset);
                lines.Add(string.Empty);
                lines.Add("  har run --via <профиль> -- codex");
                lines.Add("  har run --via <профиль> -- curl https://api.ipify.org");
                lines.Add("  har run --via direct -- git clone <url>");
                lines.Add("  har run --via auto -- npm install");
                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  Механизм: переменные окружения прокси (HTTP_PROXY/HTTPS_PROXY/ALL_PROXY)." + Ansi.Reset);
                lines.Add(Ansi.Muted + "  Приложения, игнорирующие переменные, требуют прозрачного маршрута (eBPF)." + Ansi.Reset);
                break;

            case "logs":
                lines.Add(Ansi.Bold + "Журнал" + Ansi.Reset);
                lines.Add(string.Empty);

                foreach (var line in Log.Tail(18))
                {
                    lines.Add("  " + Ansi.Truncate(line, width - 4));
                }

                if (!LinuxPaths.IsElevated)
                {
                    lines.Add(Ansi.Muted + "  (файловый журнал доступен только root: /var/log/honest-approuter/har.log)" + Ansi.Reset);
                }

                break;

            case "doctor":
                lines.Add(Ansi.Bold + "Диагностика" + Ansi.Reset);
                lines.Add(string.Empty);

                if (_doctorCache.Count == 0)
                {
                    _doctorCache = BuildDoctor(state);
                }

                foreach (var line in _doctorCache)
                {
                    lines.Add(line);
                }

                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  r — обновить" + Ansi.Reset);
                break;

            default:
                lines.Add(Ansi.Bold + "О программе" + Ansi.Reset);
                lines.Add(string.Empty);
                lines.Add($"  HONEST AppRouter · Linux Edition {Program.Version}");
                lines.Add("  One Server. Multiple VPNs. Full Control.");
                lines.Add(string.Empty);
                lines.Add($"  Состояние: {(LinuxPaths.IsElevated ? LinuxPaths.StateFile : LinuxPaths.LocalStateFile)}");
                lines.Add($"  Xray:      {XrayEngine.GetVersion() ?? "не найден"}");
                lines.Add($"  Сокет:     {LinuxPaths.SocketPath} ({(ControlClient.IsAvailable ? "активен" : "нет")})");
                lines.Add(string.Empty);
                lines.Add(Ansi.Muted + "  Xray-core (MPL-2.0) · ProxyBridge (MIT) · WinDivert/eBPF — см. THIRD-PARTY-NOTICES" + Ansi.Reset);
                break;
        }

        if (SectionMessages.TryGetValue(section, out var message) &&
            !string.IsNullOrWhiteSpace(message) &&
            !string.Equals(message, "Готово", StringComparison.Ordinal))
        {
            var insertAt = Math.Min(2, lines.Count);
            lines.Insert(insertAt, Ansi.Cyan + "  Результат: " + Ansi.Truncate(message, Math.Max(8, width - 14)) + Ansi.Reset);
        }

        return lines;

    }

    /// <summary>Подсказка по клавишам для текущего раздела (единый стиль).</summary>
    private static string SectionHints(string section) => section switch
    {
        "connect" => "s — запустить · x — остановить",
        "subs" => "↑↓ — выбор · Enter — карточка · w — добавить · r — обновить · u — откат · d — удалить",
        "profiles" => "↑↓ — выбор · Enter — карточка · p — проверить · c — подключить · d — удалить · i — импорт",
        "link" => "Enter/v — вставить и проверить · Esc — назад/отмена",
        "modules" => "e — включить AWG · x — выключить (модуль опционален)",
        "doctor" => "r — обновить",
        "settings" => "режим задаётся при запуске: --mode namespace | env",
        "rules" => "управление правилами: har rule add|remove",
        _ => "↑↓ — выбор · ←/→ — панель · Enter — открыть · r — обновить"
    };

    private static List<string> BuildDoctor(LinuxState state) => new()
    {
        $"  ОС:          {Environment.MachineName} · Linux {(Environment.OSVersion.VersionString)}",
        $"  Права:       {(LinuxPaths.IsElevated ? Ansi.Green + "root" + Ansi.Reset : Ansi.Gold + "обычный пользователь" + Ansi.Reset)}",
        $"  systemd:     {(Directory.Exists("/run/systemd/system") ? "активен" : "нет")}",
        $"  cgroup v2:   {(File.Exists("/sys/fs/cgroup/cgroup.controllers") ? "да" : "нет")}",
        $"  Kernel BTF:  {(File.Exists("/sys/kernel/btf/vmlinux") ? "есть" : "нет")}",
        $"  bpffs:       {(Directory.Exists("/sys/fs/bpf") ? "смонтирован" : "нет")}",
        $"  Xray:        {XrayEngine.GetVersion() ?? "не найден"}",
        $"  Демон:       {(ControlClient.IsAvailable ? "работает" : "не запущен")}",
        $"  Профилей:    {state.Profiles.Count}",
        $"  APT:         {(File.Exists(LinuxPaths.AptDropIn) ? "настроен" : "напрямую")}",
        $"  Журнал:      {LinuxPaths.LogFile}"
    };

    private static string Fit(string value, int width) =>
        value.Length <= width ? value.PadRight(width) : value[..(width - 1)] + "…";
}
