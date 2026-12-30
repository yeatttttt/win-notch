# WinNotch voice worker

Отдельный процесс распознавания речи для Windows x64. Получает через stdin моно PCM16LE с частотой 16 кГц, выдаёт текст в UTF-8 через stdout. Аргументы принимают пути к распакованным моделям ASR и VAD и путь к модели TinyLID либо код языка `ru`, `en` или `uk`. TinyLID выбирает один из трёх языков по началу речи. После загрузки ASR/VAD/LID worker выдаёт READY и только затем принимает PCM. Каждое обновление UTF-8 stdout имеет вид P<TAB>seq<TAB>committed<TAB>open<TAB>tail; F с единственным финальным текстом завершает поток. seq возрастает, open и tail заменяют предыдущую гипотезу, committed фиксируется. Отсутствие F является ошибкой распознавания, а не поводом сохранить предварительный текст.

Для сборки нужны Rust stable и MSVC Build Tools для Windows x64. Из корня WinNotch можно запустить `cargo build --manifest-path voice-worker/Cargo.toml --release --locked --target x86_64-pc-windows-msvc`. Сборка WinNotch выполняет эту операцию и встраивает помощник в приложение. Для сборки с уже настроенным MinGW можно задать MSBuild-свойство `VoiceWorkerTarget=x86_64-pc-windows-gnu`.

Помощник распространяется под GPL-3.0-or-later. Точная версия TinyASR закреплена в Cargo.lock. Исходники зависимости доступны по её коммиту. [TinyASR](https://github.com/dkaraush/tinyasr/tree/39021c5372df3d311c9968583c60331e03ab097b)
