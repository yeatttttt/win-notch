namespace WinNotch.Voice;

// One in-memory session for the single WinNotch process. The transcript is
// never logged or written to an unrequested recovery location. A failed
// storage commit remains retryable until saved or deliberately discarded.
internal sealed class DictationSession
{
    internal enum Phase { Idle, Recording, Saving, Failed, Retrying }
    internal record Snapshot(Phase State, Guid Id, VoiceNote.FinishedNote? Draft, ObsidianNotes.SavedNote? LastSaved = null);
    readonly object gate = new();
    Snapshot state = new(Phase.Idle,Guid.Empty,null);

    internal event Action? Changed;
    internal Snapshot Current { get { lock (gate) return state; } }

    internal Guid? Begin()
    {
        Guid id;
        lock (gate)
        {
            if (state.State != Phase.Idle) return null;
            id = Guid.NewGuid();
            state = new(Phase.Recording,id,null);
        }
        Changed?.Invoke();
        return id;
    }

    internal void Cancel(Guid id)
    {
        lock (gate)
        {
            if (id!=state.Id || state.State!=Phase.Recording) return;
            state = new(Phase.Idle,Guid.Empty,null);
        }
        Changed?.Invoke();
    }

    internal Task<VoiceNote.FinishedNote>? Finish(Guid id, Task<string> transcript,
        ObsidianNotes.Destination target, string? local = null, string? legacy = null)
    {
        lock (gate)
        {
            if (id!=state.Id || state.State!=Phase.Recording) return null;
            state = new(Phase.Saving,id,null);
        }
        Changed?.Invoke();
        return Persist(id,transcript,target,local,legacy);
    }

    internal Task<VoiceNote.FinishedNote>? Retry(Guid id, ObsidianNotes.Destination target,
        string? local = null, string? legacy = null)
    {
        string text;
        lock (gate)
        {
            if (id!=state.Id || state.State!=Phase.Failed || state.Draft is not { } pending) return null;
            text = pending.Text;
            state = state with { State=Phase.Retrying };
        }
        Changed?.Invoke();
        return Persist(id,Task.FromResult(text),target,local,legacy);
    }

    internal bool Discard(Guid id, bool confirmed)
    {
        if (!confirmed) return false;
        lock (gate)
        {
            if (id!=state.Id || state.State!=Phase.Failed) return false;
            state = new(Phase.Idle,Guid.Empty,null);
        }
        Changed?.Invoke();
        return true;
    }

    // State is updated inside the FIFO job before its completion: a new Notes
    // or Dictation page and shutdown Flush cannot race the UI continuation.
    Task<VoiceNote.FinishedNote> Persist(Guid id, Task<string> transcript,
        ObsidianNotes.Destination target, string? local, string? legacy) =>
        LocalNoteStore.QueueAsync(async () =>
        {
            VoiceNote.FinishedNote result;
            try { result = await VoiceNote.SaveResult(transcript,target,local,legacy); }
            catch
            {
                lock (gate) state = new(Phase.Idle,Guid.Empty,null);
                Changed?.Invoke();
                throw;
            }
            lock (gate)
                state = !string.IsNullOrWhiteSpace(result.Text) && result.Saved == null
                    ? new(Phase.Failed,id,result) : new(Phase.Idle,Guid.Empty,null,result.Saved);
            Changed?.Invoke();
            return result;
        });
}
