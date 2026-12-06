# Установка

## Linux (Ubuntu 24.04, amd64)

Установка из опубликованного GitHub Release без клонирования репозитория:

```bash
curl -fsSL https://raw.githubusercontent.com/r00t-man/HONEST-AppRouter/main/scripts/install-linux.sh | sudo bash
```

Скрипт скачивает пакет версии `v0.3.0-alpha.dev`, сверяет SHA-256, устанавливает
зависимости через APT и запускает основную службу. Установка из полного клона:

```bash
sudo apt install ./release/honest-approuter_0.3.0~alpha.dev_amd64.deb
sudo systemctl enable --now honest-approuter
har --version
sudo har tui
```

Пакет содержит `har` (CLI/TUI/демон) и закреплённый Xray 26.11.9.

### Опциональный модуль AmneziaWG

При установке без клонирования:

```bash
curl -fsSL https://raw.githubusercontent.com/r00t-man/HONEST-AppRouter/main/scripts/install-linux.sh | sudo bash -s -- --with-awg
```

Или из полного клона:

```bash
sudo apt install ./release/honest-approuter-awg-engine_0.3.0~alpha.dev_amd64.deb
har module list                 # установлен, но выключен
sudo har awg enable             # включение — отдельным действием
sudo har awg disable            # выключение
```

Модуль не включается автоматически. Удаление модуля не удаляет профили и секреты:
профили остаются в списке со статусом «модуль AWG не установлен».

### Данные и права

| Путь | Назначение | Права |
|---|---|---|
| `/etc/honest-approuter/state.json` | профили, правила, настройки | `0660 root:honest-approuter` |
| `/etc/honest-approuter/secrets/` | ключи AWG, URL подписок | `0700`, файлы `0600` |
| `/run/honest-approuter/` | сокет и рабочие конфиги | создаётся службой |
| `/var/log/honest-approuter/har.log` | журнал | |

Удаление пакета не удаляет данные. Полное удаление: `HONEST_PURGE_DATA=1 dpkg --purge honest-approuter`.

## Windows

Установщик — `release/HONEST-AppRouter-Setup-*.exe` (если приложен). Требуется .NET 8 Desktop Runtime,
права администратора для per-app routing (WinDivert).

## Проверка после установки

```bash
systemctl is-active honest-approuter
har status
har profiles list
sudo har run --via "<профиль>" -- curl https://api.ipify.org
```

> **Имена файлов в релизе.** GitHub заменяет `~` на `.` в именах assets: скачанный пакет
> называется `honest-approuter_0.3.0.alpha.dev_amd64.deb`, а в `SHA256SUMS.txt` имя указано
> с `~`. Хеши совпадают. Проверка без переименования:
> `sed 's/\r$//; s/0\.3\.0~alpha\.dev/0.3.0.alpha.dev/' SHA256SUMS.txt | sha256sum -c -`
