# Дизайн-система HONEST AppRouter

Основа — фирменная палитра HONEST VPN, референс композиции карточек и оригинальный логотип
с пчелой и планетой. Все токены живут в `src/Honest.AppRouter.UI/Themes/Colors.xaml`,
компоненты — в `Themes/Styles.xaml`.

## 1. Принципы

1. **Один неоновый акцент на экран.** Либо главная кнопка, либо индикатор состояния. Площадь акцента ≤ 15 %.
2. **Глубина тенями, а не градиентами.** Фон окна — единственный тихий градиент; карточки матовые.
3. **Цвет = смысл.** Акцентные цвета кодируют состояние, а не украшают.
4. **Читаемость выше эффектов.** Минимальный кегль — 11 px, контраст текста ≥ 4.5:1.
5. **Геометрия 4 px.** Отступы 4/8/12/16/24, радиусы 8/10/12/14.

## 2. Цветовые токены

| Токен | Значение | Роль |
|---|---|---|
| `Color.Background.Deep` | `#10101F` | «дно» окна |
| `Color.Background.Dark` | `#15152D` | фон приложения |
| `Color.Surface` | `#252343` | базовая панель |
| `Color.Surface.Elevated` | `#302B55` | диалоги, поповеры |
| `Color.Primary` | `#51419A` | бренд, активная навигация |
| `Color.Secondary` | `#8873DA` | вторичный акцент |
| `Color.Lavender` | `#B8B4F4` | иконки, вторичный текст на акценте |
| `Color.Text.Primary` | `#F0EEF9` | основной текст |
| `Color.Text.Secondary` | `#A9A2BC` | вторичный текст |
| `Color.Text.Muted` | `#7C7694` | подписи, метаданные |
| `Color.Accent.Cyan` | `#00D9FF` | активное состояние, серия «входящий» |
| `Color.Accent.Magenta` | `#FF36AD` | серия «исходящий» |
| `Color.Accent.Gold` | `#FFAD19` | предупреждение, переходное состояние |
| `Color.State.Success` | `#32D583` | работает |
| `Color.State.Error` | `#FF5277` | ошибка |
| `Color.Stroke.Default` | `#3A3563` | обводка карточек |
| `Color.Stroke.Strong` | `#5B5397` | границы полей ввода |

Производные: `Brush.Tint.*` (подложки бейджей, 12–18 % непрозрачности), `Brush.Nav.Active`,
`Brush.Button.Primary`, `Brush.Banner`, `Brush.Window.Background`, `Brush.Sidebar`, `Brush.Header`.

## 3. Типографика

| Стиль | Шрифт | Размер / вес | Применение |
|---|---|---|---|
| `Text.PageTitle` | Segoe UI Variable Display | 19–24 / SemiBold | заголовок раздела |
| `Text.Section` | Segoe UI Variable Display | 17 / SemiBold | крупный блок |
| `Text.CardTitle` | Segoe UI Variable Text | 14 / SemiBold | заголовок карточки |
| `Text.Overline` | Segoe UI Variable Text | 11 / SemiBold | заголовки колонок (CAPS) |
| `Text.Body` | Segoe UI Variable Text | 13 / Regular | текст, ячейки |
| `Text.BodySecondary` | Segoe UI Variable Text | 13 / Regular, `Text.Secondary` | пояснения |
| `Text.Caption` | Segoe UI Variable Text | 11,5 / Regular, `Text.Muted` | подписи |
| `Text.Metric` | Segoe UI Variable Display | 28 / SemiBold, tabular | числа KPI |
| `Text.Mono` | Cascadia Mono → Consolas | 11–12 | журналы, адреса, UUID |
| `Text.Glyph` | Segoe Fluent Icons → MDL2 | 14–16 | иконки |

Правила: не больше трёх размеров шрифта в одной карточке; все числовые значения — табличные цифры;
`TextFormattingMode=Display` для мелких кеглей.

## 4. Геометрия и тени

