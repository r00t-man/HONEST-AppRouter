# Диагностика проблем

| Симптом | Причина | Решение |
|---|---|---|
| `har` показывает «профилей 0», хотя они есть | пользователь не в группе `honest-approuter` (нет чтения `/etc/.../state.json`) | перелогиниться или `sg honest-approuter -c har` |
| `apt` не работает: `Connection refused 127.0.0.1:11805` | служба остановлена, APT направлен в прокси | `sudo systemctl start honest-approuter` или `sudo har apt clear` |
| `har run`: «Локальный прокси профиля не запущен» | демон не работает | `sudo systemctl start honest-approuter` |
| `node: libatomic.so.1` | минимальный образ без libatomic | `sudo apt install libatomic1` |
| `har` в TUI не рисуется | нет интерактивного TTY / не UTF-8 | запускать в SSH-терминале с UTF-8, не через `sh -c` |
| Профиль «Timeout туннеля» | входной сервер недоступен | проверить `har profiles test <имя>`, сменить узел |
| Порты заняты после сбоя | остался процесс `xray` | `sudo systemctl restart honest-approuter` |
| Codex не идёт через VPN | игнорирует переменные прокси | нужен eBPF-backend (не реализован) |

## Полезное

```bash
har doctor                 # что есть в системе
har status --json | jq     # машинное состояние
sudo journalctl -u honest-approuter -n 50
har logs --follow
sudo ss -tlnp | grep xray
har test --all             # реальные проверки туннелей
```

Полные логи: `/var/log/honest-approuter/har.log`.
