namespace WinNotch.Voice;

// A dictation path editor has authority to change only the exact setting it
// read, never whatever happens to be configured when Start drains. Selection
// is separate from the frozen destination of the captured transcript.
internal sealed class VoiceDestinationSelection
{
    internal enum Review { None, Changed, Conflict, ReadUnavailable, SaveUnavailable, InitialUnavailable }
    internal record Editor(ObsidianNotes.VaultSettingSnapshot? Snapshot,string Text,bool LocalOffered=false);
    internal record Result(Editor Editor,ObsidianNotes.Destination Target,bool CanStart,Review Reason=Review.None);
    readonly Func<ObsidianNotes.VaultSettingSnapshot> read;
    readonly Func<ObsidianNotes.VaultSettingSnapshot,string,ObsidianNotes.VaultSettingSnapshot> save;
    readonly Func<string,ObsidianNotes.Destination> plan;

    internal VoiceDestinationSelection(Func<ObsidianNotes.VaultSettingSnapshot>? read=null,
        Func<ObsidianNotes.VaultSettingSnapshot,string,ObsidianNotes.VaultSettingSnapshot>? save=null,
        Func<string,ObsidianNotes.Destination>? plan=null)
    {
        this.read=read??(()=>ObsidianNotes.ReadVaultSetting());
        this.save=save??ObsidianNotes.SaveVaultIfUnchanged;
        this.plan=plan??ObsidianNotes.Plan;
    }

    Result FromSetting(ObsidianNotes.VaultSettingSnapshot snapshot,Review review=Review.None)=>
        new(new(snapshot,snapshot.Value),plan(snapshot.Value),review==Review.None,review);

    internal Result Load()
    {
        try{return FromSetting(read());}
        catch(Exception ex) when(ObsidianNotes.IsStorageFailure(ex))
        {return new(new(null,""),default,false,Review.InitialUnavailable);}
    }

    static Result OfferNotes(Review review)=>new(new(null,"",true),default,false,review);

    internal Result Prepare(Editor editor,string input)
    {
        bool edited=!string.Equals(editor.Text,input,StringComparison.Ordinal);
        if(editor.LocalOffered&&!edited)
        {
            // The immediately preceding visible prompt explicitly offered a
            // local-only recording. Never clear or reread the global setting
            // to enact that choice. It is one recording, not a new default.
            return new(new(null,""),default,true);
        }
        var expected=editor.Snapshot;
        if(expected==null||!edited)
        {
            try
            {
                var current=read();
                // A failed initial read gives no write authority. A newer
                // authoritative route must be shown before a second Start.
                return FromSetting(current,expected!=null&&expected.Same(current)?Review.None:Review.Changed);
            }
            catch(Exception ex) when(ObsidianNotes.IsStorageFailure(ex)){return OfferNotes(Review.ReadUnavailable);}
        }
        try
        {
            var saved=save(expected,input.Trim().Trim('"'));
            return FromSetting(saved);
        }
        catch(ObsidianNotes.VaultSettingConflictException)
        {
            try{return FromSetting(read(),Review.Conflict);}
            catch(Exception ex) when(ObsidianNotes.IsStorageFailure(ex)){return OfferNotes(Review.ReadUnavailable);}
        }
        catch(Exception ex) when(ObsidianNotes.IsStorageFailure(ex)){return OfferNotes(Review.SaveUnavailable);}
    }
}
