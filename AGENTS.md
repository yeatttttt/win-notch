# WinNotch
Рабочий язык документации и интерфейса — русский. Приложение рассчитано на Windows 11 x64. Команды сборки и проверок приведены в README.md. Если SDK находится в .tools/dotnet, используйте его локально. Не включайте кэш, профили, содержимое пользовательских сессий или бинарные артефакты в исходники.

Сохраняйте границы из ARCHITECTURE.md. Не выполняйте I/O, декодирование и ожидание COM в обработчиках ввода или кадра. Подписки должны иметь симметричное освобождение. Учитывайте отключённые эффекты Windows и отсутствие устройств. Не добавляйте демонстрационных данных в приложение.

После изменения собирайте Release, запускайте проверки, проверяйте затронутые сценарии и обновляйте PLAN.md. Указывайте условия измерений. Для тестов не меняйте пользовательскую громкость, настройки запуска или состояние чужих плееров.

При изменении UI соблюдать [дизайн-систему WinNotch](docs/DESIGN_SYSTEM.md); проверять затронутые вкладки в реальном WPF.

Для любых визуальных правок следуй также [протоколу утверждения и сравнению реальных WPF-рендеров](docs/visual-baselines/README.md). Не заменяй явно согласованные эталоны без разрешения владельца; рабочий CI не означает, что дизайн принят.

При командной разработке соблюдай [роли и протокол команды WinNotch](docs/TEAM_WORKFLOW.md).

## Active visual direction
For the Parallel WPF branch, use DESIGN.md and the active Parallel C section in docs/DESIGN_SYSTEM.md. Historical visual specifications are no longer implementation instructions. Do not reintroduce old visual directions, alter approved rollback branches, or treat design mockups as WPF baselines. Preserve all safety and verification rules above.
