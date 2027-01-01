using System.Linq;
using System.Windows.Controls;
using WinNotch.Integration;
using WinNotch.Integration.Connect;
using WinNotch.Widgets;
using static WinNotch.Integration.FileDropRouting;

namespace WinNotch;

public partial class Capsule
{
    readonly ParallelFileDropZones fileDropZones=new();
    // Null on every normal app launch. Only the detached generated-file
    // candidate injects this owner; no environment variable or public trigger.
    internal LocalConnectCacheOwner? LocalPhoneCacheCandidate {get;set;}
    bool fileDropShapeTransition;
    long fileDropGeneration;
    double fileDropPageOpacity=1;
    internal bool FileDropActive=>dragging;
    internal Zone FileDropHover=>fileDropZones.Hovered;
    internal string FileDropZoneLabel(Zone zone)=>fileDropZones.ZoneLabel(zone);
    internal bool FileDropZoneAccepted(Zone zone)=>fileDropZones.ZoneAccepted(zone);
    internal string FileDropFeedback=>fileDropZones.FeedbackText.Text;
    internal Rect? FileDropZoneBounds(Zone zone)=>fileDropZones.Bounds(zone,Body);
    internal sealed record FileDropCommit(Decision Decision,Task<FileShelf.CopyReport?>? Completion,long Generation=-1);
    internal bool FileDropReceiptCurrent(long generation)=>generation==fileDropGeneration&&!dragging&&Expanded&&!PageOpen&&
        (compactMode?compactTab==CompactTab.Files&&filesSelected:filesSelected);
    void InvalidateFileDropReceipt()=>fileDropGeneration++;

