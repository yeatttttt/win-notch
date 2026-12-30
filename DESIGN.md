# WinNotch — Parallel C (active)

The owner selected **Parallel C**, including the distinct weather direction, on 2026-12-29. This is the current design direction for the separate WPF implementation. [docs/DESIGN_SYSTEM.md](docs/DESIGN_SYSTEM.md) contains the implementation contract. Treat earlier visual styles, sizes and Home directions in the historical portion below as superseded, not instructions to reintroduce them. Existing functionality, persistence and safety constraints remain in force.

A design reference is not approval of a native build. No live WPF screenshot is approved merely by matching the reference. The active design is implemented and reviewed surface by surface, with actual WPF evidence and persistent previous working revisions.

---

## Historical design notes — superseded for Parallel C

# Поведение и оформление
Капсула чёрная. Сверху остаётся узкий зазор, по центру — ось симметрии. Фон вне силуэта полностью прозрачен. Для текста используется Segoe UI Variable, для команд — одноцветные пиктограммы. Светлый заголовок, приглушённый исполнитель, вторичные подписи и табличное время. Цвет даёт обложка.

В покое виден только силуэт. При воспроизведении слева находится обложка, по центру название, справа индикатор сигнала. Наведение немного увеличивает силуэт. Щелчок по фону переключает панель даже во время перехода. Кнопки и ползунки обрабатывают ввод отдельно. Временное сообщение не сбрасывает намерение пользователя открыть панель. Приоритет у раскрытой панели.

Края и радиус движутся непрерывно. Содержимое размещается заранее и проявляется по мере раскрытия. Смена цели сохраняет текущую скорость. При отключённых анимациях Windows переход происходит сразу. Длинные строки усекаются, недоступные команды приглушаются. Без метаданных остаются доступными системная громкость и настройки.

## Размеры в DIP
Верхний отступ равен 8. Базовый силуэт занимает 104 × 30, компактный режим 246 × 42, сообщение на две секунды 268 × 48. Наведение добавляет 12 к ширине и 4 к высоте. Панель занимает 392 × 218 с радиусом 32. Весь силуэт остаётся внутри неподвижной поверхности 422 × 250.

Критически затухающая пружина рассчитывается аналитически. Сначала гаснет компактная строка. После 45% раскрытия проявляется панель, после 72% доступны её элементы управления. Нажатие по свободной части силуэта меняет направление в любой момент. Состояние таймеров и прочих будущих виджетов пока не реализовано.
