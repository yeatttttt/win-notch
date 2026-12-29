namespace WinNotch.Windowing;

// One actual input owner per capsule HWND. No global keyboard hooks, thread
// attachment or forced focus; a foreground transfer may legitimately fail.
internal readonly record struct KeyboardWindowIdentity(nint Handle,uint Process,uint Thread);
internal interface IKeyboardActivationHost
{
    nint Handle{get;}
    nint Foreground{get;}
    bool SetActivatable(bool enabled);
    bool Activate(nint target);
    KeyboardWindowIdentity? Identify(nint target);
}
internal sealed class KeyboardInputLease(IKeyboardActivationHost host)
{
    KeyboardWindowIdentity? previous;
    internal object? Owner{get;private set;}
    internal long Revision{get;private set;}
    internal bool Owns(object owner,long? revision=null)=>ReferenceEquals(Owner,owner)&&
        (!revision.HasValue||Revision==revision)&&host.Handle!=0&&host.Foreground==host.Handle;

    internal bool Acquire(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        nint handle=host.Handle,foreground=host.Foreground;
        if(handle==0)return false;
        // Transfer between our own currently focused controls keeps the
        // original foreign foreground. If the user already changed app, a
        // new deliberate click captures that new foreground instead.
        KeyboardWindowIdentity? prior=Owner!=null&&foreground==handle?previous:foreground==handle?null:host.Identify(foreground);
        if(!host.SetActivatable(true)||(foreground!=handle&&!host.Activate(handle))||host.Foreground!=handle)
        {
            Owner=null;previous=null;++Revision;
            host.SetActivatable(false);
            return false;
        }
        Owner=owner;previous=prior;++Revision;
        return true;
    }

    // A close notification from a retired popup/editor cannot release the
    // replacement owner. Restore ONLY while this HWND still owns foreground.
    internal bool Release(object? owner=null,bool restorePrevious=false)
    {
        if(Owner==null||(owner!=null&&!ReferenceEquals(owner,Owner)))return false;
        var prior=previous;nint handle=host.Handle;
        Owner=null;previous=null;++Revision;
        host.SetActivatable(false);
        if(restorePrevious&&handle!=0&&prior is {} target&&target.Handle!=handle&&host.Foreground==handle&&
            host.Identify(target.Handle)==target&&host.Foreground==handle)
            host.Activate(target.Handle);
        return true;
    }
}
