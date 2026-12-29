# WinNotch — Parallel C

**Active visual contract (2026-12-29).** Owner-selected reference: Parallel C, approved mockup package Parallel C Rev2.2 (HANDOFF.md, SPEC.md, index.html and STATE_COVERAGE.csv in the approved design handoff). This file records source-safe design constraints; no external project assets or implementation code are included. Historical directions below are retained for context only. Do not mix OLED Linear, Dark Precision, Signal Edge, Impulse or mandatory Home into the new design. The current approved Impulse build is an intact rollback reference, not the new design baseline.

## Foundations
- Flat black instrument surface `#000000`; inner edge / neutral control `#121212`; selected neutral `#242424`; hairline `#171717`, track `#323232`. Primary `#F5F5F7`, secondary `#929298`, tertiary `#818186`. No nested decorative web cards, unnecessary borders, or gradients (weather art only in its own approved surface).
- Configurable user accent, new reference default `#0A84FF` when no saved user choice; semantic colors are independent. CPU/RAM/GPU `#0A84FF/#5BE0E2/#FF8FB6`; Codex/Claude/Antigravity/Cursor `#98DBB0/#E5A385/#9CB9FF/#D4D5DF`; positive/warning/error `#6CC892/#E5C890/#E78284`.
- Segoe UI Variable, fallback Segoe UI; tabular figures, 21 DIP quota numerals, 10.5 label, 10 reset, 15 section/provider heading, 12 body. Use system-provided fonts; no unlicensed asset bundling.
- C geometry: 760 by 200 DIP AI Usage reference; other pages fit measured content. Top collapsed 32 DIP / group gap 8 / edge padding 22, same gaps at S/M/L; S icon, M useful short value, L label and value. Separate independent widget visibility. Paired quota bars, honest unknown states. Critical alerts, running timer and record Stop preserved. Side S32/M44/L72 DIP, upright icons/text and vertical 8 DIP group gap, intentional work-area fallback.
- Stable 24–26 DIP flat section targets with 4 DIP gap; only one active indicator (2 DIP underline), independent keyboard focus. Clock fixed, global gear right. 11 reachable sections; no Home. Narrow or portrait reflows rather than crops. Side expanded text upright, real work area measured. Hover/pressed never move controls. Selection and transitions reduced-motion aware.

## First vertical slice
Implement common shell/theme, collapsed information density, native navigation, and AI Usage first; compare real renders against the owner-selected C reference, not HTML or image prototypes. Quota cells side by side for actual Codex 5h/week; 4 DIP bars, numbers/reset only when reported. Future provider rows are concise honest unavailable states, not fabricated accounts or quota. Provider names/semantic rails are extensible, no unapproved provider process or account access. Keep direct widget routing and settings persistence. If side geometry cannot be safely matched, declare that gate incomplete instead of claiming acceptance.

Other surfaces and independent backend work arrive as separately reviewed phases (Player, System, Clipboard & Files, Devices/Sony, Calendar, Weather, Notifications, Sound/Display, Tools, Settings). Parallel Player uses a nominal 440×200 active / 440×180 idle shell, real 48 DIP artwork, centered solid transport icons, true source and position, and semantic media progress #C07BC1. The compact single-row header retains all configured routes in native keyboard-accessible overflow; the selected visible route stays on the header. Idle playback controls are disabled rather than fabricated. GSMTC currently exposes automatic actual source, not a manual source selector, album metadata, lyrics or likes; do not imply those unsupported actions. Apply native WPF behavior, preserve existing data/controls, actual feature capabilities and permission boundaries. Weather Rev2.2 distant-light is painted with an absolute radial brush on the actual outer capsule geometry: #10202C at 0%, #0E1A25 at 22%, #081018 at 50%, #02060A at 73%, black at 100%; center (.228w,.451h), radii (.23w,.64h) in the roomy upright panel. Portrait reflow adapts the same outer brush to the measured current-observation height so the natural falloff ends before the forecast, without a nested mask/card. Valid fresh conditions only; stale/error/loading/unknown states remain black. Keep actual next-four-day forecast rather than duplicating today, common temperature range domain, source attribution and real city editor. Quiet native transform motion only while the valid weather view is loaded and visible, reduced-motion respected; no overlay on controls. Proposed features and mock values are not proof of working integrations. Do not copy external source/assets; reference attribution: BrimDeck (MoFeng2223), pinned 3c2494d965315427f25feaa84560073f6a4c19d6, Apache-2.0.

