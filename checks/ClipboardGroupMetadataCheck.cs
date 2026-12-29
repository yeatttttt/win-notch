using System.IO;
using System.Linq;
using WinNotch.Widgets;

internal static class ClipboardGroupMetadataCheck
{
    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException(label);Console.WriteLine("OK clipboard metadata "+label);}
    internal static void RunModel()
    {
        var folder=Directory.CreateTempSubdirectory("WinNotch-clip-groups-");
        try
        {
            string file=Path.Combine(folder.FullName,"groups.json");
            var old=System.Text.Encoding.UTF8.GetBytes("[\"Project\",\"Archive\"]");File.WriteAllBytes(file,old);
            var catalog=ClipboardGroupCatalog.Load(file);
            Check(catalog.Label(5)=="Project"&&catalog.Label(6)=="Archive"&&catalog.FilterIds.TakeLast(2).SequenceEqual(new[]{5,6})&&
                File.ReadAllBytes(file).SequenceEqual(old),"legacy names migrate in memory without changing file or IDs");
            var proposed=catalog.SuggestColor(true,7);int id=catalog.Add("New group",true);
            Check(id==7&&catalog.Color(id,true)==proposed&&catalog.Color(id,false)==proposed,"new group gets first free stable explicit color independent of theme");
            catalog.Rename(ClipboardGroupCatalog.Code,"Commands");catalog.SetColor(ClipboardGroupCatalog.Code,"#189fff");
            catalog.Rename(5,"Renamed");
            Check(catalog.Label(5)=="Renamed"&&catalog.Label(ClipboardGroupCatalog.Code)=="Commands"&&catalog.Color(ClipboardGroupCatalog.Code,true)=="#189FFF",
                "custom and built-in aliases preserve stable IDs and custom color");
            var clip=new ClipBoardPage.Snippet("const value=42;",5,true);
            Check(ClipBoardPage.MatchesFilter(clip,5)&&ClipBoardPage.MatchesFilter(clip,ClipboardGroupCatalog.Code)&&clip.Favorite,
                "alias and color do not change automatic classifier or favorites");
            bool duplicate=false;try{catalog.Add("Renamed",true);}catch(InvalidOperationException){duplicate=true;}
            Check(duplicate,"duplicate group name rejected without creating metadata");
            bool malformedColor=false;try{catalog.SetColor(id,"#oops");}catch(ArgumentException){malformedColor=true;}
            Check(malformedColor&&catalog.Color(id,true)==proposed,"invalid color leaves prior choice intact");
            var save1=catalog.SaveAsync();catalog.Rename(id,"Newest");catalog.SetColor(id,"#FF63B0");var save2=catalog.SaveAsync();
            Task.WhenAll(save1,save2).GetAwaiter().GetResult();
            var loaded=ClipboardGroupCatalog.Load(file);
            Check(loaded.Label(id)=="Newest"&&loaded.Color(id,false)=="#FF63B0"&&loaded.Label(5)=="Renamed"&&loaded.Label(6)=="Archive"&&
                loaded.Label(ClipboardGroupCatalog.Code)=="Commands"&&Directory.GetFiles(folder.FullName,"*.tmp-*").Length==0,
                "ordered atomic writes persist latest alias/color and all migrated groups");
            bool changed=false;File.WriteAllText(file,"[\"External edit\"]");byte[] external=File.ReadAllBytes(file);
            try{loaded.Rename(5,"Local edit");loaded.SaveAsync().GetAwaiter().GetResult();}catch(IOException){changed=true;}
            Check(changed&&File.ReadAllBytes(file).SequenceEqual(external),"external data change blocks overwrite");
            foreach(string malformed in new[]{"{broken","null","{\"Version\":99,\"Groups\":[]}"})
            {
                File.WriteAllText(file,malformed);var bytes=File.ReadAllBytes(file);var blocked=ClipboardGroupCatalog.Load(file);blocked.Add("Session only",true);
                bool denied=false;try{blocked.SaveAsync().GetAwaiter().GetResult();}catch(IOException){denied=true;}
                Check(denied&&blocked.PersistenceBlocked&&File.ReadAllBytes(file).SequenceEqual(bytes),"malformed or unsupported metadata is never overwritten");
            }
        }
        finally{folder.Delete(true);}
    }
}
