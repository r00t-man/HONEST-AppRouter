# Удаление

## Штатное удаление пакета

```bash
# сначала вернуть APT к прямому подключению (если маршрут настраивался)
sudo har apt clear

# остановить службу и удалить пакет
sudo systemctl disable --now honest-approuter
sudo apt remove honest-approuter
```

`prerm` останавливает службу и обезвреживает наш APT drop-in (убирает директивы прокси),
чтобы `apt` не остался с неработающим прокси.

## Полное удаление с данными

```bash
sudo apt purge honest-approuter
```

`postrm purge` удаляет `/etc|/var/lib|/var/log|/run/honest-approuter`, `/opt/honest-approuter`,
симлинки `/usr/bin/har`, `/usr/bin/honest-approuter` и наш APT drop-in.

## Проверка после удаления

```bash
command -v har || echo "har удалён"
systemctl status honest-approuter 2>&1 | head -2
sudo ss -tlnp | grep -E "1080[0-9]|1180[0-9]" || echo "наши порты не слушаются"
ls /etc/apt/apt.conf.d/99-honest-approuter 2>/dev/null || echo "APT drop-in удалён"
```

Пакет не оставляет eBPF-программ (в этой версии они не используются).