Parallel System uses the 760x240 DIP roomy shell (+24 DIP side shoulders), a flat metrics/app split, and retains independent actual CPU/GPU/RAM histories, logical processors, reported RAM/VRAM/disk capacities and shared-scale network traces. On genuinely narrow work areas metrics and process list reflow into one intentional vertical viewport. Keep CPU/RAM sorting and stable numeric lanes; no per-process GPU sort without a supporting collector. Unknown is distinct from measured zero. The active Parallel System uses canonical semantic colors regardless of saved Impulse palette; the persisted legacy palette remains available to Clipboard until that screen is migrated and must not overwrite user preferences.

Parallel Clipboard/File Shelf uses the 760x240 DIP roomy shell, a measured 60/40 split with flat inline filters and compact actual file rows. C defaults do not override stored group colors or the explicit optional vivid Impulse Clipboard palette. Narrow displays use a real subpage switch and accessible group overflow. Capture timestamps are added only when an item is actually recorded; existing unknown timestamps remain absent. Clipboard clear is a captured in-app confirmation; it removes only eligible unstarred history entries, or only stars in Favorites. File removal still deletes only captured shelf copies, never the originals.

Parallel Notifications uses a 620x250 DIP roomy shell and accessible bounded header overflow. Local-only feed consumes the available width rather than showing empty detail. Selected real supplied body opens detail, narrow layout grows only when necessary and retains scroll when capped. Permission status is factual with only supported explicit Windows actions; no inferred event routes or fake notifications.

## Native review and release gate
- Actual WPF captures RU/EN, wide and narrow, 100/125/150%, top and side when implemented, synthetic fixtures only. Verify fixed sizing and hit targets, overflow accessibility, keyboard focus, motion, route transitions, unavailable/empty/long data, independent settings and rollback. Preserve all prior automated functional gates.
- Do not use live clipboard, files, account tokens, microphone, monitors, or user preferences for fixtures. Do not claim physical hardware validation from a fixture.
- [Visual baseline protocol](visual-baselines/README.md) governs approval. New native renders remain candidates until explicitly approved by owner. One logical task per commit. Keep live build, prior branches, and release workflow untouched until authorized.

---

## Historical design system — superseded for Parallel C

# WinNotch · OLED Linear

Это компактный прибор у верхней кромки экрана, не миниатюра диспетчера задач. На первом плане факт и следующее действие: трек и пауза, устройство и заряд, файл и перенос. Референс нужен для иерархии, а не для копирования чужих рисунков и координат.

## Основа и словарь

Размеры в DIP. Шаг 4: внутри строки 4, между родственными полями 8, между группами 12. У страницы одна внешняя рамка отступов: не складывайте поля оболочки, вкладки и карточки. Силуэт выемки сверху; снизу мягкие углы, не плавающая овальная панель. Не добавлять акрил, внешние тени, шум или неон. Тема и акцент остаются настройками.

| Роль | Ресурс WPF | Правило |
|---|---|---|
| Основной / вторичный текст | LinearText / LinearMuted | Название и пояснение; не приглушать весь контейнер ради подписи |
| Поле, граница, hover, pressed | LinearSurface / LinearBorder / LinearHover / LinearPressed | Тёмный графит на OLED; граница 1 DIP, без второго контура |
| Заголовок / основной / подпись | LinearTitle / LinearBody / LinearCaption | 16 semibold / 13 regular / 11 regular DIP; RU и EN, без принудительного uppercase |
| Число | LinearValue | 18 semibold, табличные цифры; единица рядом, не заменять подпись одной иконкой |
| Действие | Accent | Цвет выбора пользователя. Не красить обычные подписи, время сброса и кодек |
| Мониторинг | LinearCpu / LinearRam / LinearGpu | CPU — голубой, RAM — фиолетовый, GPU — янтарный; текст и единицы обязательны |

