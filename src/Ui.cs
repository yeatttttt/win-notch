namespace WinNotch;

internal static class Ui
{
    internal static bool English { get; private set; }
    internal static string Pick(string russian, string english) => English ? english : russian;

    internal static void Apply(ResourceDictionary resources, bool english)
    {
        English = english;
        resources["Ui.Appearance"] = Pick("Оформление", "Appearance");
        resources["Ui.CompactTabs"] = Pick("Боковые вкладки вместо широкой панели", "Sidebar instead of wide dashboard");
        resources["Ui.AttachToEdge"] = Pick("Капсула вплотную к краю экрана", "Attach to the screen edge");
        resources["Ui.AccentColor"] = Pick("Акцент", "Accent color");
        resources["Ui.GameOverlay"] = Pick("Игровой виджет", "Game overlay");
        resources["Ui.ShowInGames"] = Pick("Автоматически показывать в играх", "Show automatically in games");
        resources["Ui.CpuClock"] = Pick("Частота CPU", "CPU clock");
        resources["Ui.WirelessBattery"] = Pick("Заряд беспроводных устройств", "Wireless battery levels");
        resources["Ui.ToggleInGames"] = Pick("Показать или скрыть остров в игре", "Toggle WinNotch in games");
        resources["Ui.GameShortcut"] = Pick("Горячая клавиша в игре", "Game shortcut");
        resources["Ui.ShortcutHint"] = Pick("Например Alt+= или Ctrl+Shift+F10. Пустое поле отключает комбинацию.", "Try Alt+= or Ctrl+Shift+F10. Leave blank to disable.");
        resources["Ui.Behavior"] = Pick("Поведение", "Behavior");
        resources["Ui.HideFullscreen"] = Pick("Скрывать в полноэкранном режиме", "Hide in full screen");
        resources["Ui.ExpandOnHover"] = Pick("Раскрывать при наведении", "Expand on hover");
        resources["Ui.AudioAlerts"] = Pick("Показывать громкость и смену аудиовыхода", "Show volume and audio device changes");
        resources["Ui.Visualizer"] = Pick("Визуализатор звука", "Audio visualizer");
        resources["Ui.Startup"] = Pick("Запускать при входе в Windows", "Start when I sign in to Windows");
        resources["Ui.Cancel"] = Pick("Отмена", "Cancel");
        resources["Ui.Save"] = Pick("Сохранить", "Save");
        resources["Ui.Vault"] = Pick("Папка Obsidian   ·   Ctrl+V", "Obsidian vault   ·   Ctrl+V");
        resources["Ui.VaultPath"] = Pick("Путь к папке хранилища Obsidian", "Obsidian vault path");
        resources["Ui.StopRecording"] = Pick("Остановить запись", "Stop recording");
        resources["Ui.VideoCapture"] = Pick("Запись", "Record");
        resources["Ui.CaptureHint"] = Pick("Запись экрана или окна · MP4", "Record a screen or window · MP4");
        resources["Ui.Record"] = Pick("Начать запись", "Record");
        resources["Ui.DictationLanguage"] = Pick("Язык диктовки", "Dictation language");
        resources["Ui.Russian"] = Pick("Русский", "Russian");
        resources["Ui.Ukrainian"] = Pick("Українська", "Ukrainian");
        resources["Ui.DownloadHint"] = Pick("Первая запись загрузит TinyASR (39 МБ).", "First recording downloads TinyASR (39 MB).");
        resources["Ui.Transcript"] = Pick("Расшифровка", "Transcript");
        resources["Ui.RetrySave"] = Pick("Повторить сохранение", "Retry save");
        resources["Ui.NothingPlaying"] = Pick("Нет воспроизведения", "Nothing playing");
        resources["Ui.PlayHint"] = Pick("Включите музыку или видео", "Play music or a video");
        resources["Ui.Play"] = Pick("Воспроизвести", "Play");
        resources["Ui.Brightness"] = Pick("Яркость мониторов", "Display brightness");
        resources["Ui.Collapse"] = Pick("Свернуть", "Collapse");
        resources["Ui.Seek"] = Pick("Перемотка", "Seek");
        resources["Ui.Settings"] = Pick("Настройки", "Settings");
        resources["Ui.PreviousTrack"] = Pick("Предыдущий трек", "Previous track");
        resources["Ui.NextTrack"] = Pick("Следующий трек", "Next track");
        resources["Ui.Mute"] = Pick("Выключить или включить звук", "Mute or unmute");
        resources["Ui.SystemVolume"] = Pick("Системная громкость", "System volume");
        resources["Ui.VolumeCaption"] = Pick("Громкость", "Volume");
        resources["Ui.CollapsedCodec"] = Pick("Кодек Bluetooth рядом с плеером", "Bluetooth codec beside player");
        resources["Ui.BrightnessCaption"] = Pick("Яркость", "Brightness");
        resources["Ui.Note"] = Pick("Заметки", "Notes");
        resources["Ui.CleanLink"] = Pick("Без меток", "Clean link");
        resources["Ui.QrCode"] = Pick("QR-код", "QR code");
        resources["Ui.Reset"] = Pick("Сброс", "Reset");
        resources["Ui.Start"] = Pick("Старт", "Start");
        resources["Ui.AddMinute"] = Pick("Добавить минуту", "Add one minute");
        resources["Ui.SubtractMinute"] = Pick("Убавить минуту", "Subtract one minute");
        resources["Ui.Timer"] = Pick("Таймер", "Timer");
        resources["Ui.Screenshot"] = Pick("Снимок", "Screenshot");
        resources["Ui.ReadText"] = Pick("Текст с фото", "Read text");
        resources["Ui.PickColor"] = Pick("Пипетка", "Pick color");
        resources["Ui.Dictate"] = Pick("Диктовка", "Dictate");
        resources["Ui.VoiceHint"] = Pick("Распознать речь и при желании сохранить в Obsidian", "Transcribe speech and optionally save to Obsidian");
        resources["Ui.Battery"] = Pick("Заряд", "Battery");
        resources["Ui.5min"] = Pick("5 мин", "5 min");
        resources["Ui.15min"] = Pick("15 мин", "15 min");
        resources["Ui.25min"] = Pick("25 мин", "25 min");
        resources["Ui.Stopwatch"] = Pick("Секундомер", "Stopwatch");
        resources["Ui.DropFiles"] = Pick("Сбросьте файлы сюда", "Drop files here");
        resources["Ui.FileCopyHint"] = Pick("Копии появятся во вкладке «Файлы»", "Copies will appear in Files");
        resources["Ui.Back"] = Pick("Назад", "Back");
    }
}
