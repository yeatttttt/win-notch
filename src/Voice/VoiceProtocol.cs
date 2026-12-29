using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace WinNotch.Voice;

internal sealed record VoiceSnapshot(long Sequence, bool Final, string Committed, string Open, string Tail)
{
    internal string Text => string.Join(" ",new[] { Committed,Open,Tail }.Where(t=>t.Length!=0));
}

// One protocol parser per process; EOF without an explicit final is a failure,
// never a successful save of the last provisional hypothesis.
internal sealed class VoiceProtocol
{
    internal bool Ready { get; private set; }
    internal VoiceSnapshot? Last { get; private set; }

    internal VoiceSnapshot? Accept(string line)
    {
        if (!Ready && line=="READY") { Ready=true; return null; }
        var p=line.Split('\t');
        if(!Ready || Last?.Final==true || p.Length!=5 || p[0] is not ("P" or "F") ||
            !long.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out long sequence) ||
            sequence!=(Last?.Sequence??0)+1 || p[0]=="F" && (p[3].Length!=0 || p[4].Length!=0))
            throw new InvalidDataException("Invalid dictation worker response.");
        return Last=new VoiceSnapshot(sequence,p[0]=="F",p[2],p[3],p[4]);
    }

    internal string Finish() => Last is { Final:true } final
        ? final.Text : throw new InvalidDataException("Dictation worker did not finish recognition.");
}

// At most one queued UI callback, replacing the pending hypothesis. The final
// result flows separately through the single save transaction, never this queue.
internal sealed class VoicePreview(Action<Action> schedule, Action<VoiceSnapshot> display) : IProgress<VoiceSnapshot>
{
    readonly object gate=new();
    VoiceSnapshot? pending;
    bool scheduled,closed;
    long sequence;

    public void Report(VoiceSnapshot value)
    {
        if(value.Final) return;
        lock(gate)
        {
            if(closed || value.Sequence<=sequence) return;
            sequence=value.Sequence;
            pending=value;
            if(scheduled) return;
            scheduled=true;
        }
        try {schedule(Drain);}
        catch(InvalidOperationException) {Close();}
    }

    void Drain()
    {
        lock(gate)
        {
            scheduled=false;
            if(closed || pending is not { } latest) return;
            pending=null;
            display(latest);
        }
    }

    internal void Close() { lock(gate) {closed=true; pending=null;} }
}