## Контрольные рецепты

- Навигация: закреплённая строка прямых вкладок, время по центру, настройки всегда справа. Равный шаг кнопок; не убирать обычные разделы в «Другие». Указатель не должен выпадать из окна при смене страницы. Высота определяется содержимым с ограничением рабочей области; только переполняющаяся область прокручивается.
- Мышь: простая кнопка 24–28 высотой, пиктограмма 16–18 внутри; режим Sony имеет утверждённый рисунок. Отдельная кнопка не обязана быть отдельной карточкой. Hover подсвечивает поверхность, нажатие видно до отпускания, действие только при отпускании внутри; клавиатурный фокус различим и без рамки. Отключённое действие остаётся на месте и объясняет причину. Акцент не единственный признак выбора.
- Главная: три равных контрола, без фиктивной пустой колонки. Обложка — визуальная точка входа; название важнее исполнителя. Строка транспорта и перемотка не исчезают при длинном тексте. Регуляторы системы слева, три режима наушников + шестерёнка справа. Отключённые Sony приглушены и не выполняют команды; отсутствие устройства не создаёт дыру. Ползунки реагируют во время drag, поддерживают drag с трека и курсор-руку.
- Монитор: сразу видны CPU/RAM/GPU со своими цветами; при выборе — подробная история и единицы. Не принимать недоступное измерение за 0%. Не заводить новый опрос на каждый виджет. История сохраняется при возврате.
- Буфер и файлы: 2:1, у каждого потока своя ось и заголовок. Видимые фильтры, не выпадающий список. Для ссылки отдельно домен и путь, для кода моноширинный шрифт, для цвета образец и значение. Полка показывает тип, имя, размер.
- Устройства: имя, заряд и относящиеся к устройству операции; не плодить серые подложки и кнопки ручного обновления/карандаш. Шестерёнка устройства и шестерёнка приложения имеют разные доступные названия. Подробные настройки Sony сохраняют закреплённую шапку.
- Календарь: матрица дней и события выбранной даты рядом; день выбора, сегодняшний день и событие — разные признаки. Погода: место и температура, затем одинаковые колонки прогноза; при пустом городе одно короткое действие. Уведомления: источник/время вторичны, заголовок первичен; длинная лента не растягивает экран.
- Пусто, идёт загрузка, нет разрешения, нет устройства и ошибка — разные состояния. Не вставлять фиктивные данные/индикаторы в приложение. Не добавлять постоянную анимацию, таймер или сетевой запрос ради оформления.

## Как принять изменение

1. Открыть именно WPF-реализацию, не рендер-концепт. Проверить главную, монитор, передачу, устройства, календарь, погоду, уведомления, настройки и дополнительные панели. Сопоставить высоту, поля, размер текста, навигацию и назначение элементов; одного скриншота главной недостаточно.
2. Проверить на 100/125/150%, с длинным русским названием и английскими данными, с Sony и без, с пустым и наполненным списком. Не путать рендер в нескольких DPI с физическим перемещением окна между мониторами: явно указать, что тестировалось.
3. Провести Tab → Space/Enter и press → drag outside → release. Проверить выбор, hover, pressed, disabled, фокус, края ползунков, отсечение и лишний скролл. Отсутствие мыши или устройства не должно ломать страницу.
4. В PR приложить реальные снимки на безопасных синтетических данных. Указать размер в DIP, экраны и состояния, где ручной проверки не было. Один коммит — одно логическое изменение. Не считать тестом сравнение с жёстко прописанными координатами старой версии.

## Зафиксированная геометрия и плотность (итерация 29.12)

