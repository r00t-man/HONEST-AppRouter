# Установка

## Из DEB (рекомендуется)

```bash
scp honest-approuter_0.1.0-alpha_amd64.deb remna@host:/tmp/
sudo apt install /tmp/honest-approuter_0.1.0-alpha_amd64.deb
sudo systemctl enable --now honest-approuter
har
```

Пакет создаёт группу `honest-approuter`, каталоги состояния, симлинки `/usr/bin/har`,
системную службу. **Служба не запускается автоматически** — маршрутизация включается только вами.

SVG-512: `sha256 d6f5cae2dca5332838129664d2fc3070547d9b8e74957aa257874b84f1026341`

## Проверка

```bash
har --version        # har 0.1.0-alpha, xray 26.11.9
har doctor           # окружение, права, eBPF, демон
har status
```

## Требования

- Ubuntu 22.04+/Debian 12+, x86_64, systemd;
- .NET не нужен (self-contained);
- для Codex — Node.js (`apt install nodejs npm` или официальный tarball в `/opt/node`).
