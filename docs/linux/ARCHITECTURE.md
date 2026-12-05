# Архитектура Linux Edition

`har` — консольное приложение .NET 8 (linux-x64, self-contained) + системный демон.

```
/usr/bin/har → /opt/honest-approuter/app/har      (CLI + TUI)
honest-approuter.service → har daemon              (root: Xray + сокет)
/opt/honest-approuter/xray/xray                    (Xray-core 26.11.9)

Состояние:  /etc/honest-approuter/state.json       0660 root:honest-approuter
Сокет:      /run/honest-approuter/control.sock     0660
Журнал:     /var/log/honest-approuter/har.log      0770
Бэкапы:     /var/lib/honest-approuter/backups/
APT:        /etc/apt/apt.conf.d/99-honest-approuter (свой файл)
```

Поток: TUI/CLI → Unix-сокет → демон → Xray. Если демона нет, CLI работает напрямую (для разработки).
Общий код с Windows — `Honest.AppRouter.Core` (парсер VLESS, генератор конфигурации, порты).

Три режима: MODE 1 — локальные SOCKS5/HTTP (работает всегда); MODE 2 — постоянные прозрачные правила
(⛔ требует eBPF); MODE 3 — `har run` через переменные окружения (работает для proxy-aware приложений).