- Раскрытая панель: общая ширина 680 DIP либо доступная ширина дисплея; вкладки одной ширины на одном дисплее. Высота определяется содержимым, не смещая верхнюю строку, часы и шестерёнку; на узком дисплее перенос навигации одинаков для всех вкладок. Цели нажатия и выбранный фон навигации — квадрат 24×24 DIP. Не увеличивай контролы из-за того, что осталась свободная площадь.
- Верхнее примыкание — малая вогнутая галтель 6–12 DIP, а не вытянутые плечи. При отрыве непрерывно переходит в выпуклые углы обычной плавающей капсулы. Форма учитывает DPI; без подмены геометрии при перетаскивании.
- Монитор: не ограничивайся тремя однотипными графиками. Компактные текстовые селекторы CPU/RAM/GPU без серых плиток, активная линия под числом; история, столбцы логических процессоров, полосы памяти и диска, занятая VRAM при наличии, разноцветные графики приёма/отправки сети, сортируемый список процессов справа. Не показывай неизвестные показатели как ноль; новые подробные измерения работают только при открытой вкладке, без дублирующих фоновых циклов.
- Буфер: тип определяется без участия пользователя; ручное назначение категории — вторичное действие, а не выпадающий список на каждой строке. Ссылка — домен и приглушённый остаток, код — моноширинный шрифт, цвет — образец, файл — имя, размер и фактическая дата создания при доступности. Скроллбар: видимая тонкая дорожка/ползунок около 4 DIP, зона захвата не менее 12 DIP; без дефолтных кнопок Windows.
- Любую правку проверяй через [визуальную приёмку и эталонные скриншоты](visual-baselines/README.md). Не назначай красивый концепт эталоном автоматически; кандидат становится эталоном только после согласия владельца.
## Уточнение после живого ревью 29.12 (приоритет над предыдущими правилами)

- Главная — персональная панель, а не обязательный набор виджетов. Через «+» можно выбрать музыку, громкость, яркость, Sony, Codex, таймер, погоду, систему и устройства; выбор сохраняется. Пустая панель компактна и оставляет доступ к выбору. Дублирующие вкладки «Плеер» и Codex по умолчанию скрыты; их можно вернуть в настройках. Не удалять функциональность.
- Оболочка: 680 DIP на широком экране, квадратные кнопки навигации с зазором 4 DIP и стабильными координатами; высота зависит от полезного содержимого. Не раздувать пустые страницы и не показывать нижние ручку и замок; блокировка остаётся в настройках.
- Монитор: все три группы CPU/RAM/GPU видны одновременно. Логические ядра — цветная наполняемость без серой подложки. История ядер, сети и остальных лёгких показателей сохраняется между вкладками; дорогой опрос процессов/VRAM только на открытой странице. Не подменять неизвестные значения нулями.
- Буфер: автоматическое определение типа, явное действие назначения группы, также через контекстное меню; очистка только активной категории с подтверждением, без избранного. Полку файлов, одобренную пользователем до этого ревью, не переделывать.
- Заряд: белый при нормальном уровне, жёлтый ниже 50%, красный ниже 20%, зелёный только при подтверждённой зарядке. Если источник не сообщает факт зарядки, не выдумывать его. Компактные карточки без пустых панелей.
- Погода с собственной векторной иллюстрацией и четырьмя температурными диапазонами; календарь — поля ввода без обрезания; уведомления — понятный источник/состояние доступа, утилиты — целые иконки. Не добавлять непроверенные интеграции ради заполнения места.
- Критерий продукта: экономить реальные действия пользователя в Windows (например, режим Sony на созвоне или смена ориентации монитора), не копировать конкурента и не наполнять интерфейс функциями без пользы. Снимки WPF только кандидаты, визуальное утверждение остаётся за владельцем.
## Dark Precision — пилот Home
Принятое название направления для пилота Home: Dark Precision. Montserrat, чёрная плоскость, нейтральные шкалы, оранжевая реакция текста/иконок коротких фактов без фоновой заливки. Play/Pause сохраняет позицию; треугольник оптически центрируется. Метрики CPU/GPU/RAM остаются в разделе «Система», не в закреплениях Home. Управление наушниками появляется только при наличии распознанной поддерживаемой модели; прежний бит закрепления сохраняется. Поддержка других моделей не подразумевается.