    void InitializeFileDropZones()=>DropZone.Child=fileDropZones;
    bool FileDropExcluded=>PageScroll.Content is ImageReader or ParallelImageReader or PickerPreview or ParallelConnectSendPage||
        shelf?.Exporting==true||ProtectedPageBlocksImplicitClose||CurrentWidget is AgendaPage{IsDialogOpen:true}||
        transfer?.Clipboard.ClearDialogOpen==true;
    State FileDropState(bool fileFormat,bool copyAllowed)=>new(fileFormat,copyAllowed,
        FileDropExcluded||gameActive||sliding||DockDragging||DockAnimating,shelf?.DialogOpen==true,
        sectionFirst&&!ClipboardSessionLocked&&LocalPhoneCacheCandidate?.CanOffer==true?PhoneAvailability.PrepareLocal:PhoneAvailability.Unavailable);
    (double Width,double Height) FileDropDimensions()
    {
        var dpi=VisualTreeHelper.GetDpi(this);
        double available=dockScreen is {} display?display.WorkArea.Width/dpi.DpiScaleX-28:952;
        double w=Math.Max(160,Math.Min(available,compactMode?520:620));
        // Width and height are independent of the currently open page.
        // Narrow portrait has room for wrapped labels rather than clipping.
        double zoneHeight=w<390?186:160;
        DropZone.Width=Math.Max(120,w-24);DropZone.Height=zoneHeight;
        DropZone.Margin=new Thickness(0,StyleGap+12,0,0);
        return (w,zoneHeight+32);
    }
    void DragFiles(object sender,DragEventArgs e)
    {
        if(FileDropExcluded){if(dragging)EndFileDrag(false);return;} // preserve OCR/editor/drag-out routes
        if(!TryFileDropFormat(()=>e.Data.GetDataPresent(DataFormats.FileDrop,false),out bool format))
        {e.Effects=DragDropEffects.None;e.Handled=true;return;}
        bool copy=(e.AllowedEffects&DragDropEffects.Copy)!=0;
        if(!format)return;
        var decision=PreviewFileDrop(format,copy,e.GetPosition(Body));
        e.Effects=decision.Accepted?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
    }
    // OLE format negotiation can pump the Dispatcher before payload access.
    // A retired event must not open/close/rewrite the replacement gesture.
    internal bool TryFileDropFormat(Func<bool> query,out bool format)
    {
        long entered=fileDropGeneration;format=false;
        try{format=query();}
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(fileDropGeneration==entered&&dragging)EndFileDrag(false);
            return false;
        }
        if(fileDropGeneration!=entered)return false;
        // If this exact active gesture stops advertising FileDrop, letting
        // PreviewDragOver return early would leave its old hover/mask active.
        // Retire only this generation; an unrelated non-file event with no
        // active drag still falls through to its ordinary routed handler.
        if(!format&&dragging){EndFileDrag(false);return false;}
        return true;
    }
    internal void ShowDropTarget()=>BeginFileDrop(true,true);
    bool BeginFileDrop(bool fileFormat,bool copyAllowed)
    {
        var current=FileDropState(fileFormat,copyAllowed);
        if(!current.HasFileFormat||!current.CopyAllowed||current.Blocked)return false;
        dragLeave.Stop();
        if(dragging)return true;
        EndFirstAppearance();
        InvalidateFileDropReceipt();
        openedForDrop=!Expanded;
        fileDropPageOpacity=Page.Opacity;
        // Accepted drag hides the Mixer without unloading its retained child.
        // Revoke pending microphone writes before that route is hidden.
        if(CurrentWidget is SoundAndDisplay sound)sound.RetireMicrophone();
        dragging=true;fileDropShapeTransition=true;
        dwell.Stop();leave.Stop();toast.Stop();
        Expanded=true;DropZone.Visibility=Visibility.Visible;Page.Opacity=0;
        fileDropZones.Present(current,Zone.None);
        UpdateShape();
        return true;
    }
    Zone HitFileDrop(Point point)
    {
        // The current animated mask is part of admission; a future tile that
        // is not yet visible cannot receive the drop. Never use nearest zone.
        if(!dragging||DropZone.Visibility!=Visibility.Visible||DropZone.Opacity<.6||Body.Clip==null||
            !Body.Clip.FillContains(point))return Zone.None;
        return fileDropZones.Hit(point,Body);
    }
    // Same flow used by native PreviewDragOver and the detached real-capsule
    // fixture. No GetData or path reading takes place here, only format state.
    internal Decision PreviewFileDrop(bool fileFormat,bool copyAllowed,Point point)
    {
        if(!BeginFileDrop(fileFormat,copyAllowed))
        {
            if(dragging)EndFileDrag(false);
            return default;
        }
        var state=FileDropState(fileFormat,copyAllowed);
        var hit=HitFileDrop(point);
        fileDropZones.Present(state,hit);
        return Evaluate(state,hit);
    }
    void DragFilesLeave(object sender,DragEventArgs e)=>QueueFileDragLeave();
    internal void QueueFileDragLeave(){if(dragging)dragLeave.Start();}
    internal void CancelFileDragGesture()=>EndFileDrag(false);

    async void DropFiles(object sender,DragEventArgs e)
    {
        if(!dragging)return;
        if(!TryFileDropFormat(()=>e.Data.GetDataPresent(DataFormats.FileDrop,false),out bool format))
        {e.Effects=DragDropEffects.None;e.Handled=true;return;}
        bool copy=(e.AllowedEffects&DragDropEffects.Copy)!=0;
        var result=CommitFileDrop(format,copy,e.GetPosition(Body),()=>e.Data.GetData(DataFormats.FileDrop,false) as string[]);
        e.Effects=result.Decision.Accepted?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
        if(result.Completion!=null)await result.Completion;
    }
    // A real drop recomputes policy and actual hit before asking the data
    // object for paths, and again after that synchronous OLE call may pump.
    internal FileDropCommit CommitFileDrop(bool fileFormat,bool copyAllowed,Point point,Func<string[]?> readPaths)
    {
        if(!dragging)return new(default,null);
        long entered=fileDropGeneration;
        var initial=Evaluate(FileDropState(fileFormat,copyAllowed),HitFileDrop(point));
        var candidate=LocalPhoneCacheCandidate;
        if(!initial.Accepted||initial.RequiresPhoneConsent&&candidate?.CanOffer!=true)
        {EndFileDrag(false);return new(default,null);}
        string[]? paths;
        try{paths=readPaths();}catch(Exception e) when(e is not OutOfMemoryException){if(fileDropGeneration==entered)EndFileDrag(false);return new(default,null);}
        if(!dragging||fileDropGeneration!=entered)return new(default,null); // a retired OLE callback never cancels a new drag
        var decision=Commit(FileDropState(fileFormat,copyAllowed),HitFileDrop(point),paths?.Length??0);
        if(!decision.Accepted||paths==null||decision.RequiresPhoneConsent&&
            (!ReferenceEquals(candidate,LocalPhoneCacheCandidate)||candidate?.CanOffer!=true))
        {EndFileDrag(false);return new(default,null);}
        // Consent is for copying explicit selected files, not a network request.
        // Freeze the selected path list before entering any further UI route.
        if(decision.RequiresPhoneConsent)
        {
            var frozen=OwnedCacheRootLease.FreezeSelectedPaths(paths);
            if(candidate==null||frozen==null||!candidate.Offer(frozen,entered,decision.SaveShelf))
            {
                if(!decision.SaveShelf){EndFileDrag(false);return new(default,null);}
                decision=new(Route.ShelfOnly,Feedback.ShelfPhoneUnavailable);
            }
            else
            {
                var offered=candidate.Local;
                if(!dragging||fileDropGeneration!=entered||!ReferenceEquals(candidate,LocalPhoneCacheCandidate))
                {candidate.CancelReview(offered);return new(default,null);}
                var nonce=offered.Nonce;var shelfPaths=frozen;
                EndFileDrag(true);
                Task<FileShelf.CopyReport?>? completion=decision.SaveShelf&&shelf!=null&&!shelf.DialogOpen?
                    ReportShelf(shelf.SaveFiles(shelfPaths),candidate,nonce):null;
                if(decision.SaveShelf&&completion==null)candidate.ShelfCompleted(nonce,0,shelfPaths.Length);
                ParallelConnectSendPage? page=null;
                page=new ParallelConnectSendPage(candidate,localAdmission:()=>ReferenceEquals(LocalPhoneCacheCandidate,candidate)&&
                    ReferenceEquals(PageScroll.Content,page)&&PageOpen&&Expanded&&!ClipboardSessionLocked&&!dragging&&!gameActive&&!sliding);
                OpenPage(Ui.Pick("Подготовка файлов","Prepare files"),page);
                return new(decision,completion,fileDropGeneration);
            }
        }
        EndFileDrag(true);
        if(shelf==null||shelf.DialogOpen)return new(default,null);
        return new(decision,shelf.SaveFiles(paths),fileDropGeneration);
    }

    static async Task<FileShelf.CopyReport?> ReportShelf(Task<FileShelf.CopyReport?> work,LocalConnectCacheOwner candidate,Guid nonce)
    {
        var report=await work;
        candidate.ShelfCompleted(nonce,report?.Saved,report?.Failed);
        return report;
    }
    internal void EndFileDrag(bool accepted)
    {
        if(!dragging)return;
        dragLeave.Stop();dragging=false;fileDropShapeTransition=true;
        fileDropZones.Present(FileDropState(false,false),Zone.None);
        DropZone.Visibility=Visibility.Collapsed;Page.Opacity=fileDropPageOpacity;
        if(accepted)
        {
            if(PageOpen)ClosePage();
            preview=false;SyncInput();ShowWorkspaceTab(true);
        }
        else
        {
            InvalidateFileDropReceipt();
            if(openedForDrop){preview=false;Expanded=false;}
        }
        openedForDrop=false;
        UpdateShape();
    }
}
