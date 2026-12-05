# CLI-справка

```
har                      TUI
har status [--json]      состояние
har start | stop | restart
har doctor [--json]      диагностика (код 1 при FAIL)
har profiles list|import -|add --uri|test [имя|--all]|remove <имя>
har proxies list|urls <имя>
har rules list | har rule add <проц> --via <профиль>|--direct|--block
                 har rule remove|enable|disable <проц>
har run --via <профиль>|direct|auto -- <команда...>   (--dry-run)
har apt status | set --via <профиль> | clear | test      (set/clear — root)
har services list
har logs [--follow] [--lines N]
har test [--all]
har backup | restore [файл]
sudo har emergency-stop
```

Коды возврата: `0` успех · `1` ошибка · `2` аргументы · `3` нет демона/прав/профиля.

Примеры:

```bash
har profiles import -                      # вставить ссылки, Ctrl+D
har run --via "Нидерланды" -- curl https://api.ipify.org
har rule add codex --via "Швеция"
har run --via auto -- codex
sudo har apt set --via "Нидерланды" && sudo apt update
har status --json | jq .profiles
```

Переменная `HAR_STATE` позволяет использовать нестандартный файл состояния (нужно для `sudo`).
