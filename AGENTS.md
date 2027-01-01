# WinNotch
Рабочий язык документации и интерфейса — русский. Приложение рассчитано на Windows 11 x64. Команды сборки и проверок приведены в README.md. Если SDK находится в .tools/dotnet, используйте его локально. Не включайте кэш, профили, содержимое пользовательских сессий или бинарные артефакты в исходники.

Сохраняйте границы из ARCHITECTURE.md. Не выполняйте I/O, декодирование и ожидание COM в обработчиках ввода или кадра. Подписки должны иметь симметричное освобождение. Учитывайте отключённые эффекты Windows и отсутствие устройств. Не добавляйте демонстрационных данных в приложение.

После изменения собирайте Release, запускайте проверки, проверяйте затронутые сценарии и обновляйте PLAN.md. Указывайте условия измерений. Для тестов не меняйте пользовательскую громкость, настройки запуска или состояние чужих плееров.

При изменении UI соблюдать [дизайн-систему WinNotch](docs/DESIGN_SYSTEM.md); проверять затронутые вкладки в реальном WPF.

Для любых визуальных правок следуй также [протоколу утверждения и сравнению реальных WPF-рендеров](docs/visual-baselines/README.md). Не заменяй явно согласованные эталоны без разрешения владельца; рабочий CI не означает, что дизайн принят.

При командной разработке соблюдай [роли и протокол команды WinNotch](docs/TEAM_WORKFLOW.md).

## Active visual direction
For the Parallel WPF branch, use DESIGN.md and the active Parallel C section in docs/DESIGN_SYSTEM.md. Historical visual specifications are no longer implementation instructions. Do not reintroduce old visual directions, alter approved rollback branches, or treat design mockups as WPF baselines. Preserve all safety and verification rules above.

## Active Git workflow
This section supersedes historical checkout-per-experiment and branch/PR routing in docs/TEAM_WORKFLOW.md.
- Use one canonical repository and at most one shared feature worktree plus one optional independent review worktree. Reuse them across atomic commits; coordinate disjoint files and serialize shared index/build access. Do not create a clone or worktree per agent.
- Verify the exact commit and relevant checks, then promptly fast-forward-push only to the currently authorized private development branch; verify the remote SHA. Stop on divergence or changed authorization; never force-push, push main/tags/archives, or publish a release as part of this workflow.
- Retire a worktree only after owners have stopped its processes, commits are reachable through retained local refs (and the authorized remote if applicable), unique dirty/untracked state and acceptance receipts/packages are preserved and verified, and status is clean. Preview cleanup with exact ignored paths and confirm no tracked files/reparse points; remove only identified regenerable outputs, never broad clean/reset/prune or shared SDKs. Use native `git worktree remove` without force; leave refs intact.
