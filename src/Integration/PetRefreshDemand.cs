using System.Collections.Generic;

namespace WinNotch.Integration;

// Dispatcher-owned demand tracker. Merely discovering Codex or creating a
// hidden widget is not demand; the first actual visible consumer refreshes
// immediately, then checks at the existing 30-second cadence.
internal sealed class PetRefreshDemand(Action refresh,Func<long>? clock=null)
{
    readonly HashSet<object> visible=new(ReferenceEqualityComparer.Instance);
    readonly Func<long> now=clock??(()=>Environment.TickCount64);
    bool enabled;
    long? next;

    internal void SetEnabled(bool value)
    {
        if(enabled==value)return;
        enabled=value;
        Check();
    }

    internal void SetVisible(object view,bool show)
    {
        bool changed=show?visible.Add(view):visible.Remove(view);
        if(changed)Check();
    }

    internal void Check()
    {
        if(!enabled||visible.Count==0){next=null;return;}
        long time=now();
        if(next is long due&&time<due)return;
        next=time+30000;
        refresh();
    }
}
