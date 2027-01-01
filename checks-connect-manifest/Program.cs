using System.Security.Cryptography;
using static WinNotch.Integration.Connect.DeferredFileManifest;
using WinNotch.Integration.Connect;

int checks=0;
void Check(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);checks++;}
void Reject(Action act,string detail){try{act();}catch(InvalidDataException){checks++;return;}throw new InvalidOperationException(detail);}
// All path and handle facts are fabricated; synthetic byte arrays provide
// stable SHA256 examples. No actual file, registry, ACL or native handle read.
var batch=Guid.Parse("08010203-0405-0607-0809-0a0b0c0d0e0f");
const string root=@"C:\Synthetic\Shelf";
const string a=@"C:\Synthetic\Shelf\report.txt",b=@"C:\Synthetic\Shelf\report (2).txt";
var hash=Convert.ToHexString(SHA256.HashData(new byte[]{1,2,3}));
var otherHash=Convert.ToHexString(SHA256.HashData(new byte[]{1,2,4}));
Facts Fake(string path,int identity=1)=>new(batch,StageKind.Shelf,root,path,true,true,true,true,true,1,new(9,999,0),new(9,(ulong)identity,0),3,hash);
var map=new Dictionary<string,Facts>(StringComparer.Ordinal){{a,Fake(a)},{b,Fake(b,2)}};
Facts? Lookup(string x)=>map.GetValueOrDefault(x);
var paths=new[]{a,b};
var manifest=Create(batch,StageKind.Shelf,root,paths,Lookup);
Check(manifest.BatchId==batch&&manifest.Kind==StageKind.Shelf&&manifest.Bytes==6&&manifest.Entries.Count==2,"valid exact shelf manifest");
Check(manifest.WireFiles[0].Name=="report.txt"&&manifest.WireFiles[1].Name=="report (2).txt"&&
    manifest.WireFiles.All(f=>PhoneSendProtocol.ValidFileMetadata(f)&&!f.Id.Contains('.')&&!f.Id.Contains('~')),"exact safe basenames and queue-compatible IDs");
Check(manifest.Digest.Length==64&&manifest.Digest.All(Uri.IsHexDigit)&&manifest.Entries[1].Path==b,"identity private locally; digest canonical");
Check(manifest.Digest==Create(batch,StageKind.Shelf,root,new[]{a,b},Lookup).Digest,"same exact manifest repeatable");
Check(manifest.Digest!=Create(batch,StageKind.Shelf,root,new[]{b,a},Lookup).Digest,"order changes digest");
paths[0]=b;map[a]=Fake(a) with{Sha256=otherHash};
Check(manifest.Entries[0].Path==a&&manifest.WireFiles[0].Sha256==hash,"caller input mutation cannot alter manifest");
Check(manifest.Digest!=Create(batch,StageKind.Shelf,root,new[]{a,b},Lookup).Digest,"bytes changed digest");
map[a]=Fake(a) with{Sha256=hash.ToLowerInvariant()};
Check(manifest.Digest==Create(batch,StageKind.Shelf,root,new[]{a,b},Lookup).Digest,"hex representation normalized");
Check(manifest.MatchesFreshFacts(0,Fake(a))&&manifest.MatchesFreshFacts(1,Fake(b,2)),"exact held facts match");
Check(!manifest.MatchesFreshFacts(-1,Fake(a))&&!manifest.MatchesFreshFacts(2,Fake(a)),"bad ordinal rejects");
var invalid=new Facts?[]{null,Fake(a) with{BatchId=Guid.Empty},Fake(a) with{Kind=StageKind.ProtectedCache},
    Fake(a) with{Root=@"C:\Synthetic\Different"},Fake(a) with{Path=b},Fake(a) with{LocalVolume=false},
    Fake(a) with{OwnedExactBatch=false},Fake(a) with{NoReparseTraversal=false},Fake(a) with{RegularFile=false},
    Fake(a) with{StableReadHandle=false},Fake(a) with{LinkCount=2},Fake(a) with{LinkCount=0},
    Fake(a) with{Identity=default},Fake(a) with{Identity=new(0,1,1)},Fake(a) with{RootIdentity=default},Fake(a) with{RootIdentity=new(10,999,0)},Fake(a) with{RootIdentity=new(9,1,0)},Fake(a) with{Bytes=-1},
    Fake(a) with{Bytes=PhoneSendProtocol.MaximumFileBytes+1},Fake(a) with{Sha256="invalid"}};
foreach(var facts in invalid){Reject(()=>Create(batch,StageKind.Shelf,root,new[]{a},_=>facts),"bad handle facts");Check(!manifest.MatchesFreshFacts(0,facts),"bad fresh facts");}
foreach(var facts in new[]{Fake(a) with{Sha256=otherHash},Fake(a) with{Identity=new(9,99,0)},Fake(a) with{RootIdentity=new(9,998,0)},Fake(a) with{Bytes=4}})
    Check(!manifest.MatchesFreshFacts(0,facts),"changed content or identity refuses send");
