using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Diagnostics;

namespace WinNotch.Integration.Connect;

// The local candidate pins this manifest digest from its explicit trusted build/test config.
// Never trust an unsigned manifest discovered alongside an arbitrary executable. Production
// distribution still requires independently signed/version-bound package and protected install path.
internal static class HelperPackageManifest
{
    const int MaxFiles=512,MaxManifestBytes=256*1024;
    const long MaxTotalBytes=192L*1024*1024;
    internal sealed record Entry(string RelativePath,long Bytes,string Sha256);
    internal sealed record Manifest(string Version,Entry[] Files);
    internal sealed record Verified(string Root,string Exe,string Version,string Digest);
    static readonly JsonSerializerOptions Json=new(){MaxDepth=5,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false};

    internal static Verified Verify(string root,string manifestPath,string expectedDigest,string expectedVersion)
    {
        ValidateDirectory(root);ValidateFile(manifestPath);
        if(!Digest(expectedDigest)||string.IsNullOrWhiteSpace(expectedVersion)||expectedVersion.Length>128)
            throw new InvalidDataException("trusted manifest pin/version required");
        using var manifestFile=new FileStream(manifestPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(manifestFile.Length is <1 or >MaxManifestBytes)throw new InvalidDataException("manifest bound");
        byte[] manifestBytes=new byte[(int)manifestFile.Length];manifestFile.ReadExactly(manifestBytes);
        if(manifestFile.ReadByte()!=-1||!CryptographicOperations.FixedTimeEquals(SHA256.HashData(manifestBytes),Convert.FromHexString(expectedDigest)))
            throw new InvalidDataException("manifest digest mismatch");
        var manifest=JsonSerializer.Deserialize<Manifest>(manifestBytes,Json)??throw new InvalidDataException("manifest invalid");
        if(manifest.Version!=expectedVersion||manifest.Files==null||manifest.Files.Length is <1 or >MaxFiles)
            throw new InvalidDataException("manifest version/count");
        var expected=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
        var directories=new HashSet<string>(StringComparer.OrdinalIgnoreCase){""};
        long total=0;
        foreach(var entry in manifest.Files)
        {
            if(entry==null||!ValidRelative(entry.RelativePath)||entry.Bytes<0||entry.Bytes>MaxTotalBytes-total||
                !Digest(entry.Sha256)||!expected.TryAdd(entry.RelativePath,entry))throw new InvalidDataException("manifest entry invalid");
            total+=entry.Bytes;
            string relative=entry.RelativePath;
            int slash=relative.LastIndexOf('/');
            while(slash>=0){relative=relative[..slash];directories.Add(relative);slash=relative.LastIndexOf('/');}
        }
        var actual=EnumerateExact(root,directories);
        if(actual.Count!=expected.Count)throw new InvalidDataException("package file count mismatch");
        foreach(var file in actual)
        {
            if(!expected.TryGetValue(file.RelativePath,out var entry)||entry.RelativePath!=file.RelativePath||
                entry.Bytes!=file.Bytes||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(entry.Sha256),Convert.FromHexString(file.Sha256)))
                throw new InvalidDataException("package file mismatch");
        }
        string exe=Path.Combine(root,"WinNotch.Connect.Helper.exe"),dll=Path.Combine(root,"WinNotch.Connect.Helper.dll");
        if(!expected.ContainsKey("WinNotch.Connect.Helper.exe")||!expected.ContainsKey("WinNotch.Connect.Helper.dll")||
            FileVersionInfo.GetVersionInfo(dll).ProductVersion!=expectedVersion)throw new InvalidDataException("helper product version mismatch");
        return new(root,exe,expectedVersion,expectedDigest.ToUpperInvariant());
    }

    // Test build harness can create bytes; digest must be pinned by the caller, never self-learned by controller.
    internal static byte[] BuildProofManifest(string root,string version)
    {
        ValidateDirectory(root);
        var entries=EnumerateExact(root,null).OrderBy(f=>f.RelativePath,StringComparer.Ordinal).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(new Manifest(version,entries),Json);
    }

    static List<Entry> EnumerateExact(string root,HashSet<string>? allowedDirectories)
    {
        var stack=new Stack<string>();stack.Push(root);
        var files=new List<Entry>();int dirs=0;long total=0;
        while(stack.Count>0)
        {
            string dir=stack.Pop();ValidateDirectory(dir);
            if(++dirs>MaxFiles+1)throw new InvalidDataException("package directory bound");
            string relativeDir=dir==root?"":Path.GetRelativePath(root,dir).Replace('\\','/');
            if(allowedDirectories!=null&&!allowedDirectories.Contains(relativeDir))throw new InvalidDataException("unexpected package directory");
            foreach(string path in Directory.EnumerateFileSystemEntries(dir))
            {
                var attrs=File.GetAttributes(path);
                if((attrs&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("package reparse");
                if((attrs&FileAttributes.Directory)!=0){stack.Push(path);continue;}
                if(files.Count>=MaxFiles)throw new InvalidDataException("package file bound");
                ValidateFile(path);
                string rel=Path.GetRelativePath(root,path).Replace('\\','/');
                if(!ValidRelative(rel))throw new InvalidDataException("package relative path invalid");
                using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                long size=input.Length;
                if(size<0||size>MaxTotalBytes-total)throw new InvalidDataException("package size bound");
                total+=size;
                string hash=Convert.ToHexString(SHA256.HashData(input));
                if(input.Length!=size)throw new InvalidDataException("package changed during verification");
                files.Add(new(rel,size,hash));
            }
        }
        return files;
    }
    static bool Digest(string? value)=>value?.Length==64&&value.All(Uri.IsHexDigit);
    static bool ValidRelative(string? path)=>path is{Length:>0 and <=240}&&!path.Contains('\\')&&
        path.Split('/').All(part=>part.Length>0&&part is not("." or "..")&&!part.EndsWith('.')&&!part.EndsWith(' ')&&
            part.IndexOfAny(Path.GetInvalidFileNameChars())<0&&!part.Contains(':'));
    static void ValidateFile(string path)
    {
        if(!Path.IsPathFullyQualified(path)||Path.GetFullPath(path)!=path||path.AsSpan(2).Contains(':')||
            (File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new InvalidDataException("unsafe package file");
        ValidateDirectory(Path.GetDirectoryName(path)!);
    }
    static void ValidateDirectory(string path)
    {
        if(!Path.IsPathFullyQualified(path)||Path.GetFullPath(path)!=path||path.Length<3||path[1]!=':'||
            path.StartsWith(@"\\",StringComparison.Ordinal)||path.AsSpan(2).Contains(':'))
            throw new InvalidDataException("unsafe package directory");
        for(string? dir=path;dir!=null;dir=Path.GetDirectoryName(dir))
            if((File.GetAttributes(dir)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory||
                dir.EndsWith('.')||dir.EndsWith(' '))throw new InvalidDataException("unsafe package ancestry");
    }
}
