using System.Collections.Generic;
using System.Linq;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace WinNotch.Integration;

internal sealed class NotificationInbox : IDisposable
{
    internal sealed record Entry(string Source, string Title, string Body, DateTimeOffset Time);
    readonly Dispatcher dispatcher;
    readonly List<Entry> local = [];
    readonly HashSet<CodexRecoveryWatch.Notice> codexRecoveries=[];
    readonly Queue<CodexRecoveryWatch.Notice> codexRecoveryOrder=new();
    readonly Dictionary<(uint Id, DateTimeOffset Created), Entry> system = [];
    UserNotificationListener? listener;
    bool refreshPending, refreshing, disposed;

    internal NotificationInbox() => dispatcher = Dispatcher.CurrentDispatcher;
    internal event Action? Changed;
    internal bool Supported { get; private set; } = true;
    internal bool Connected => listener != null;
    internal string Status => status();
    Func<string> status = () => Ui.Pick("Подключите уведомления Windows или используйте ленту WinNotch.", "Connect Windows notifications or use the WinNotch feed.");
    internal IEnumerable<Entry> Entries => local.Concat(system.Values).OrderByDescending(e => e.Time).Take(100);

    internal void Add(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        if (local.FirstOrDefault() is { } last && last.Title == title && DateTimeOffset.Now - last.Time < TimeSpan.FromSeconds(2)) return;
        local.Insert(0, new Entry("WinNotch", title, "", DateTimeOffset.Now));
        if (local.Count > 50) local.RemoveAt(local.Count - 1);
        Changed?.Invoke();
    }

    // Only the already-admitted one-shot watch event reaches this path.
    // Distinct real transitions may share title/time; do not dedup by wording.
    // The opaque in-memory event identity contains no account or credential data.
    internal bool AddConfirmedCodexRecovery(CodexRecoveryWatch.Notice notice,string title)
    {
        if(disposed||string.IsNullOrWhiteSpace(title)||!codexRecoveries.Add(notice))return false;
        codexRecoveryOrder.Enqueue(notice);
        if(codexRecoveryOrder.Count>50)codexRecoveries.Remove(codexRecoveryOrder.Dequeue());
        local.Insert(0,new Entry("WinNotch",title,"",notice.Observed));
        if(local.Count>50)local.RemoveAt(local.Count-1);
        Changed?.Invoke();return true;
    }

    internal async Task Start(bool request)
    {
        if (disposed || Connected) return;
        try
        {
            var source = UserNotificationListener.Current;
            var access = request ? await source.RequestAccessAsync() : source.GetAccessStatus();
            if (disposed) return;
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                if (request) status = () => Ui.Pick("Windows не предоставила доступ к уведомлениям.", "Windows denied notification access.");
                return;
            }
            source.NotificationChanged += NotificationChanged;
            listener = source;
            status = () => Ui.Pick("Уведомления Windows подключены.", "Windows notifications connected.");
            await Refresh();
        }
        catch (Exception ex)
        {
            Trace.TraceWarning(ex.Message);
            Supported = false;
            status = () => Ui.Pick("Только события WinNotch. Windows не предоставила доступ этой сборке. Для системной ленты требуется пакет с разрешением User Notification Listener.", "WinNotch alerts only. This installation cannot access app notifications.");
        }
        finally { Changed?.Invoke(); }
    }

    void NotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args) =>
        dispatcher.BeginInvoke(new Action(async () => await Refresh()));

    async Task Refresh()
    {
        if (listener is not { } source || disposed) return;
        if (refreshing) { refreshPending = true; return; }
        refreshing = true;
        try
        {
            do
            {
                refreshPending = false;
                var entries = await source.GetNotificationsAsync(NotificationKinds.Toast);
                if (disposed) return;
                system.Clear();
                foreach (var item in entries.OrderByDescending(item => item.CreationTime).Take(100))
                {
                    var text = item.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements()
                        .Select(element => element.Text).ToArray() ?? [];
                    if (text.Length == 0) continue;
                    system[(item.Id, item.CreationTime)] = new Entry(item.AppInfo.DisplayInfo.DisplayName,
                        text[0], string.Join("\n", text.Skip(1)), item.CreationTime);
                }
                Changed?.Invoke();
            } while (refreshPending && !disposed);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning(ex.Message);
            status = () => Ui.Pick("Не удалось прочитать уведомления Windows.", "Could not read Windows notifications.");
            source.NotificationChanged -= NotificationChanged;
            system.Clear();
            listener = null;
            Changed?.Invoke();
        }
        finally { refreshing = false; }
    }

    public void Dispose()
    {
        disposed = true;
        codexRecoveries.Clear();codexRecoveryOrder.Clear();
        if (listener is { } source) source.NotificationChanged -= NotificationChanged;
        listener = null;
    }
}
