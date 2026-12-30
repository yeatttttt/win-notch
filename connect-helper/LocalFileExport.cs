using System.Security.Cryptography;
using WinNotch.Integration;

namespace WinNotch.Connect.Helper;

// Only an explicit local Save As command from the verified parent may call this. No peer filename
// or network path determines destination. Atomic same-directory non-overwrite commit.
internal static class LocalFileExport
{
    internal enum Outcome { Saved, SavedSourceRetained }
#if CONNECT_HOST_TEST
    // Linked source proof only. Never compiled into the helper or WPF application.
    internal static Func<Task>? BeforeCommitForProof;
#endif
    internal static async Task<Outcome> SaveAsync(PhoneReceiveStage stage,PhoneReceiveStage.Admission admission,
        string fileId,string chosenPath,string trustedExportRoot,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string parent=ValidateDestination(chosenPath);
        OwnedReceiveWorkspace.ValidatePrivateExportParent(trustedExportRoot,parent);
        if(Present(chosenPath))throw new IOException("destination exists");
        string partial=Path.Combine(parent,".winnotch-save-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(32))+".partial");
        bool owned=false,moved=false;
        try
        {
            using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                64*1024,FileOptions.Asynchronous|FileOptions.WriteThrough))
            {
                owned=true;
                await stage.CopyReadyLocallyAsync(admission,fileId,output,cancel);
                await output.FlushAsync(cancel);
                output.Flush(flushToDisk:true);
            }
#if CONNECT_HOST_TEST
            if(BeforeCommitForProof is { } held)await held();
#endif
            cancel.ThrowIfCancellationRequested();
            _=ValidateDestination(chosenPath);
            OwnedReceiveWorkspace.ValidatePrivateExportParent(trustedExportRoot,parent);
            if((File.GetAttributes(partial)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                throw new IOException("unsafe export temporary file");
            File.Move(partial,chosenPath,overwrite:false);
            moved=true;owned=false;
            try{stage.AcknowledgeSavedLocally(admission,fileId);return Outcome.Saved;}
            catch(PhoneReceiveStage.Refusal){return Outcome.SavedSourceRetained;}
        }
        finally
        {
            if(owned&&!moved)
            {
                // Refuse to delete if local path changed. Preserve uncertainty and the source.
                _=ValidateDestination(chosenPath);
            OwnedReceiveWorkspace.ValidatePrivateExportParent(trustedExportRoot,parent);
                if(Present(partial)&&(File.GetAttributes(partial)&(FileAttributes.ReparsePoint|FileAttributes.Directory))==0)
                    File.Delete(partial);
            }
        }
    }

    static bool Present(string path)
    {
        try{_=File.GetAttributes(path);return true;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    static string ValidateDestination(string path)
    {
        if(string.IsNullOrEmpty(path)||!Path.IsPathFullyQualified(path)||path.Length<4||path[1]!=':'||
           path.StartsWith(@"\\",StringComparison.Ordinal)||path.AsSpan(2).Contains(':')||Path.GetFullPath(path)!=path)
            throw new InvalidDataException("local canonical destination required");
        string name=Path.GetFileName(path);
        if(name.Length==0||name.EndsWith(' ')||name.EndsWith('.')||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw new InvalidDataException("invalid destination name");
        string stem=name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"||
            stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
            stem[3] is >= '1' and <= '9' or '¹' or '²' or '³')throw new InvalidDataException("reserved destination name");
        string parent=Path.GetDirectoryName(path)??throw new InvalidDataException("destination parent required");
        for(string? dir=parent;dir!=null;dir=Path.GetDirectoryName(dir))
        {
            if(dir.EndsWith(' ')||dir.EndsWith('.')||
               (File.GetAttributes(dir)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new InvalidDataException("unsafe destination ancestry");
        }
        return parent;
    }
}
