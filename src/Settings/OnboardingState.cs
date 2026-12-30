using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinNotch.Settings;

// First-run admission and progress. The production host supplies the exact
// preferences path and reserves before ordinary startup. Progress has its
// own atomic marker, never overwriting or migrating settings.json.
internal sealed class OnboardingStateStore
{
    internal enum FileState { Absent, Readable, Corrupt, Unreadable }
    internal enum Outcome { Pending, Completed, Skipped }
    internal enum Step { Capsule, Personalize, Overlay }
    internal enum ManualEntry { Start, Resume, Replay, Unavailable }
    internal enum SessionKind { FirstRun, ManualStart, Resume, Replay }
    internal enum Action { Next, Back, Done, Skip, Close }
    internal enum Status { Started, Changed, Completed, Skipped, Closed, NotEligible, AlreadyOpen, InvalidAction, StaleSession, Conflict, PersistenceUnavailable }
    internal sealed record Durable(Outcome Outcome,Step? CurrentStep,string Revision);
    internal sealed record Inspection(FileState Settings,FileState Marker,Durable? Progress,bool CanAutoOffer,ManualEntry ManualEntry);
    // Session and sequence are in-process only; revision binds each action to
    // the exact last durable marker. Closing never changes a terminal choice.
    internal sealed record Session(Guid Id,long Sequence,SessionKind Kind,Step CurrentStep,Durable Progress);
    internal sealed record Result(Status Status,Session? Session=null,Durable? Progress=null);
    sealed record DiskMarker(
        [property:JsonRequired] int Version,
        [property:JsonRequired] Guid Revision,
        [property:JsonRequired] Outcome Outcome,
        [property:JsonRequired] Step? CurrentStep);
    sealed record FileRead(FileState State,byte[]? Bytes=null);
    sealed record MarkerRead(FileState State,Durable? Progress=null);
    sealed class StateConflict():IOException("Tutorial progress changed; reopen before retrying.");
    const int Schema=1, MaxMarkerBytes=4096, MaxSettingsBytes=2*1024*1024;
    static readonly JsonSerializerOptions markerJson=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,
        MaxDepth=8,
        Converters={new JsonStringEnumConverter(JsonNamingPolicy.CamelCase,allowIntegerValues:false)}
    };
    // The running app already uses a process mutex. This serializes candidate
    // disk operations and one automatic attempt per explicit path per process.
    // Future integration owns a single store instance per application session.
    static readonly object gate=new();
    static Task tail=Task.CompletedTask;
    static readonly HashSet<string> autoAttempts=new(StringComparer.OrdinalIgnoreCase);
    readonly string settingsFile,markerFile;
    Session? active;
    internal string MarkerFile=>markerFile;

    internal OnboardingStateStore(string settingsFile)
    {
        if(!Path.IsPathFullyQualified(settingsFile))throw new ArgumentException("Absolute settings path required.");
        this.settingsFile=Path.GetFullPath(settingsFile);
        markerFile=Path.Combine(Path.GetDirectoryName(this.settingsFile)!,"onboarding.json");
        if(string.Equals(this.settingsFile,markerFile,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Tutorial and settings paths must be distinct.");
    }
    static Task<T> Queue<T>(Func<T> work)
    {
        lock(gate)
        {
            var next=tail.ContinueWith(_=>work(),System.Threading.CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
            tail=next;
            return next;
        }
    }
    internal Task<Inspection> InspectAsync()=>Queue(Inspect);
    Inspection Inspect()
    {
        var settings=ProbeSettings(settingsFile);
        var marker=ReadMarker();
        bool automatic=settings==FileState.Absent&&marker.State==FileState.Absent&&!autoAttempts.Contains(markerFile);
        var manual=marker.State switch
        {
            FileState.Absent=>ManualEntry.Start,
            FileState.Readable when marker.Progress?.Outcome==Outcome.Pending=>ManualEntry.Resume,
            FileState.Readable=>ManualEntry.Replay,
            _=>ManualEntry.Unavailable
        };
        return new(settings,marker.State,marker.Progress,automatic,manual);
    }

    internal Task<Result> TryBeginAutomaticAsync()=>Queue(()=>
    {
        if(active!=null)return new Result(Status.AlreadyOpen,active,active.Progress);
        // Even a failed write cannot offer the auto tour again in this process.
        if(!autoAttempts.Add(markerFile))return new Result(Status.NotEligible);
        try
        {
            // Evaluate presence directly, not Preferences.Load's fallback.
            var marker=ReadMarker();
            if(marker.State is FileState.Corrupt or FileState.Unreadable)return new Result(Status.PersistenceUnavailable);
            if(marker.State!=FileState.Absent||ProbeSettings(settingsFile)!=FileState.Absent)return new Result(Status.NotEligible,Progress:marker.Progress);
            // Recheck immediately before the first durable Pending reservation.
            if(ProbeSettings(settingsFile)!=FileState.Absent)return new Result(Status.NotEligible);
            var pending=Write(null,Outcome.Pending,Step.Capsule);
            // If an outside writer created setup meanwhile, never show an auto
            // tour. The durable Pending reservation is harmless and manual only.
            if(ProbeSettings(settingsFile)!=FileState.Absent)return new Result(Status.NotEligible,Progress:pending);
            return Start(SessionKind.FirstRun,Step.Capsule,pending);
        }
        catch(StateConflict){return new Result(Status.Conflict);}
        catch(Exception ex) when(StorageError(ex)){return new Result(Status.PersistenceUnavailable);}
    });
    // Explicit Settings → Help → Tour. Existing users are always eligible for
    // manual start if the marker is writable; unreadable settings are not
    // touched. Corrupt/unreadable progress is never overwritten or repaired.
    internal Task<Result> BeginManualAsync()=>Queue(()=>
    {
        if(active!=null)return new Result(Status.AlreadyOpen,active,active.Progress);
        try
        {
            var marker=ReadMarker();
            if(marker.State==FileState.Absent)return Start(SessionKind.ManualStart,Step.Capsule,Write(null,Outcome.Pending,Step.Capsule));
            if(marker.State!=FileState.Readable||marker.Progress==null)return new Result(Status.PersistenceUnavailable);
            var progress=marker.Progress;
            return progress.Outcome==Outcome.Pending
                ?Start(SessionKind.Resume,progress.CurrentStep!.Value,progress)
                :Start(SessionKind.Replay,Step.Capsule,progress);
        }
        catch(StateConflict){return new Result(Status.Conflict);}
        catch(Exception ex) when(StorageError(ex)){return new Result(Status.PersistenceUnavailable);}
    });
    Result Start(SessionKind kind,Step step,Durable progress)
    {
        active=new(Guid.NewGuid(),0,kind,step,progress);
        return new(Status.Started,active,progress);
    }

    // Pure step rule (no action executes a hotkey, changes Settings, or opens
    // a real feature). The UI can render actual state and explicit buttons.
    internal static Step? Navigate(Step step,Action action)=> (step,action) switch
    {
        (Step.Capsule,Action.Next)=>Step.Personalize,
        (Step.Personalize,Action.Next)=>Step.Overlay,
        (Step.Personalize,Action.Back)=>Step.Capsule,
        (Step.Overlay,Action.Back)=>Step.Personalize,
        _=>null
    };
    internal Task<Result> ApplyAsync(Session expected,Action action)=>Queue(()=>
    {
        if(active==null||active!=expected)return new Result(Status.StaleSession,active,active?.Progress);
        var session=active;
        if(action==Action.Close)
        {
            // Always allow close even when storage became inaccessible. This
            // acknowledges only the last previously known durable marker.
            active=null;return new Result(Status.Closed,Progress:session.Progress);
        }
        if(!Enum.IsDefined(action)||(action==Action.Done&&session.CurrentStep!=Step.Overlay)||
           (action is Action.Next or Action.Back&&Navigate(session.CurrentStep,action)==null))
            return new Result(Status.InvalidAction,session,session.Progress);
        try
        {
            var current=ReadMarker();
            if(current.State is FileState.Corrupt or FileState.Unreadable)return new Result(Status.PersistenceUnavailable,session,session.Progress);
            if(current.State!=FileState.Readable||current.Progress!=session.Progress)return new Result(Status.Conflict,session,session.Progress);
            var progress=session.Progress;
            if(action==Action.Done||action==Action.Skip)
            {
                // Replay cancellation/skip preserves the old terminal marker.
                // Explicit Done after a skipped first tour may complete it.
                Outcome target=action==Action.Done?Outcome.Completed:Outcome.Skipped;
                if(session.Kind!=SessionKind.Replay || action==Action.Done&&progress.Outcome==Outcome.Skipped)
                    progress=Write(progress,target,null);
                active=null;
                return new Result(action==Action.Done?Status.Completed:session.Kind==SessionKind.Replay?Status.Closed:Status.Skipped,Progress:progress);
            }
            var step=Navigate(session.CurrentStep,action)!.Value;
            if(session.Kind!=SessionKind.Replay)progress=Write(progress,Outcome.Pending,step);
            active=session with {Sequence=session.Sequence+1,CurrentStep=step,Progress=progress};
            return new Result(Status.Changed,active,progress);
        }
        catch(StateConflict){return new Result(Status.Conflict,session,session.Progress);}
        catch(Exception ex) when(StorageError(ex)){return new Result(Status.PersistenceUnavailable,session,session.Progress);}
    });

    // Parse the actual app Preferences shape using the same default serializer
    // as Preferences.ReadForMerge, but retain the error classification instead
    // of falling back to defaults. Any existing file (even {} or unknown old
    // fields) is never an auto-tour candidate. No settings/registry writes.
    internal static FileState ProbeSettings(string file)
    {
        if(string.IsNullOrWhiteSpace(file)||!Path.IsPathFullyQualified(file))return FileState.Unreadable;
        var read=ReadBounded(file,MaxSettingsBytes);
        if(read.State!=FileState.Readable)return read.State;
        try
        {
            using var input=new MemoryStream(read.Bytes!);
            using var reader=new StreamReader(input,Encoding.UTF8,detectEncodingFromByteOrderMarks:true);
            return JsonSerializer.Deserialize<Preferences>(reader.ReadToEnd())==null?FileState.Corrupt:FileState.Readable;
        }
        catch(Exception ex) when(ex is JsonException or NotSupportedException or ArgumentException){return FileState.Corrupt;}
    }
    MarkerRead ReadMarker()
    {
        var read=ReadBounded(markerFile,MaxMarkerBytes);
        if(read.State!=FileState.Readable)return new(read.State);
        try
        {
            var value=JsonSerializer.Deserialize<DiskMarker>(read.Bytes!,markerJson);
            if(value==null||value.Version!=Schema||value.Revision==Guid.Empty||!Enum.IsDefined(value.Outcome)||
               (value.Outcome==Outcome.Pending ? value.CurrentStep==null||!Enum.IsDefined(value.CurrentStep.Value) : value.CurrentStep!=null))
                return new(FileState.Corrupt);
            return new(FileState.Readable,new(value.Outcome,value.CurrentStep,Hash(read.Bytes!)));
        }
        catch(Exception ex) when(ex is JsonException or NotSupportedException or ArgumentException){return new(FileState.Corrupt);}
    }
    Durable Write(Durable? expected,Outcome outcome,Step? step)
    {
        // Compare exact bytes, not just a revision declared by the writer; the
        // random revision prevents ABA when the user Goes Back to a step.
        var current=ReadMarker();
        if(expected==null?current.State!=FileState.Absent:current.State!=FileState.Readable||current.Progress!=expected)
            throw new StateConflict();
        if((outcome==Outcome.Pending)!=(step!=null)||!Enum.IsDefined(outcome)||step is Step actual&&!Enum.IsDefined(actual))
            throw new InvalidDataException("Invalid tutorial state transition.");
        string encoded=JsonSerializer.Serialize(new DiskMarker(Schema,Guid.NewGuid(),outcome,step),markerJson);
        if(!SafePath(markerFile))throw new IOException("Tutorial path unavailable.");
        Directory.CreateDirectory(Path.GetDirectoryName(markerFile)!);
        if(!SafePath(markerFile))throw new IOException("Tutorial path unavailable.");
        // Reuse the repository's generic owned-temp same-directory atomic text
        // helper; no Notes storage paths, queue, app preferences or registry.
        Voice.LocalNoteStore.AtomicText(markerFile,encoded,overwrite:expected!=null);
        return new(outcome,step,Hash(Encoding.UTF8.GetBytes(encoded)));
    }
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static bool StorageError(Exception ex)=>ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException or InvalidDataException;
    static FileRead ReadBounded(string path,int bound)
    {
        if(!SafePath(path))return new(FileState.Unreadable);
        try
        {
            using var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(source.Length>bound)return new(FileState.Corrupt);
            var bytes=new byte[(int)source.Length];source.ReadExactly(bytes);
            if(source.ReadByte()!=-1)return new(FileState.Unreadable);
            return new(FileState.Readable,bytes);
        }
        catch(FileNotFoundException){return new(ConfirmedAbsent(path)?FileState.Absent:FileState.Unreadable);}
        catch(DirectoryNotFoundException){return new(ConfirmedAbsent(path)?FileState.Absent:FileState.Unreadable);}
        catch(Exception ex) when(StorageError(ex)){return new(FileState.Unreadable);}
    }
    // Fail closed on existing redirected entries/ancestors. This also keeps
    // a dangling or substituted marker from becoming a fresh profile. Only
    // the app's normal local directory can receive an automatic marker.
    static bool SafePath(string path)
    {
        try
        {
            for(string? current=path;current!=null;current=Path.GetDirectoryName(current))
            {
                try
                {
                    var attrs=File.GetAttributes(current);
                    if(attrs.HasFlag(FileAttributes.ReparsePoint)||
                        (current==path?attrs.HasFlag(FileAttributes.Directory):!attrs.HasFlag(FileAttributes.Directory)))return false;
                }
                catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
            }
            return true;
        }
        catch(Exception ex) when(StorageError(ex)){return false;}
    }
    // NotFound on an invalid/missing drive, dangling entry, or a path whose
    // parent is actually a file is not proof of a first-run profile. Look for
    // the nearest existing accessible directory; never create it on probe.
    static bool ConfirmedAbsent(string path)
    {
        try
        {
            try{_ = File.GetAttributes(path);return false;}
            catch(FileNotFoundException){} catch(DirectoryNotFoundException){}
            for(string? parent=Path.GetDirectoryName(path);parent!=null;parent=Path.GetDirectoryName(parent))
            {
                try
                {
                    var attrs=File.GetAttributes(parent);
                    return attrs.HasFlag(FileAttributes.Directory)&&!attrs.HasFlag(FileAttributes.ReparsePoint);
                }
                catch(FileNotFoundException){} catch(DirectoryNotFoundException){}
            }
            return false;
        }
        catch(Exception ex) when(StorageError(ex)){return false;}
    }
}
