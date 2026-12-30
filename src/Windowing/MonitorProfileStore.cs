using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinNotch.Windowing;

// Local, bounded profile metadata only. No raw CCD state can enter this file.
internal sealed class MonitorProfileStore
{
    internal const int MaximumProfiles=12;
    const int MaximumBytes=2*1024*1024;
    static readonly object Gate=new(); // WinNotch's single-instance process; all stores share the CAS gate.
    static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true,MaxDepth=12,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,RespectRequiredConstructorParameters=true,AllowDuplicateProperties=false};
    readonly string file;
    internal sealed record Snapshot(string Revision,IReadOnlyList<MonitorLayoutProfile> Profiles);
    sealed record FileModel(int Version,ProfileModel[] Profiles);
    sealed record ProfileModel(Guid Id,string Name,PlacementModel[] Placements);
    sealed record PlacementModel(long SourceAdapter,uint Source,long TargetAdapter,uint Target,string DevicePath,
        int X,int Y,int Width,int Height,int Rotation,bool Primary,string ModeStamp);

    internal MonitorProfileStore(string file)
    {
        if(!Path.IsPathFullyQualified(file))throw new ArgumentException("Profile storage requires an absolute path.",nameof(file));
        this.file=Path.GetFullPath(file);
    }
    internal static MonitorProfileStore? ForUser()
    {
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.IsPathFullyQualified(local)?new(Path.Combine(local,"WinNotch","monitor-profiles.json")):null;
    }

    internal Snapshot Read(){lock(Gate)return ReadStrict();}
    Snapshot ReadStrict()
    {
        byte[] bytes;
        try
        {
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(stream.Length is <=0 or >MaximumBytes)throw new IOException("Invalid profile file length.");
            bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
            if(stream.ReadByte()!=-1)throw new IOException("Profile file changed during read.");
        }
        catch(FileNotFoundException){return Missing();}
        catch(DirectoryNotFoundException){return Missing();}
        var model=JsonSerializer.Deserialize<FileModel>(bytes,JsonOptions);
        if(model is not {Version:1,Profiles:not null}||model.Profiles.Length>MaximumProfiles)throw new IOException("Invalid display profile schema.");
        List<MonitorLayoutProfile> profiles=[];
        foreach(var p in model.Profiles)
        {
            if(p?.Placements==null||p.Placements.Length is <1 or >64||p.Placements.Any(x=>x==null))
                throw new IOException("Invalid stored monitor placement.");
            var placements=p.Placements.Select(x=>new MonitorProfilePlacement(
                new MonitorId(x.SourceAdapter,x.Source,x.TargetAdapter,x.Target,x.DevicePath),
                new Rectangle(x.X,x.Y,x.Width,x.Height),(MonitorRotation)x.Rotation,x.Primary,x.ModeStamp)).ToArray();
            profiles.Add(MonitorLayoutProfile.FromSaved(p.Id,p.Name,placements)??throw new IOException("Invalid stored monitor profile."));
        }
        ValidateSet(profiles);
        return new(Revision(bytes),Array.AsReadOnly(profiles.ToArray()));
    }
    static Snapshot Missing()=>new("missing",Array.Empty<MonitorLayoutProfile>());
    static string Revision(byte[] bytes)=>"v1:"+Convert.ToHexString(SHA256.HashData(bytes));
    static void ValidateSet(IReadOnlyList<MonitorLayoutProfile> profiles)
    {
        if(profiles.Count>MaximumProfiles||profiles.Select(p=>p.Id).Distinct().Count()!=profiles.Count||
            profiles.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=profiles.Count)
            throw new InvalidDataException("Profile names and identifiers must be unique and bounded.");
    }

    internal Snapshot Add(Snapshot expected,MonitorLayoutProfile value)
    {
        lock(Gate)
        {
            var current=ReadStrict();RequireExpected(expected,current);
            return Commit(current,[..current.Profiles,value]);
        }
    }
    internal Snapshot Remove(Snapshot expected,Guid id)
    {
        lock(Gate)
        {
            var current=ReadStrict();RequireExpected(expected,current);
            if(!current.Profiles.Any(p=>p.Id==id))throw new MonitorProfileConflictException();
            return Commit(current,current.Profiles.Where(p=>p.Id!=id).ToArray());
        }
    }
    static void RequireExpected(Snapshot expected,Snapshot current)
    {
        if(!string.Equals(expected.Revision,current.Revision,StringComparison.Ordinal))throw new MonitorProfileConflictException();
    }

    Snapshot Commit(Snapshot current,IReadOnlyList<MonitorLayoutProfile> profiles)
    {
        ValidateSet(profiles);
        var model=new FileModel(1,profiles.Select(p=>new ProfileModel(p.Id,p.Name,p.Placements.Select(x=>new PlacementModel(
            x.Id.SourceAdapter,x.Id.Source,x.Id.TargetAdapter,x.Id.Target,x.Id.DevicePath,x.Bounds.X,x.Bounds.Y,
            x.Bounds.Width,x.Bounds.Height,(int)x.Rotation,x.Primary,x.ModeStamp)).ToArray())).ToArray());
        var bytes=JsonSerializer.SerializeToUtf8Bytes(model,JsonOptions);
        if(bytes.Length>MaximumBytes)throw new InvalidDataException("Profile storage limit reached.");
        string directory=Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory);
        string temporary=Path.Combine(directory,$".monitor-profiles-{Guid.NewGuid():N}.tmp");
        bool owned=false;
        try
        {
            using(var target=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {owned=true;target.Write(bytes);target.Flush(true);}
            // Recheck after flush. Readers never overwrite corrupt/unavailable files.
            RequireExpected(current,ReadStrict());
            File.Move(temporary,file,overwrite:current.Revision!="missing");owned=false;
            return new(Revision(bytes),Array.AsReadOnly(profiles.ToArray()));
        }
        finally
        {
            if(owned)try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
internal sealed class MonitorProfileConflictException():IOException("Saved profiles changed; reload them before editing.");
