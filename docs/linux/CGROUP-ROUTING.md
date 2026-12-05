# cgroup-маршрутизация (статус)

**Не реализовано** в v0.1.0-alpha. Зависит от eBPF-backend (`reports/phase-10-linux/EBPF-VALIDATION.md`).

Что есть сейчас: правила по имени процесса (`har rule add codex --via …`), применяемые в `har run --via auto`.
Это не изолирует два одновременных экземпляра одного приложения — для них требуется hook на cgroup v2.

Предпосылки проверены: `cgroup2fs`, BTF, bpffs, bpftool. Отсутствуют: `clang`, `libbpf-dev`.

План: `systemd-run --scope -p Delegate=yes --unit har-<id>` → привязать PID-cgroup к профилю →
relay в локальный SOCKS5 → проверить независимость двух экземпляров и очистку после завершения.
