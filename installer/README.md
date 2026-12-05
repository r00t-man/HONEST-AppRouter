# Установщик HONEST AppRouter

Каталог содержит сценарий Inno Setup и ресурсы оформления.

```
installer/
  honest-approuter.iss        основной сценарий установщика (v0.2.0)
  assets/
    generate-assets.ps1       генерация фирменных BMP/ICO из логотипа
    wizard-large.bmp          164×314  — баннер мастера (1x)
    wizard-large-2x.bmp       328×628  — баннер мастера (2x, HiDPI)
    wizard-small.bmp          55×55    — верхний правый угол
    wizard-small-2x.bmp       110×110  — то же, 2x
    setup.ico                 иконка Setup.exe и деинсталлятора
    EULA.txt                  лицензионное соглашение (RU + EN)
    README-SETUP.txt          страница «перед установкой»
  honest-approuter.iss        исторический сценарий (0.1.0), не используется
```

## Сборка

```powershell
# полный цикл: тесты → публикация self-contained → копирование ProxyBridge → установщик
powershell -ExecutionPolicy Bypass -File scripts\build-windows.ps1

# только установщик (приложение уже опубликовано)
powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1
```

Требуется Inno Setup 6 (https://jrsoftware.org/isdl.php). Скрипт ищет `ISCC.exe`
в `%LOCALAPPDATA%\Programs\Inno Setup 6`, `C:\Program Files (x86)\Inno Setup 6`,
`C:\Program Files\Inno Setup 6`.

Версия установщика берётся из метаданных `Honest.AppRouter.exe`
(`FileVersion` → `Major.Minor.Patch` + канал `-alpha`), числовая версия ресурсов
передаётся отдельно (`/DAppVersionNumeric`), т.к. Inno Setup не принимает
суффиксы в `VersionInfoVersion`.

## Что попадает в установщик

| Источник | Назначение |
|---|---|
| `dist\windows-release\app\*` | приложение (self-contained, .NET внутри) |
| `dist\windows-release\app\xray\*` | Xray-core 26.11.9 + geoip/geosite |
| `dist\windows-release\app\proxybridge\*` | ProxyBridge 4.3.0 + WinDivert DLL/SYS |

PDB-файлы исключены. Пользовательские данные не включаются никогда.

## Проверка

```powershell
powershell -ExecutionPolicy Bypass -File scripts\verify-installer.ps1
```

21 проверка: артефакты, SHA-256, состав, отсутствие секретов, подписи компонентов.

## Установка/удаление в автоматическом режиме

```powershell
$setup = "dist\windows-release\HONEST-AppRouter-Setup-v0.2.0-alpha-x64.exe"
Start-Process $setup -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/LOG=C:\Temp\har.log' -Wait
& "$env:ProgramFiles\HONEST\AppRouter\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES
```

Для тестов без повышения прав (не влияя на рабочую установку) можно добавить
`/PRIVILEGESREQUIRED=lowest /DIR="$env:TEMP\HAR-Test"`.

## Код сценария (`[Code]`)

- `PrepareToInstall` — останавливает только наш процесс (`Honest.AppRouter.exe`).
- `CurStepChanged(ssPostInstall)` — проверяет наличие AppRouter, Xray, ProxyBridge,
  WinDivert и сохранность профилей; пишет результат в лог установки,
  в интерактивном режиме показывает сводку.
- `InitializeUninstall` / `CurUninstallStepChanged` — по умолчанию сохраняет
  пользовательские данные; при интерактивном удалении спрашивает разрешение на удаление.
- `[UninstallRun]` — удаляет только правила брандмауэра с префиксом
  `HONEST-AppRouter-KS` и временный каталог `runtime`.

## Cyber Launcher (ревизия v0.2.0-alpha-Cyber)

`src/Honest.AppRouter.Setup/` — WPF-лаунчер, который показывает фирменный интерфейс
(тёмное окно 980×640, живая сетевая сцена, фиолетовая полоса реального прогресса,
HUD со статусами) и запускает ядро `honest-approuter.iss` в тихом режиме.

Сборка:

```powershell
# 1) ядро (Inno) — пишет реальный прогресс в /STATUSFILE
ISCC.exe /DAppVersion=0.2.0-alpha /DAppVersionNumeric=0.2.0.0 installer\honest-approuter.iss
copy dist\windows-release\HONEST-AppRouter-Core-v0.2.0-alpha-x64.exe installer\payload\setup-core.exe

# 2) лаунчер (встраивает ядро ресурсом)
dotnet publish src\Honest.AppRouter.Setup\Honest.AppRouter.Setup.csproj -c Release -r win-x64 --self-contained true -o dist\windows-release\cyber
```

Артефакт: `dist\windows-release\HONEST-AppRouter-Setup-v0.2.0-alpha-Cyber-x64.exe`.

Режимы:

| Запуск | Поведение |
|---|---|
| без параметров | UAC → фирменный интерфейс → установка |
| `/VERYSILENT` и др. ключи Inno | интерфейс не показывается, аргументы пробрасываются ядру |
| `--capture <dir>` | прогон всех страниц с сохранением PNG (для скриншотов/регрессии) |
| `HAR_CYBER_TEST=1` | без UAC, установка в `%TEMP%\HAR-Cyber-Test` (автотесты) |

Структура:

```
src/Honest.AppRouter.Setup/
  App.xaml(.cs)              UAC, режимы запуска, логирование сбоев
  MainWindow.xaml(.cs)       страницы мастера, навигация, установка
  CyberVisualizer.cs         анимированная сцена (карта, тоннель, стойки, график)
  CyberProgressBar.cs        фирменная полоса прогресса
  SetupRunner.cs             извлечение ядра, /STATUSFILE, парсинг прогресса
  Theme.xaml                 палитра, шаблоны кнопок/полей/чекбоксов
installer/assets/            EULA, wizard-картинки, иконки
installer/payload/           встроенное ядро setup-core.exe
```