# Codex CLI через VPN

## Установка

```bash
sudo apt install -y nodejs npm
sudo npm install -g @openai/codex
codex --version
```

Если dpkg заблокирован (unattended-upgrades) — Node можно поставить tarball-ом в `/opt/node`.

## Запуск

```bash
har run --via "Швеция" -- codex        # разовый запуск
har rule add codex --via "Швеция"      # постоянное правило
har run --via auto -- codex            # применит правило
```

## Реальное ограничение

Codex (как и `node fetch`) **не читает** `HTTP_PROXY`/`ALL_PROXY`. Через `har run` процесс запускается
с корректным окружением, но его собственный HTTP-клиент прокси игнорирует — трафик идёт напрямую.
Проверено на сервере: `node -e "fetch(...)"` под `har run --via NL` вернул прямой IP.

Поэтому «Codex через VPN по переменным окружения» **не считается работающим**. Для него требуется
прозрачный eBPF/cgroup backend (не реализован) либо настройка прокси внутри Codex, если его версия
это поддерживает.

Что уже подтверждено: установка Codex шла через VPN (`npm`), сам бинарник запускается под `har run`,
а `curl`, `git`, `npm` и `apt` действительно ходят через выбранный профиль.
