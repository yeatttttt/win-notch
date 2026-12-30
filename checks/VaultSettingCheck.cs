using System.IO;
using System.Text;
using WinNotch.Voice;

internal static class VaultSettingCheck
{
    static int checks;
    static void Check(bool state,string label)
    {
        if(!state)throw new InvalidOperationException("Vault setting: "+label);
        checks++;Console.WriteLine("OK Vault setting "+label);
    }
    static bool Throws<T>(Action action) where T:Exception
    {try{action();return false;}catch(T){return true;}}

    static bool StorageFails(Action action)
    {try{action();return false;}catch(Exception ex) when(ObsidianNotes.IsStorageFailure(ex)){return true;}}

    internal static void Run()
    {
        checks=0;
        var root=Directory.CreateTempSubdirectory("WinNotch-vault-setting-check-");
        try
        {
            string parent=Path.Combine(root.FullName,"sidecar"),file=Path.Combine(parent,"obsidian-vault.txt");
            string a=Path.Combine(root.FullName,"unavailable-vault-A"),b=Path.Combine(root.FullName,"unavailable-vault-B");
            string c=Path.Combine(root.FullName,"unavailable-vault-C");
            var absent=ObsidianNotes.ReadVaultSetting(file);
            Check(!absent.Present&&absent.Value==""&&!Directory.Exists(parent),"genuinely absent parent and sidecar read empty without creating storage");
            var noChange=ObsidianNotes.SaveVaultIfUnchanged(absent,"");
            Check(!noChange.Present&&!Directory.Exists(parent),"explicit clear of already absent setting is a no-op");
            ObsidianNotes.SetVault("",file);
            Check(!Directory.Exists(parent),"legacy local-recording empty path does not create sidecar");

            var first=ObsidianNotes.SaveVaultIfUnchanged(absent,a);
            Check(first.Present&&first.Value==a&&File.ReadAllText(file)==a&&!Directory.Exists(a),
                "explicit valid unavailable target persists canonical path only, no target directory creation");
            Check(Throws<ObsidianNotes.VaultSettingConflictException>(()=>ObsidianNotes.SaveVaultIfUnchanged(absent,b))&&File.ReadAllText(file)==a,
                "absent baseline cannot overwrite newly created sidecar");
            byte[] baseline=File.ReadAllBytes(file);
            var same=ObsidianNotes.SaveVaultIfUnchanged(first,a);
            Check(same.Value==a&&File.ReadAllBytes(file).SequenceEqual(baseline),"same normalized path is a no-op");

            // Same trimmed value with externally changed exact bytes must
            // conflict, rather than silently overwrite the independent edit.
            File.WriteAllText(file,a+"\r\n",new UTF8Encoding(true));
            byte[] edited=File.ReadAllBytes(file);
            var readEdited=ObsidianNotes.ReadVaultSetting(file);
            Check(readEdited.Present&&readEdited.Value==a,"valid legacy UTF-8 BOM/newline retains LoadVault.Trim semantics");
            Check(Throws<ObsidianNotes.VaultSettingConflictException>(()=>ObsidianNotes.SaveVaultIfUnchanged(same,b))&&
                File.ReadAllBytes(file).SequenceEqual(edited),"same semantic value but changed bytes is a real stale CAS");
            ObsidianNotes.SetVault(a,file);
            Check(File.ReadAllBytes(file).SequenceEqual(edited),"unchanged legacy dictation path preserves exact existing bytes");

            ObsidianNotes.SetVault(b,file);
            Check(ObsidianNotes.ReadVaultSetting(file).Value==b&&!Directory.Exists(b)&&
                Throws<ObsidianNotes.VaultSettingConflictException>(()=>ObsidianNotes.SaveVaultIfUnchanged(readEdited,c)),
                "legacy exact writer changes shared baseline; Settings cannot silently overwrite it");
            var beforeClear=ObsidianNotes.ReadVaultSetting(file);
            var cleared=ObsidianNotes.SaveVaultIfUnchanged(beforeClear,"");
            Check(cleared.Present&&cleared.Value==""&&File.Exists(file)&&File.ReadAllBytes(file).Length==0&&
                File.ReadAllText(file).Trim()=="","explicit clear atomically persists empty compatible sidecar, no target deletion");
            File.Delete(file); // independent fixture change: absent != present empty
            Check(Throws<ObsidianNotes.VaultSettingConflictException>(()=>ObsidianNotes.SaveVaultIfUnchanged(cleared,a))&&!File.Exists(file),
                "present-empty and missing differ for CAS");
            var absentAgain=ObsidianNotes.ReadVaultSetting(file);
            File.WriteAllText(file,"");
            Check(Throws<ObsidianNotes.VaultSettingConflictException>(()=>ObsidianNotes.SaveVaultIfUnchanged(absentAgain,a))&&File.Exists(file),
                "independently created empty file conflicts with missing baseline");

            var start=ObsidianNotes.ReadVaultSetting(file);
            var ready=new System.Threading.ManualResetEventSlim(false);
            using(ready)
            {
                Task<bool> Compete(string value)=>Task.Run(()=>
                {
                    ready.Wait(TimeSpan.FromSeconds(5));
                    try{ObsidianNotes.SaveVaultIfUnchanged(start,value);return true;}
                    catch(ObsidianNotes.VaultSettingConflictException){return false;}
                });
                var one=Compete(a);var two=Compete(b);ready.Set();
                Task.WaitAll(one,two);
                string winner=ObsidianNotes.ReadVaultSetting(file).Value;
                Check(one.Result!=two.Result&&winner==(one.Result?a:b)&&File.ReadAllText(file)==winner,
                    "two concurrent Settings saves from identical baseline have one winner and one conflict");
            }

            // Competing legacy dictation writer uses the same process gate.
            // If CAS wins first, the explicit legacy write follows normally;
            // otherwise CAS sees changed bytes and cannot trample it.
            ObsidianNotes.SetVault(b,file);
            var baselineForLegacy=ObsidianNotes.ReadVaultSetting(file);
            using(var begin=new System.Threading.ManualResetEventSlim(false))
            {
                var cas=Task.Run(()=>
                {
                    begin.Wait(TimeSpan.FromSeconds(5));
                    try{ObsidianNotes.SaveVaultIfUnchanged(baselineForLegacy,c);return true;}
                    catch(ObsidianNotes.VaultSettingConflictException){return false;}
                });
                var legacy=Task.Run(()=>{begin.Wait(TimeSpan.FromSeconds(5));ObsidianNotes.SetVault(a,file);});
                begin.Set();Task.WaitAll(cas,legacy);
                Check(ObsidianNotes.ReadVaultSetting(file).Value==a&&File.ReadAllText(file)==a,
                    "shared legacy writer can follow valid CAS, but stale CAS cannot overwrite a prior changed legacy value");
            }

            var locked=ObsidianNotes.ReadVaultSetting(file);
            byte[] original=File.ReadAllBytes(file);
            using(var denyRead=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                Check(StorageFails(()=>ObsidianNotes.ReadVaultSetting(file))&&
                    StorageFails(()=>ObsidianNotes.SaveVaultIfUnchanged(locked,c)),
                    "inaccessible sidecar is an error, never empty");
            }
            Check(File.ReadAllBytes(file).SequenceEqual(original),"read/compare failure leaves old bytes unchanged");
            // Shared read permits strict CAS read; deny replacement to force
            // actual atomic temp/move failure after successful comparison.
            using(var denyReplace=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Check(ObsidianNotes.ReadVaultSetting(file).Value==locked.Value&&
                    StorageFails(()=>ObsidianNotes.SaveVaultIfUnchanged(locked,c)),
                    "actual replacement failure after comparison is reported, not success");
                Check(File.ReadAllBytes(file).SequenceEqual(original),"failed atomic replacement preserves old sidecar");
            }
            Check(!Directory.EnumerateFiles(parent,"*.tmp").Any(),"failed write cleaned its owned temp");
            var retried=ObsidianNotes.SaveVaultIfUnchanged(locked,c);
            Check(retried.Value==c&&File.ReadAllText(file)==c&&!Directory.Exists(c),"same untouched baseline can retry successfully");

            byte[] malformed=[0xEF,0xBB,0xBF,0xFF,0xFE];
            File.WriteAllBytes(file,malformed);
            Check(Throws<InvalidDataException>(()=>ObsidianNotes.ReadVaultSetting(file))&&
                Throws<InvalidDataException>(()=>ObsidianNotes.SaveVaultIfUnchanged(retried,a))&&
                Throws<InvalidDataException>(()=>ObsidianNotes.SetVault(a,file))&&File.ReadAllBytes(file).SequenceEqual(malformed),
                "invalid encoding rejects read/CAS/legacy writer without silent repair");
            File.WriteAllBytes(file,new byte[256*1024+1]);
            Check(Throws<InvalidDataException>(()=>ObsidianNotes.ReadVaultSetting(file))&&
                new FileInfo(file).Length==256*1024+1,"oversized sidecar rejects bounded read without truncation");
            File.WriteAllText(file,a+"\r\n",new UnicodeEncoding(false,true,true));
            var unicode=ObsidianNotes.ReadVaultSetting(file);
            Check(unicode.Value==a&&unicode.Present,"valid legacy UTF-16 BOM read without changing source");

            byte[] unicodeBytes=File.ReadAllBytes(file);
            foreach(string invalid in new[]{@"relative\vault","C:relative",@"\root-relative",@"\\.\C:\vault",@"\\?\GLOBALROOT\Device\Volume",@"C:\vault:stream",@"\\server", @"\\server\..\vault","C:\\bad\nname","C:\\invalid*folder"})
            {
                Check(Throws<ArgumentException>(()=>ObsidianNotes.SaveVaultIfUnchanged(unicode,invalid))&&
                    File.ReadAllBytes(file).SequenceEqual(unicodeBytes),"invalid lexical path refuses sidecar mutation");
            }
            Check(Throws<ArgumentException>(()=>ObsidianNotes.SaveVaultIfUnchanged(unicode,a+"\uD800"))&&File.ReadAllBytes(file).SequenceEqual(unicodeBytes),
                "unpaired Unicode path surrogate cannot be silently replaced or saved");
            const string unc=@"\\synthetic-host.invalid\share\Vault";
            var network=ObsidianNotes.SaveVaultIfUnchanged(unicode,unc);
            Check(network.Value==unc&&File.ReadAllText(file)==unc,"ordinary UNC path retained lexically without probing target");
            string obstructed=Path.Combine(root.FullName,"parent-is-file");
            File.WriteAllText(obstructed,"fixture only");
            Check(StorageFails(()=>ObsidianNotes.ReadVaultSetting(Path.Combine(obstructed,"obsidian-vault.txt")))&&
                File.ReadAllText(obstructed)=="fixture only","invalid parent is unavailable, not missing setting");

            // Only synthetic fixture storage was touched, never actual Notes.
            Check(!Directory.Exists(a)&&!Directory.Exists(b)&&!Directory.Exists(c)&&
                root.GetFiles("*.md",SearchOption.AllDirectories).Length==0&&
                root.GetFiles("notes.json",SearchOption.AllDirectories).Length==0&&
                !Directory.EnumerateFiles(parent,"*.tmp").Any(),"no vault folders, note files, or leaked temporary sidecars created");
        }
        finally{root.Delete(true);}
        Console.WriteLine($"Vault setting CAS: {checks} checks passed");
    }
}