| Токен | Значение |
|---|---|
| `Radius.Card` / `Radius.CardSmall` / `Radius.Inner` | 14 / 12 / 10 |
| `Radius.Button` / `ButtonSmall` / `Pill` | 10 / 8 / 999 |
| `Shadow.Card` | Blur 24, Depth 6, Opacity 0.38, цвет `#08040F` |
| `Shadow.Panel` | Blur 40, Depth 12, Opacity 0.55 |
| Сетка окна | sidebar 248 (68 свёрнут), header 56, строка состояния 28, отступы контента 24 |

Тень применяется только к карточкам страницы; внутри виртуализированных списков эффекты отключены.

## 5. Компоненты

| Компонент | Реализация | Состояния |
|---|---|---|
| Карточка | `Card`, `CardFlat`, `CardInner`, `KpiCard` | hover через прозрачность, тень `Shadow.Card` |
| Кнопка | `PrimaryButton`, `SecondaryButton`, `GhostButton`, `DangerButton`, `IconButton` | hover opacity 0.88, pressed 0.72, disabled `#2A2748` |
| Переключатель | `Switch` (ToggleButton) | off `#2E2A50`, on градиент `#51419A→#8873DA` |
| Чип-фильтр | `Chip` (ToggleButton) | выбрано: подложка `#3A2F74`, рамка `Secondary` |
| Поле ввода | `Input`, `InputMultiline` | hover `Secondary`, focus `Cyan` |
| Список | `Combo` + `ComboBoxItem` | тёмный поповер, подсветка выбора |
| Навигация | `NavList` + `NavItem` | hover `Fill.Subtle`, active градиент + циановый бар 3×18 |
| Бейдж | `Controls.StatusBadge` (`OnRender`) | тона: success/error/warning/info/brand/neutral |
| График | `Controls.TrafficChart` (`OnRender`) | сетка 4 линии, заливка входящего, две серии |
| Скроллбар | тонкий 10 px, thumb `#4A4480` → `#7B74BC` | — |
| Диалог | `Card` + `Shadow.Panel`, тёмная рамка DWM | — |

## 6. Иконки

Segoe Fluent Icons (fallback Segoe MDL2 Assets): `E80F` обзор, `E705` профили, `E774` прокси,
`E71D` приложения, `E71C` правила, `E71B` подписки, `E8AB` балансировка, `E9D9` мониторинг/диагностика,
`E81C` журналы, `E72E` безопасность, `E713` настройки, `E946` о программе.
Действия: `E8C8` копировать, `E74D` удалить, `E8A7` показать файл, `E76B/E76C` свернуть панель.

## 7. Брендинг

- **Полный логотип** (`assets/branding/honest-logo-full.png`) — только «витринные» поверхности:
  раздел «О программе». Пропорции сохраняются, изображение не растягивается.
- **Компактный знак** (`honest-logo-mark.png`) — боковая панель, 30 px.
- **Иконка приложения/трея** — упрощённый бейдж: тёмная плашка (squircle, радиус 25 %),
  силуэт пчелы, точка состояния. Причина: полный логотип в 16 px нечитаем (4 цвета + ореол + текст).
  Пять состояний: серый (остановлено), фиолетовый (готово), голубой (активно), оранжевый (кольцо —
  переходное), красный (ошибка). Заливка плашки постоянна, меняется цвет силуэта и индикатор.
- Генератор ресурсов: `assets/make-brand-assets.py` (Pillow, кадры 16–256 px, ICO пишется вручную).

## 8. Адаптивность и DPI

- `app.manifest`: `PerMonitorV2`, `longPathAware`, `activeCodePage=UTF-8`.
- Проверено при 100 % (1920×1080). Раскладки страниц на `WrapPanel`/`Grid` со «звёздными» колонками,
  окно от 1000×650 до 4K.
- Свёрнутая боковая панель — 68 px, подписи скрываются, остаются иконки и подсказки.

## 9. Что осталось за рамками

Светлая лавандовая тема, режимы плотности (Comfortable/Compact), анимации перехода страниц и
английская локализация заложены архитектурно (все цвета — в ресурсах, тексты — в разметке),
но не реализованы в v0.1.0-alpha.
