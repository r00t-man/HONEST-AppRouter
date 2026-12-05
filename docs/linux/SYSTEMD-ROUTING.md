# Маршрутизация служб systemd (статус)

**Не реализовано** в v0.1.0-alpha. Зависит от eBPF/cgroup-backend.

Запланированный интерфейс:

```bash
har services list
har service route test-bot.service --via netherlands
har service route test-worker.service --direct
har service unroute test-bot.service
```

Правила: только свои drop-in файлы `90-honest-approuter.conf` в каталоге
`/etc/systemd/system/<unit>.d/`; чужие unit-файлы и drop-in не изменяются; существующие службы
без необходимости не перезапускаются; удаление правила удаляет только наш drop-in.

Сейчас `har services list` показывает работающие службы и явно сообщает, что маршрутизация служб
требует прозрачного backend.