Check(Create(batch,StageKind.Shelf,root,new[]{a},_=>Fake(a)).Digest!=Create(batch,StageKind.Shelf,root,new[]{a},_=>Fake(a) with{Identity=new(9,2,0)}).Digest,"identity bound");
foreach(string path in new[]{@"\\host\share\file.txt",@"\\?\C:\Synthetic\Shelf\file.txt",@"C:file.txt",@"\Synthetic\Shelf\file.txt",@"C:\Synthetic\Shelf\child\file.txt",@"C:\Synthetic\Shelf\..\file.txt",@"C:\Synthetic\Shelf\file.txt:ads",@"C:\Synthetic\Shelf\file.txt.",@"C:\Synthetic\Shelf\file.txt ",@"C:\Synthetic\Shelf\CON",@"C:\Synthetic\Shelf\LPT1.txt",@"C:\Synthetic\Shelf\fi"+"\u202e"+"le.txt",@"C:\Synthetic\Shelf\file?.txt",@"C:\Synthetic\Shelf\",@"C:\Synthetic\Shelf\sub/other.txt",@"C:\Synthetic\SHELF\file.txt",@"C:\Synthetic\Shelf\file\u0000.txt".Replace("\\u0000","\0")})
{
    int calls=0;Reject(()=>Create(batch,StageKind.Shelf,root,new[]{path},_=>{calls++;return Fake(path);}),"invalid path must reject");
    Check(calls==0,"path rejected before adapter");
}
Reject(()=>Create(Guid.Empty,StageKind.Shelf,root,new[]{a},Lookup),"empty batch");
Reject(()=>Create(batch,(StageKind)77,root,new[]{a},Lookup),"unknown stage");
Reject(()=>Create(batch,StageKind.Shelf,@"\\host\share",new[]{a},Lookup),"UNC root");
Reject(()=>Create(batch,StageKind.Shelf,root,new[]{a,a},Lookup),"duplicate path");
Reject(()=>Create(batch,StageKind.Shelf,root,new[]{a,a.ToUpperInvariant()},Lookup),"case alias");
Reject(()=>Create(batch,StageKind.Shelf,root,new[]{a,b},p=>Fake(p)),"duplicate file identity (hardlink/alias)");
Reject(()=>Create(batch,StageKind.Shelf,root,new[]{a,b},p=>Fake(p,p==a?1:2) with{RootIdentity=new(9,p==a?999UL:998UL,0)}),"inconsistent root directory identity");
Check(Create(batch,StageKind.Shelf,root,new[]{a},_=>Fake(a)).Digest!=Create(batch,StageKind.Shelf,root,new[]{a},_=>Fake(a) with{RootIdentity=new(9,998,0)}).Digest,"root directory identity bound");
Reject(()=>Create(batch,StageKind.Shelf,root,Array.Empty<string>(),Lookup),"empty list");
var maxPaths=Enumerable.Range(0,PhoneSendProtocol.MaximumFiles).Select(i=>$@"{root}\{i}.txt").ToArray();
Check(Create(batch,StageKind.Shelf,root,maxPaths,p=>Fake(p,Array.IndexOf(maxPaths,p)+1) with{Bytes=0}).Entries.Count==16,"bounded 16 empty files");
Reject(()=>Create(batch,StageKind.Shelf,root,maxPaths.Append(a).ToArray(),Lookup),"17 files rejects");
Check(Create(batch,StageKind.Shelf,root,new[]{a,b},p=>Fake(p,p==a?1:2) with{Bytes=PhoneSendProtocol.MaximumFileBytes}).Bytes==PhoneSendProtocol.MaximumTotalBytes,"128 MiB exact boundary");
Reject(()=>Create(batch,StageKind.Shelf,root,new[]{a,b,maxPaths[0]},p=>Fake(p,p==a?1:p==b?2:3) with{Bytes=p==maxPaths[0]?1:PhoneSendProtocol.MaximumFileBytes}),"aggregate overflow");
const string cache=@"C:\Synthetic\Cache\batch",cachePath=@"C:\Synthetic\Cache\batch\report.txt";
var right=Create(batch,StageKind.ProtectedCache,cache,new[]{cachePath},p=>Fake(p) with{Kind=StageKind.ProtectedCache,Root=cache});
Check(right.Kind==StageKind.ProtectedCache&&right.Digest!=manifest.Digest,"right owned cache distinct from shelf");
Reject(()=>Create(batch,StageKind.ProtectedCache,cache,new[]{cachePath},p=>Fake(p)),"shelf facts cannot authorize cache");
Console.WriteLine($"PASS {checks} pure manifest checks. Synthetic facts/bytes only; no file/ACL/handle/network access performed.");
