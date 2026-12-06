# HONEST AppRouter

Маршрутизация трафика отдельных приложений через VLESS (Xray) — Windows (WPF) и Linux (CLI + TUI).
Проект состоит из общего ядра, двух редакций и набора упаковочных скриптов.

**Версия:** 0.3.0-alpha.dev · **Состояние:** ранняя альфа, часть функций не проверена на реальной сети.
Честный список того, что работает, а что нет — в [STATUS.md](STATUS.md).

> **Лицензия:** собственная **source-available** лицензия (не OSI, не open source).
> Исходники открыты для просмотра и личного использования. Распространение изменённых
> версий и перепубликация пакетов требуют письменного разрешения владельца.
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

## Как это работает

![Общая схема маршрутизации HONEST AppRouter](assets/diagrams/product-overview.svg)

На условном примере Telegram на Windows выходит через Эстонию, Chrome — через США,
Telegram-бот на Linux — через Нидерланды, а Codex — через США. Это четыре независимых
правила: названия стран не зашиты в программу и соответствуют профилям пользователя.

AppRouter не превращает весь компьютер или сервер в глобальный VPN-шлюз. Пользователь
явно выбирает приложение, команду и маршрут: `DIRECT`, `BLOCK` или конкретный VPN-профиль.

### Windows: маршрутизация выбранных приложений

![Архитектура HONEST AppRouter на Windows](assets/diagrams/windows-flow.svg)

WPF-интерфейс сохраняет правила вида «процесс → профиль». ProxyBridge + WinDivert
перенаправляют соединения только выбранных приложений в отдельные локальные SOCKS5-порты
Xray. Служебные процессы всегда идут `DIRECT`, чтобы исключить петлю. Перед запуском
конфигурация проверяется командой `xray run -test`; при ошибке применяется откат.

### Linux: отдельная изолированная сеть для каждой команды

![Архитектура HONEST AppRouter на Linux](assets/diagrams/linux-flow.svg)

Режим `namespace` создаёт для каждой команды отдельный network namespace, собственный DNS
и Xray TUN. Для службы Telegram-бота unit должен запускать сам процесс через `har run` —
автоматическое изменение произвольных systemd-unit пока не реализовано. Основной namespace
сервера, Docker, Remnawave и остальные службы не перенаправляются.

Режим `env` доступен для программ, которые сами соблюдают переменные прокси, но не
гарантирует полный перехват. Для Codex в этом примере явно выбран `--mode namespace`.

Подробное техническое описание: [общая архитектура](docs/ARCHITECTURE.md) и
[архитектура Linux](docs/linux/ARCHITECTURE.md).

---

## Установка на Linux

### Требования

- Ubuntu 24.04 или совместимая система Debian с `systemd`;
- процессор `amd64`/`x86_64`;
- доступ `root` через `sudo`;
- установленный `curl` и доступ к GitHub Releases по HTTPS.

Пакет устанавливает самодостаточный `har`, закреплённую версию Xray и
`honest-approuter.service`. Устанавливать .NET Runtime на сервер отдельно не нужно.

### Рекомендуемый способ: без клонирования репозитория

Если хотите сначала просмотреть установщик:

```bash
curl -fsSLo install-honest-approuter.sh \
  https://raw.githubusercontent.com/r00t-man/HONEST-AppRouter/main/scripts/install-linux.sh
less install-honest-approuter.sh
sudo bash install-honest-approuter.sh
rm install-honest-approuter.sh
```

Одной командой:

```bash
curl -fsSL https://raw.githubusercontent.com/r00t-man/HONEST-AppRouter/main/scripts/install-linux.sh | sudo bash
```

Скрипт предпочитает пакет из тега `v0.3.0-alpha.dev`, а до публикации assets
релиза использует тот же пакет из каталога `release/` ветки `main`. В обоих
случаях он сверяет файл по `SHA256SUMS.txt`, устанавливает зависимости через APT,
включает основную службу и проверяет, что она запустилась.

### Опциональный модуль AmneziaWG

Модуль AWG устанавливается только по явному запросу:

```bash
curl -fsSL https://raw.githubusercontent.com/r00t-man/HONEST-AppRouter/main/scripts/install-linux.sh \
  | sudo bash -s -- --with-awg
```

После установки модуль остаётся **выключенным**. Включайте его только после
добавления и проверки собственного AWG-профиля:

```bash
har module list
sudo har awg enable
```

### Установка из полного клона

Этот способ удобен разработчикам и тем, кто хочет получить исходники вместе с
готовыми пакетами:

```bash
git clone https://github.com/r00t-man/HONEST-AppRouter.git
cd HONEST-AppRouter/release
sha256sum --check SHA256SUMS.txt
sudo apt install ./honest-approuter_0.3.0~alpha.dev_amd64.deb
sudo systemctl enable --now honest-approuter.service
```

Опциональный AWG-пакет из того же клона:

```bash
sudo apt install ./honest-approuter-awg-engine_0.3.0~alpha.dev_amd64.deb
```

### Проверка скачанных пакетов из GitHub Releases

