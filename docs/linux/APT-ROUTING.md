# APT через VPN

APT не поддерживает SOCKS5 — используется HTTP-inbound выбранного профиля.

```bash
sudo har apt set --via "Нидерланды"    # пишет /etc/apt/apt.conf.d/99-honest-approuter
sudo apt update
sudo apt install nginx
sudo har apt status
sudo har apt clear                     # возврат к прямому подключению
```

Файл принадлежит приложению (префикс `99-honest-approuter`), чужие `apt.conf` не изменяются.
Проверка подписей и TLS не отключается. При удалении пакета директивы прокси обезвреживаются
(файл перезаписывается без `Acquire`), чтобы `apt` не остался с неработающим прокси.

Важно: если служба `honest-approuter` остановлена, `apt` не работает (`Connection refused`) —
это fail-closed, а не ошибка. Восстановление: запустить службу или `har apt clear`.

Проверено: `apt-get update` (12,8 МБ) и `apt-get download hello` через NL-профиль; при остановленной
службе — отказ. См. `reports/phase-10-linux/APT-TESTS.md`.
