# HONEST AppRouter

Маршрутизация трафика отдельных приложений через VLESS (Xray) — Windows (WPF) и Linux (CLI + TUI).
Проект состоит из общего ядра, двух редакций и набора упаковочных скриптов.

**Версия:** 0.3.0-alpha.dev · **Состояние:** ранняя альфа, часть функций не проверена на реальной сети.
Честный список того, что работает, а что нет — в [STATUS.md](STATUS.md).

> **Лицензия:** собственная source-available лицензия, не одобренная OSI.
> Использование, модификация, форки и распространение исходников и сборок разрешены.
> Название, логотип и фирменный стиль HONEST не передаются; условия — в [LICENSE](LICENSE).

---

## Что это умеет

| Возможность | Состояние |
|---|---|
| Импорт VLESS: ссылка, список, файл | работает |
| Подписки: обычный текст, Base64/Base64URL, **JSON-массив Xray-конфигов** | работает |
| Локальные SOCKS5/HTTP на каждый профиль | работает |
| Проверка через туннель (HTTPS, внешний IP, задержка) | работает |
| Linux: режимы `namespace` (fail-closed) и `env` | работает; `env` не гарантирует перехват |
| Linux TUI (терминальный интерфейс) | работает, мыши нет |
| systemd-служба и автозапуск | работает |
| Windows: per-app routing (ProxyBridge + WinDivert) | работает, нужны права администратора |
| Windows: DPAPI для секретов | работает |
| AmneziaWG (опциональный модуль, mihomo) | работает локально на фикстурах; реальный E2E не проверялся |
| Kill Switch (Windows Firewall) | реализован, полноценно не проверялся |
| Автообновление подписок по расписанию | **не реализовано** |
| Графическое приложение для Linux (GTK/Qt) | **не реализовано** — только TUI |

Подробности и ограничения: [STATUS.md](STATUS.md), инструкция по TUI — [docs/linux/TUI-GUIDE.md](docs/linux/TUI-GUIDE.md).

---

## Быстрый старт (Linux)

Установка последнего опубликованного пакета без клонирования репозитория:

```bash
curl -fsSL https://raw.githubusercontent.com/r00t-man/HONEST-AppRouter/main/scripts/install-linux.sh | sudo bash
```

Опциональный AWG-модуль можно установить явно (после установки он остаётся выключенным):

```bash
curl -fsSL https://raw.githubusercontent.com/r00t-man/HONEST-AppRouter/main/scripts/install-linux.sh | sudo bash -s -- --with-awg
```

Локальная установка из полного клона:

```bash
sudo apt install ./release/honest-approuter_0.3.0~alpha.dev_amd64.deb
sudo systemctl enable --now honest-approuter
sudo har tui
```

AmneziaWG ставится отдельно и **не включается автоматически**:

```bash
sudo apt install ./release/honest-approuter-awg-engine_0.3.0~alpha.dev_amd64.deb
sudo har awg enable      # только по вашему явному действию
```

Проверка:

```bash
har status
har profiles list
sudo har run --via "<профиль>" -- curl https://api.ipify.org
```

Windows: установщик в `release/` (Cyber Installer) или портативная сборка.

---

## Безопасность

- VLESS-ссылка содержит UUID и ключ REALITY — это **секрет**. Не публикуйте ссылки в issues,
  скриншотах и логах.
- Linux: секреты хранятся в `/etc/honest-approuter/secrets` (`0700`, файлы `0600`).
  Это **контроль доступа, а не шифрование**.
- Windows: секреты шифруются DPAPI в области пользователя.
- Подписка хранится отдельно от состояния; URL не попадает в `state.json` и журналы.
- Приложение не читает чужие клиенты (Happ, v2rayN) и не импортирует их хранилища.

---

## Сборка из исходников

Требуется .NET 8 SDK.

```bash
dotnet build Honest.AppRouter.sln
dotnet run --project tests/UnitTests                       # 69 тестов
dotnet publish src/Honest.AppRouter.Cli -c Release -r linux-x64 --self-contained true -o dist/linux-x64
```

Пакеты Debian собираются скриптами `packaging/build-deb.sh` и `packaging/build-deb-awg.sh`
(версия берётся из файла `VERSION`, Xray — из закреплённого артефакта, см. `packaging/xray-pin.md`).

---

## Структура репозитория

```
src/Honest.AppRouter.Core            общее ядро: модели, парсер VLESS, декодеры подписок, генераторы
src/Honest.AppRouter.Cli             Linux: har (CLI + TUI + демон)
src/Honest.AppRouter.UI              Windows: WPF-приложение
src/Honest.AppRouter.Setup           Windows: установщик (Cyber)
src/Honest.AppRouter.Network         загрузка подписок, проверки сети
src/Honest.AppRouter.Infrastructure  хранение состояния, DPAPI
packaging/                           Debian: базовый пакет и модуль AWG
docs/linux/                          руководства для Linux (TUI, CLI, безопасность)
release/                             готовые пакеты (deb, exe)
tests/UnitTests                      69 тестов
```

---

## Ограничения этой публикации

- Репозиторий публикуется как **снимок** текущего состояния: история разработки не переносится,
  чтобы исключить случайные данные из ранних отчётов.
- Реальные серверы, подписки и ключи в репозитории отсутствуют.
- AmneziaWG E2E на реальном пире не выполнялся: нет тестовой конфигурации от владельца.
