using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinNotch.Integration;
using WinNotch.Widgets;
using DataObject=System.Windows.DataObject;
using R=WinNotch.Integration.ClipboardHistoryPolicy;
using S=WinNotch.Widgets.ClipBoardPage.Snippet;

internal static class ClipboardCloudPolicyCheck
{
    static int checks;
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Clipboard cloud policy: "+label);
        checks++;Console.WriteLine("OK clipboard cloud policy "+label);
    }

    static void Policy()
    {
        Check(R.Flag(false,null)==ClipboardFlag.Absent&&R.Flag(true,null)==ClipboardFlag.Invalid&&
            R.Flag(true,0)==ClipboardFlag.Zero&&R.Flag(true,1)==ClipboardFlag.One&&R.Flag(true,-1)==ClipboardFlag.Invalid&&
            R.Flag(true,2)==ClipboardFlag.Invalid,"unavailable, malformed and explicit DWORD policy distinguished");
        foreach(var history in Enum.GetValues<ClipboardFlag>())foreach(var cloud in Enum.GetValues<ClipboardFlag>())
        {
            int historyReads=0,cloudReads=0;
            ClipboardFlag History(){historyReads++;return history;}
            ClipboardFlag Cloud(){cloudReads++;return cloud;}
            var a=R.Assess(true,false,History,Cloud);
            bool local=history is ClipboardFlag.Absent or ClipboardFlag.One;
            Check(a.AllowLocal==local&&a.BlockCloud==(!local||cloud is ClipboardFlag.Zero or ClipboardFlag.Invalid)&&
                historyReads==1&&cloudReads==(local?1:0),"independent Windows local and cloud flags "+history+"/"+cloud);
            historyReads=cloudReads=0;
            Check(!R.Assess(true,true,History,Cloud).AllowLocal&&historyReads==0&&cloudReads==0,
                "monitor exclusion cannot be overridden and reads no policy payload "+history+"/"+cloud);
            Check(!R.Assess(false,false,History,Cloud).AllowLocal&&historyReads==0&&cloudReads==0,
                "failed format registration refuses capture without policy payload "+history+"/"+cloud);
        }
    }

    static BitmapSource Pixels()
    {
        var bitmap=BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,
            new byte[]{1,2,3,255,4,5,6,255,7,8,9,255,10,11,12,255},8);
        bitmap.Freeze();return bitmap;
    }

    static void HistoryAndCopy()
    {
        var history=new List<S>();
        var original=new S("fixture текст",5,true);
        Check(ClipBoardPage.Remember(history,original)&&!history[0].CloudRestricted,"ordinary local capture unchanged");
        // Current UI group/star edits use record with copies. Retain the old
        // closure as a detached candidate; a later restriction reaches both.
        var oldClosure=history[0];history[0]=history[0] with{Group=6,Favorite=false};
        var restricted=new S(original.Text,0,false);restricted.BlockCloud();
        Check(ClipBoardPage.Remember(history,restricted)&&history.Count==1&&history[0].Group==6&&!history[0].Favorite&&
            history[0].CloudRestricted&&oldClosure.CloudRestricted,"no-cloud duplicate restricts even earlier row reference and preserves identity metadata");
        Check(ClipBoardPage.Remember(history,new S(original.Text,0,true))&&history[0].CloudRestricted&&history[0].Group==6&&history.Count==1,
            "later unmarked duplicate never weakens no-cloud");
        var revised=history[0] with{Favorite=true};Check(revised.CloudRestricted,"favorite edit retains restriction");
        var bitmap=Pixels();
        var image=ClipBoardPage.FromImage(bitmap)!;Check(ClipBoardPage.Remember(history,image)&&!image.CloudRestricted,"ordinary image captured");
        var imageCopy=ClipBoardPage.FromImage(bitmap)!;imageCopy.BlockCloud();
        Check(ClipBoardPage.Remember(history,imageCopy)&&history[0].Image!=null&&ReferenceEquals(history[0],image)&&image.CloudRestricted,
            "image duplicate shares sticky restriction without replacing pixels");
        Check(ClipBoardPage.Remember(history,ClipBoardPage.FromImage(bitmap)!)&&history[0].CloudRestricted,
            "unmarked image duplicate cannot weaken no-cloud");
        int writes=0;
        ClipboardHistoryPublication.Copy(oldClosure,data=>
        {
            writes++;
            Check(data.GetText()==original.Text&&ClipboardHistoryPublication.HasNoCloudDword(data),
                "protected text fake publish has actual native HGLOBAL DWORD zero");
        });
        Check(writes==1,"protected text one complete publication attempt");
        ClipboardHistoryPublication.Copy(image,data=>
        {
            writes++;
            Check(data.GetImage() is{PixelWidth:2,PixelHeight:2}&&ClipboardHistoryPublication.HasNoCloudDword(data),
                "protected image fake publish has actual native HGLOBAL DWORD zero");
        });
        Check(writes==2,"protected image one complete publication attempt");
        ClipboardHistoryPublication.Copy(new S("fixture ordinary text",0,false),data=>
        {
            writes++;
            Check(data.GetText()=="fixture ordinary text"&&!data.GetDataPresent(R.CloudFormat,false),"ordinary text keeps previous payload without policy override");
        });
        ClipboardHistoryPublication.Copy(new S("fixture image",0,false,bitmap),data=>
        {
            writes++;
            Check(data.GetImage() is{PixelWidth:2,PixelHeight:2}&&!data.GetDataPresent(R.CloudFormat,false),
                "ordinary image keeps previous payload without policy override");
        });
        Check(writes==4,"each ordinary payload also published once");
        // Simulate old SetText-only behavior in memory: policy is absent.
        var bad=new DataObject();bad.SetText("fixture protected metadata omitted");
        void Refused(DataObject d,string label)
        {
            bool refused=false;
            try{ClipboardHistoryPublication.Publish(d,true,_=>writes++);}
            catch(InvalidOperationException){refused=true;}
            Check(refused&&writes==4,label);
        }
        Refused(bad,"legacy payload without no-cloud marker refuses protected publication");
        bad.SetData(R.CloudFormat,new MemoryStream(new byte[]{1,0,0,0},0,4,false,true),false);
        Refused(bad,"explicit cloud allow refuses to publish a restricted item");
        bad.SetData(R.CloudFormat,new MemoryStream(new byte[]{0},0,1,false,true),false);
        Refused(bad,"malformed short cloud marker refuses protected publication");
        bool failed=false;try
        {
            ClipboardHistoryPublication.Copy(revised,_=>{writes++;throw new IOException("fixture publication failure");});
        }
        catch(IOException){failed=true;}
        Check(failed&&writes==5,"publisher failure never retries as ordinary unprotected data");
    }

    internal static void Run()
    {
        checks=0;Policy();HistoryAndCopy();
        Console.WriteLine("OK "+checks+" clipboard cloud policy checks (synthetic and detached OLE; no actual clipboard)");
    }
}
