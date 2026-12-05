# Резервное копирование и восстановление

Состояние (профили, правила, APT-привязка) лежит в одном JSON:

```
/etc/honest-approuter/state.json        (0660 root:honest-approuter)
```

## Резервная копия

```bash
sudo har backup
# → /var/lib/honest-approuter/backups/state-YYYYMMDD-HHMMSS.json (0600)
```

## Восстановление

```bash
sudo har restore                       # последняя копия
sudo har restore /path/state-....json  # конкретный файл
sudo systemctl restart honest-approuter
```

## Что сохраняется при обновлении пакета

DEB не перезаписывает `/etc` и `/var/lib` → профили и правила **сохраняются** при `apt install -y ./pkg`.
При `purge` каталоги удаляются (сознательно).

## Вручную

```bash
sudo cp /etc/honest-approuter/state.json ~/har-state-backup.json
sudo chown $USER ~/har-state-backup.json
```
