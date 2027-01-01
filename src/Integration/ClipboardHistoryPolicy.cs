using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using WinNotch.Widgets;

namespace WinNotch.Integration;

// Microsoft Win32 Clipboard Formats: history and cloud sync are independent.
// A registered exclusion is authoritative before any payload is requested.
internal enum ClipboardFlag { Absent, Zero, One, Invalid }
internal readonly record struct ClipboardCaptureAdmission(bool AllowLocal, bool BlockCloud);
internal static class ClipboardHistoryPolicy
{
    internal const string ExcludeFormat="ExcludeClipboardContentFromMonitorProcessing";
    internal const string IgnoreFormat="Clipboard Viewer Ignore";
    internal const string HistoryFormat="CanIncludeInClipboardHistory";
    internal const string CloudFormat="CanUploadToCloudClipboard";

    internal static ClipboardFlag Flag(bool available,int? dword)=>!available?ClipboardFlag.Absent:
        dword switch {0=>ClipboardFlag.Zero,1=>ClipboardFlag.One,_=>ClipboardFlag.Invalid};

    internal static ClipboardCaptureAdmission Assess(bool formatsRegistered,bool excluded,
        Func<ClipboardFlag> readHistory,Func<ClipboardFlag> readCloud)
    {
        if(!formatsRegistered||excluded)return new(false,true);
        if(readHistory() is not (ClipboardFlag.Absent or ClipboardFlag.One))return new(false,true);
        return new(true,readCloud() is not (ClipboardFlag.Absent or ClipboardFlag.One));
    }
}

// Record 'with' copies keep the same sticky policy object. Older row/menu
// closures cannot accidentally clear a restriction introduced by a recopy.
internal sealed class ClipboardCloudRestriction
{
    int blocked;
    internal bool Blocked=>Volatile.Read(ref blocked)!=0;
    internal void Block()=>Interlocked.Exchange(ref blocked,1);
}

internal static class ClipboardHistoryPublication
{
    internal static void Copy(ClipBoardPage.Snippet clip,Action<DataObject> writer)
    {
        var data=new DataObject();
        if(clip.Image!=null)data.SetImage(clip.Image);
        else data.SetText(clip.Text);
        bool restricted=clip.CloudRestricted;
        if(restricted)
        {
            // A raw little-endian DWORD (zero), not an object serialized
            // as an int or byte[]. Publish once with the complete payload.
            data.SetData(ClipboardHistoryPolicy.CloudFormat,new MemoryStream(new byte[4],0,4,writable:false,publiclyVisible:true),false);
        }
        Publish(data,restricted,writer);
    }

    // Also used by detached tests with an injected writer. No ordinary
    // Clipboard.SetText/SetImage fallback if constructing or inspecting
    // the required privacy marker fails.
    internal static void Publish(DataObject data,bool restricted,Action<DataObject> writer)
    {
        if(restricted&&!HasNoCloudDword(data))throw new InvalidOperationException("Clipboard cloud restriction unavailable.");
        writer(data);
    }

    // Inspect the actual WPF OLE payload in memory. GetData is on our
    // private data object; it does not read or write the Windows clipboard.
    internal static bool HasNoCloudDword(DataObject data)=>HasZeroDword(data,ClipboardHistoryPolicy.CloudFormat);
    internal static bool HasNoHistoryDword(DataObject data)=>HasZeroDword(data,ClipboardHistoryPolicy.HistoryFormat);
    internal static void CopyTemplate(string filled,Action<DataObject> writer)
    {
        var data=new DataObject();data.SetText(filled);
        foreach(string format in new[]{ClipboardHistoryPolicy.CloudFormat,ClipboardHistoryPolicy.HistoryFormat})
            data.SetData(format,new MemoryStream(new byte[4],0,4,writable:false,publiclyVisible:true),false);
        if(!HasNoCloudDword(data)||!HasNoHistoryDword(data))throw new InvalidOperationException("Clipboard privacy restrictions unavailable.");
        writer(data); // No unmarked fallback, no automatic history entry.
    }
    static bool HasZeroDword(DataObject data,string name)
    {
        if(!data.GetDataPresent(name,false)||data.GetData(name,false) is not MemoryStream {Length:4})return false;
        int id=DataFormats.GetDataFormat(name).Id;
        if(id<=0||id>ushort.MaxValue||data is not System.Runtime.InteropServices.ComTypes.IDataObject ole)return false;
        var format=new FORMATETC
        {
            cfFormat=unchecked((short)id),dwAspect=DVASPECT.DVASPECT_CONTENT,
            lindex=-1,ptd=0,tymed=TYMED.TYMED_HGLOBAL
        };
        if(ole.QueryGetData(ref format)!=0)return false;
        ole.GetData(ref format,out STGMEDIUM medium);
        try
        {
            if(medium.tymed!=TYMED.TYMED_HGLOBAL||medium.unionmember==0||GlobalSize(medium.unionmember)<4)return false;
            var ptr=GlobalLock(medium.unionmember);
            if(ptr==0)return false;
            try{return Marshal.ReadInt32(ptr)==0;}
            finally{GlobalUnlock(medium.unionmember);}
        }
        finally{ReleaseStgMedium(ref medium);}
    }

    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint handle);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint handle);
    [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM medium);
}