GitHub не допускает `~` в именах файлов и заменяет его на точку: в релизе пакеты
называются `honest-approuter_0.3.0.alpha.dev_amd64.deb`, а в `SHA256SUMS.txt` внутри
релиза имя записано с `~` (как в репозитории). Сами хеши совпадают — расходится только имя.

Простая проверка суммы скачанного файла:

```bash
sha256sum honest-approuter_0.3.0.alpha.dev_amd64.deb
# сравните с нужной строкой из SHA256SUMS.txt
```

Проверка по таблице без переименования файлов:

```bash
sed 's/\r$//; s/0\.3\.0~alpha\.dev/0.3.0.alpha.dev/' SHA256SUMS.txt | sha256sum -c -
```

Ожидаемые значения:

```
421553200526168d5076d1f59fde9615dd2409e5ba9f7f1ca7527fc97318882a  honest-approuter_0.3.0~alpha.dev_amd64.deb
36bd7ff1053fa37ca2e6bc430c33129926661b7d8086114c5be9a37114de5547  honest-approuter-awg-engine_0.3.0~alpha.dev_amd64.deb
```

Установщик `scripts/install-linux.sh` учитывает это автоматически: пробует имя с точкой,
затем с `~`, затем резервный путь `main/release`, и сверяет именно хеш.

### Первый запуск и проверка

```bash
har --version
systemctl is-active honest-approuter.service
sudo har status
sudo har tui
```

В TUI откройте раздел импорта, вставьте собственную VLESS-ссылку или URL
подписки и выберите профиль. Ввод секретной ссылки скрывается. Не публикуйте её
в issue, скриншоте или журнале терминала.

Запуск отдельной команды через выбранный профиль:

```bash
sudo har run --via "<имя профиля>" --mode namespace -- curl https://api.ipify.org
```

Режим `namespace` изолирует только явно запущенную команду. AppRouter не включает
глобальный перехват трафика сервера и не должен менять маршрутизацию Docker или
Remnawave. Для приложений, которые умеют работать через переменные прокси, можно
явно выбрать `--mode env`.

### Обновление

Повторно запустите ту же команду установки. APT заменит файлы программы, а
профили, правила и секреты в `/etc/honest-approuter` и состояние в
`/var/lib/honest-approuter` сохранятся. Перед важным обновлением используйте
[инструкцию по резервному копированию](docs/linux/BACKUP-RESTORE.md).

### Диагностика

```bash
sudo systemctl status honest-approuter.service --no-pager
sudo journalctl -u honest-approuter.service -n 100 --no-pager
sudo har status
sudo har doctor
```

Для полного TUI нужно окно не меньше `64×16`. Подробные команды и сочетания
клавиш приведены в [руководстве TUI](docs/linux/TUI-GUIDE.md), типовые проблемы —
в [TROUBLESHOOTING.md](docs/linux/TROUBLESHOOTING.md).

### Удаление

Обычное удаление сохраняет пользовательские данные:

```bash
sudo apt remove honest-approuter honest-approuter-awg-engine
```

Полное удаление состояния выполняйте только после резервной копии:

```bash
sudo env HONEST_PURGE_DATA=1 dpkg --purge honest-approuter
```

## Установка на Windows

Подробная инструкция: [docs/WINDOWS-INSTALL.md](docs/WINDOWS-INSTALL.md).

В GitHub Releases два файла (self-contained, .NET 8 x64 — Runtime ставить не нужно):

| Файл | Что это | Размер |
|---|---|---|
| `HONEST-AppRouter-Setup-v0.3.0-alpha-x64.exe` | установщик Inno Setup: ярлыки, запись в «Установка и удаление программ» | ~58 МБ |
| `HONEST-AppRouter-Cyber-v0.3.0-alpha-x64.exe` | фирменный установщик Cyber: WPF-лаунчер с анимацией и прогрессом, внутри тот же установщик | ~122 МБ |
| `HONEST-AppRouter-Portable-v0.3.0-alpha-x64.zip` | портативная сборка: распаковать и запустить `Honest.AppRouter.exe` | ~79 МБ |

Проверка суммы перед запуском:

```powershell
Get-FileHash .\HONEST-AppRouter-Setup-v0.3.0-alpha-x64.exe -Algorithm SHA256
```

Ожидается `cc3e8c52cc8d6355ea4a7af3beb42ad2ed716600328c68ade25e6c92aadb90e9` (Setup), `cc09531586d1a1b7614d0cfaa398394a45e46c1a843cedb96c37e52c2a3da49b` (Cyber)
(полный список — в `SHA256SUMS.txt` релиза).

Установщик не подписан сертификатом Code Signing — SmartScreen может показать предупреждение,
это ожидаемо для альфы. Перехват трафика по приложениям (ProxyBridge + WinDivert) требует прав
администратора; без них приложение работает как набор локальных SOCKS5/HTTP-прокси.

Сборка из исходников:

```powershell
dotnet publish src\Honest.AppRouter.UI -c Release -r win-x64 --self-contained true -o dist\windows-release\app
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1
```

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
