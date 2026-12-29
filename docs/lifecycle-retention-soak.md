# Lifecycle retention soak (synthetic, detached)

Отдельный тест поверх `d42691b` (точечное исправление скрытого pinned owner на базе 216540c). Production код в этом коммите не меняется. Стандартный `--lifecycle-retention-soak`: 10 warmup + 100 measured mixed route cycles. `--lifecycle-retention-soak-long`: 10 + 200 в одном процессе, только для длительного наблюдения. Не включён в быстрый штатный gate; `--pinned-lifecycle` остается отдельным коротким regression и частью `--section-ui`.

## Проверяемые инварианты

- Настоящая detached Capsule (Files, Clipboard, Tools, collapse/reopen, явный отказ pin, периодический palette rebuild), реально создаваемые ClipboardPage, TransferPage, FileShelf и ToolsPanel. `Loaded/Unloaded` для Clipboard вручную моделируют уход/возврат, поскольку нативное окно не создаётся; after-unload late `Render` должен оставлять row root пустым. Старый row menu PlacementTarget очищен, pending clear/editor/owner отпущены, выбранные типы и конкретные bitmap payloads совпадают только с актуальной историей. Каждый из двух synthetic history ограничен 50 items, 64 MiB raw budget, в тесте максимум 3 MiB; protected favorite/group сохраняются. Дополнительная Legacy ClipboardPage проверяется каждый второй цикл. Файл synthetic group catalog не изменяется, shelf из двух fixture-файлов сохраняется, выбор снимается при выходе, один и тот же shelf переносится при rebuild.
- Фабрика pin выдаёт новый disposable WPF owner с synthetic bitmap и fake observer (либо настоящий ParallelImageReader с fake OCR/изображением, запрещёнными нативными choose/paste/file callbacks). При видимой повторной layout один owner и одна его подписка, при отказе прежний owner не сброшен; при уходе `ActivePinnedView=null`, host.Children=0, родитель старого owner=null, создано=освобождено, fake observer=0 и поздний event не вызывает его. После отмены/ухода реальная detached OCR page не публикует завершившийся fake результат. Цикл проверяет отсутствие PresentationSource, native HWND и outside mouse hook.
- Сборка не читает пользовательскую историю, заметки, настройки, микрофон, устройства, системный clipboard; не запускает рабочий WinNotch. Весь storage — temporary fixture. Тест не измеряет native HWND lifetime/delivery или живой рабочий профиль пользователя.

## Результат

Release x64 0 ошибок/0 предупреждений. Два независимых свежих запуска 100 measured cycles — по 2590 assertions, 198 disposable owners создано и освобождено, 0 subscriptions, 11 fake OCR runs, 50 legacy cycles, 4 transfer rebuilds. Непрерывный 200-cycle — 4956 assertions, 380/380, 0 subscriptions, 21 fake OCR runs, 100 legacy cycles, 9 transfer rebuilds. Объективные gate — только состояние перечисленных roots/counters и ограничение raw history; нет произвольного RAM-порога.

### Информационный process-only замер (bytes)

Считываем собственный процесс после warmup и после каждого 20-cycle блока при dispatcher idle. PrivateBytes = Process.PrivateMemorySize64 (private commit), WorkingSet = Process.WorkingSet64 (resident, включая shared pages). Managed heap estimate = `GC.GetTotalMemory(false)`, cumulative managed allocated = `GC.GetTotalAllocatedBytes(false)` минус warmup baseline, не размер живых объектов. WeakReference счётчики наблюдательные, не assert. Ни GC.Collect, ни финализаторного/working-set trim.

| Run / measured cycle | PrivateBytes | WorkingSet | Managed heap estimate | Allocated since warmup |
|---|---:|---:|---:|---:|
| 100 A / 0 | 80179200 | 145358848 | 41247640 | 0 |
| 100 A / 100 | 108359680 | 186785792 | 47688064 | 1211682160 |
| 100 B / 0 | 80068608 | 145203200 | 41246952 | 0 |
| 100 B / 100 | 108105728 | 186236928 | 47886104 | 1211802736 |
| 200 / 0 | 80330752 | 145534976 | 41247608 | 0 |
| 200 / 100 | 108093440 | 185982976 | 42932176 | 1218492528 |
| 200 / 120 | 113246208 | 192008192 | 44232176 | 1525527328 |
| 200 / 160 | 117141504 | 198905856 | 50836304 | 2103666840 |
| 200 / 200 | 110944256 | 193552384 | 46443656 | 2696949448 |

100-cycle drift reproducible under this allocation-heavy workload, not a proof of leak. In the 200-cycle process private/WS peak at 160 then decrease, managed estimate fluctuates; cumulative allocation grows as expected from repeated WPF rebuilds, not retained bytes. Natural generation-2 collections at warmup/100/120/200: 4/5/6/7. Evicted bitmap weak alive at 100: 56/77; after natural collection at 120: 3/107; at 200: 23/227. Retired control weak alive: 19/114 → 4/135 → 7/219. No assertion about exact natural collection timing or claim of either presence or absence of all leaks from samples. Proven owner/counter release is separate; live product memory and UI timing require separate authorized profiling.
