using System.Diagnostics;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using WinNotch.Integration.Connect;

static class Program
{
    static int checks;
    static readonly byte[] Data=[1,4,9,16,25];
    static readonly SecurityIdentifier Network=new(WellKnownSidType.NetworkSid,null);
    static readonly SecurityIdentifier Everyone=new(WellKnownSidType.WorldSid,null);
    static SecurityIdentifier Owner()=>WindowsIdentity.GetCurrent().User??throw new InvalidOperationException();
    static void Check(bool ok,string message){checks++;if(!ok)throw new Exception(message);}
    static bool Refused(Action action)
    {
        try{action();return false;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException or System.ComponentModel.Win32Exception){return true;}
    }

    static DirectorySecurity Acl(FileSystemRights? extra=null,bool inheritableOnly=false)
    {
        var acl=new DirectorySecurity();acl.SetOwner(Owner());acl.SetAccessRuleProtection(true,false);
        const InheritanceFlags inherit=InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit;
        acl.AddAccessRule(new FileSystemAccessRule(Network,FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Deny));
        acl.AddAccessRule(new FileSystemAccessRule(Owner(),FileSystemRights.FullControl,inherit,PropagationFlags.None,AccessControlType.Allow));
        if(extra.HasValue)acl.AddAccessRule(new FileSystemAccessRule(Everyone,extra.Value,
            inheritableOnly?inherit:InheritanceFlags.None,
            inheritableOnly?PropagationFlags.InheritOnly:PropagationFlags.None,AccessControlType.Allow));
        return acl;
    }
    static DirectorySecurity OuterAcl(FileSystemRights rights)
    {
        var acl=Acl();
        acl.AddAccessRule(new FileSystemAccessRule(Everyone,rights,
            InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        return acl;
    }
    static void PrivateDir(string path)=>new DirectoryInfo(path).Create(Acl());
    static void PrivateFile(string path,byte[] content)
    {
        var acl=new FileSecurity();acl.SetOwner(Owner());acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new FileSystemAccessRule(Network,FileSystemRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new FileSystemAccessRule(Owner(),FileSystemRights.FullControl,AccessControlType.Allow));
        using var output=new FileInfo(path).Create(FileMode.CreateNew,FileSystemRights.FullControl,FileShare.None,4096,FileOptions.None,acl);
        output.Write(content);
    }

    static void ExactAcl(string path,bool directory)
    {
        FileSystemSecurity acl=directory?new DirectoryInfo(path).GetAccessControl():new FileInfo(path).GetAccessControl();
        var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        Check(Owner().Equals(acl.GetOwner(typeof(SecurityIdentifier)))&&acl.AreAccessRulesProtected&&rules.Length==2&&
              rules.Count(x=>x.IdentityReference.Equals(Owner())&&x.AccessControlType==AccessControlType.Allow)==1&&
              rules.Count(x=>x.IdentityReference.Equals(Network)&&x.AccessControlType==AccessControlType.Deny)==1,
              "owner-only protected exact staging ACL");
        Check((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"no staged reparse");
    }
    static bool MakeJunction(string link,string target)
    {
        try{Directory.CreateSymbolicLink(link,target);return (File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            // Developer-mode symlink may be unavailable. A directory junction is still
            // an actual reparse point; create only within the unique synthetic fixture.
            var psi=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"cmd.exe"))
                {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            psi.ArgumentList.Add("/d");psi.ArgumentList.Add("/c");psi.ArgumentList.Add("mklink");psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(link);psi.ArgumentList.Add(target);
            using var child=Process.Start(psi)??throw new InvalidOperationException();
            child.StandardOutput.ReadToEnd();child.StandardError.ReadToEnd();
            return child.WaitForExit(5000)&&child.ExitCode==0&&Directory.Exists(link)&&
                   (File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0;
        }
    }

    static void Main()
    {
        // Only a fresh synthetic fixture; never launch a real helper or manipulate a product package.
        string fixture=HelperPackageManifest.CreateProtectedStagingParent(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string source=Path.Combine(fixture,"source"),nested=Path.Combine(source,"resources"),manifest=Path.Combine(fixture,"source.manifest.json"),
            parent=Path.Combine(fixture,"private-parent"),unsafeParent=Path.Combine(fixture,"shared-parent"),
            ancestor=Path.Combine(fixture,"ancestor"),protectedChild=Path.Combine(ancestor,"protected"),link=Path.Combine(fixture,"reparse");
        Directory.CreateDirectory(nested);
        PrivateDir(parent);PrivateDir(unsafeParent);PrivateDir(ancestor);PrivateDir(protectedChild);
        try
        {
            string srcExe=Path.Combine(source,"WinNotch.Connect.Helper.exe"),
                srcDll=Path.Combine(source,"WinNotch.Connect.Helper.dll"),srcData=Path.Combine(nested,"synthetic.bin");
            File.WriteAllBytes(srcExe,[77,90,1,2,3]); // intentionally non-executable synthetic bytes
            File.Copy(Assembly.GetExecutingAssembly().Location,srcDll);
            File.WriteAllBytes(srcData,Data);
            string version=FileVersionInfo.GetVersionInfo(srcDll).ProductVersion??throw new Exception("fixture version");
            byte[] raw=HelperPackageManifest.BuildProofManifest(source,version);
            File.WriteAllBytes(manifest,raw);string digest=Convert.ToHexString(SHA256.HashData(raw));
            var original=HelperPackageManifest.Verify(source,manifest,digest,version);
            Check(original.Root==source&&original.StageRoot==null,"verified source is not staged");
            // Only the explicit outer candidate namespace may tolerate one benign read/traverse ACE.
            HelperPackageManifest.ValidateCandidateContainerAcl(OuterAcl(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize),Owner());
            Check(true,"observed extra outer read/traverse ACE passes pure policy");
            foreach(var right in new[]{FileSystemRights.WriteData,FileSystemRights.AppendData,FileSystemRights.Delete,
                FileSystemRights.DeleteSubdirectoriesAndFiles,FileSystemRights.ChangePermissions,FileSystemRights.TakeOwnership,
                FileSystemRights.WriteAttributes,FileSystemRights.WriteExtendedAttributes})
                Check(Refused(()=>HelperPackageManifest.ValidateCandidateContainerAcl(OuterAcl(right),Owner())),"outer additional mutation right denied: "+right);
            Check(Refused(()=>HelperPackageManifest.ValidateCandidateContainerAcl(Acl(FileSystemRights.ReadData,true),Owner())),
                "outer unexpected inheritance-only ACE denied");
            var noNetwork=Acl();
            noNetwork.RemoveAccessRuleSpecific(new FileSystemAccessRule(Network,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Deny));
            Check(Refused(()=>HelperPackageManifest.ValidateCandidateContainerAcl(noNetwork,Owner())),"outer missing NETWORK deny rejected");
            var wrongOwner=Acl();wrongOwner.SetOwner(Everyone);
            Check(Refused(()=>HelperPackageManifest.ValidateCandidateContainerAcl(wrongOwner,Owner())),"outer foreign owner rejected");
            foreach(int generic in new[]{unchecked((int)0x40000000),unchecked((int)0x10000000)})
            {
                var rawAcl=Acl();var desc=new RawSecurityDescriptor(rawAcl.GetSecurityDescriptorBinaryForm(),0);
                desc.DiscretionaryAcl!.InsertAce(desc.DiscretionaryAcl.Count,new CommonAce(AceFlags.ContainerInherit|AceFlags.ObjectInherit,
                    AceQualifier.AccessAllowed,generic,Everyone,false,null));
                byte[] blob=new byte[desc.BinaryLength];desc.GetBinaryForm(blob,0);
                rawAcl.SetSecurityDescriptorBinaryForm(blob);
                Check(Refused(()=>HelperPackageManifest.ValidateCandidateContainerAcl(rawAcl,Owner())),"outer raw generic write/all denied");
            }
            var twoExtras=OuterAcl(FileSystemRights.ReadAndExecute);
            twoExtras.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid,null),
                FileSystemRights.ReadAndExecute,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            Check(Refused(()=>HelperPackageManifest.ValidateCandidateContainerAcl(twoExtras,Owner())),"more than one outer extra ACE denied");
            string outer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"wnc-candidate-"+Guid.NewGuid().ToString("N"));
            PrivateDir(outer);
            var benignAcl=OuterAcl(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize);
            new DirectoryInfo(outer).SetAccessControl(benignAcl); // synthetic owned fixture only
            HelperPackageManifest.ValidateCandidateContainer(outer);
            var outerStage=HelperPackageManifest.StageVerified(original,outer);
            ExactAcl(outerStage.StageRoot!,true);ExactAcl(outerStage.Root,true);ExactAcl(outerStage.Exe,false);
            var childAcl=OuterAcl(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize);
            new DirectoryInfo(outerStage.StageRoot!).SetAccessControl(childAcl);
            Check(!HelperPackageManifest.CleanupStaged(outerStage)&&File.Exists(outerStage.Exe),
                "identical added read ACE on child remains strict refusal");
            new DirectoryInfo(outerStage.StageRoot!).SetAccessControl(Acl());
            Check(HelperPackageManifest.CleanupStaged(outerStage)&&!Directory.Exists(outerStage.StageRoot),"benign outer ACE permits exact child cleanup");
            HelperPackageManifest.ValidateCandidateContainer(outer);
            Directory.Delete(outer,false);
            Check(!HelperPackageManifest.CleanupStaged(original),"source cleanup denied");

            Check(!HelperPackageManifest.CleanupProtectedStagingParent(fixture),"nonempty owned parent preserved");
            Check(!HelperPackageManifest.CleanupProtectedStagingParent(parent),"unowned protected parent not adopted");
            var first=HelperPackageManifest.StageVerified(original,parent);
            Check(first.Root!=source&&first.StageRoot!=null&&first.Exe==Path.Combine(first.Root,"WinNotch.Connect.Helper.exe")&&
                  first.ManifestPath==Path.Combine(first.StageRoot!,"package.manifest.json"),"staged path not source");
            Check(Path.GetDirectoryName(first.StageRoot)==parent&&first.StageRoot!.StartsWith(parent+Path.DirectorySeparatorChar,StringComparison.Ordinal),"exact staging parent");
            Check(HelperPackageManifest.Verify(first.Root,first.ManifestPath,digest,version).Version==version,"staged full manifest verifies");
            ExactAcl(first.StageRoot!,true);ExactAcl(first.Root,true);ExactAcl(Path.Combine(first.Root,"resources"),true);
            ExactAcl(first.Exe,false);ExactAcl(Path.Combine(first.Root,"WinNotch.Connect.Helper.dll"),false);
            ExactAcl(Path.Combine(first.Root,"resources","synthetic.bin"),false);ExactAcl(first.ManifestPath,false);
            Check(File.ReadAllBytes(Path.Combine(first.Root,"resources","synthetic.bin")).SequenceEqual(Data),"dependency bytes copied");
            var second=HelperPackageManifest.StageVerified(original,parent);
            Check(first.StageRoot!=second.StageRoot,"unique private staging");
            Check(!HelperPackageManifest.CleanupStaged(first with{}),"forged record has no parent-owned handle");
            Check(HelperPackageManifest.CleanupStaged(second)&&!Directory.Exists(second.StageRoot),"second exact stage cleanup");
            Check(!HelperPackageManifest.CleanupStaged(second),"cleanup does not adopt absent stage");
            Check(File.Exists(srcExe)&&File.Exists(srcDll)&&File.Exists(srcData),"source preserved");
            // Model a runtime/AV holding the first pinned object after exact process exit.
            // A read-sharing handle allows full hash verification but refuses deletion.
            var lockStage=HelperPackageManifest.StageVerified(original,parent);
            using(var held=new FileStream(Path.Combine(lockStage.Root,"WinNotch.Connect.Helper.dll"),FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Check(HelperPackageManifest.TryCleanupStaged(lockStage)==HelperPackageManifest.StageCleanupOutcome.LockedBeforeMutation,
                    "first exact deletion sharing violation is retryable before mutation");
                Check(Directory.GetFiles(lockStage.Root,"*",SearchOption.AllDirectories).Length==3&&File.Exists(lockStage.ManifestPath),
                    "transient lock before deletion preserves entire stage");
                var release=Task.Run(async()=>{await Task.Delay(350);held.Dispose();});
                Check(HelperPackageManifest.CleanupStagedAfterExitAsync(lockStage).GetAwaiter().GetResult()==HelperPackageManifest.StageCleanupOutcome.Removed&&
                    !Directory.Exists(lockStage.StageRoot),"bounded exact retry after transient lock release removes package");
                release.GetAwaiter().GetResult();
            }
            var hashLocked=HelperPackageManifest.StageVerified(original,parent);
            using(var held=new FileStream(hashLocked.Exe,FileMode.Open,FileAccess.Read,FileShare.None))
            {
                Check(HelperPackageManifest.TryCleanupStaged(hashLocked)==HelperPackageManifest.StageCleanupOutcome.LockedBeforeMutation,
                    "preflight read sharing violation is retryable before mutation");
                Check(Directory.GetFiles(hashLocked.Root,"*",SearchOption.AllDirectories).Length==3,"preflight sharing violation does not delete");
            }
            Check(HelperPackageManifest.CleanupStaged(hashLocked)&&!Directory.Exists(hashLocked.StageRoot),"preflight lock release exact cleanup");

            string stagedData=Path.Combine(first.Root,"resources","synthetic.bin");
            File.WriteAllBytes(stagedData,[99]);
            Check(!HelperPackageManifest.CleanupStaged(first)&&File.Exists(first.Exe),"tampered hash preserves stage");
            File.WriteAllBytes(stagedData,Data);
            string extra=Path.Combine(first.Root,"extra.dll");
            File.WriteAllBytes(extra,[7]);
            Check(!HelperPackageManifest.CleanupStaged(first)&&File.Exists(extra),"extra dependency preserves stage");
            File.Delete(extra);
            string wrapperExtra=Path.Combine(first.StageRoot!,"extra");
            File.WriteAllBytes(wrapperExtra,[7]);
            Check(!HelperPackageManifest.CleanupStaged(first)&&File.Exists(wrapperExtra),"extra wrapper member preserves stage");
            File.Delete(wrapperExtra);

            // Replace one file with identical bytes and identical private ACL. Full manifest
            // alone would pass; the actual file identity must also be original.
            string saved=Path.Combine(fixture,"saved-original");
            File.Move(stagedData,saved);PrivateFile(stagedData,Data);
            Check(HelperPackageManifest.Verify(first.Root,first.ManifestPath,digest,version).Version==version,"same-byte replacement passes hash only");
            Check(!HelperPackageManifest.CleanupStaged(first)&&File.Exists(stagedData),"same-byte foreign object identity rejected");
            File.Delete(stagedData);File.Move(saved,stagedData);
            // Change a staged file ACL without changing bytes.
            var badAcl=new FileInfo(stagedData).GetAccessControl();
            var added=new FileSystemAccessRule(Everyone,FileSystemRights.ReadData,AccessControlType.Allow);
            badAcl.AddAccessRule(added);new FileInfo(stagedData).SetAccessControl(badAcl);
            Check(!HelperPackageManifest.CleanupStaged(first)&&File.Exists(stagedData),"unexpected ACL preserves stage");
            badAcl.RemoveAccessRuleSpecific(added);new FileInfo(stagedData).SetAccessControl(badAcl);
            Check(HelperPackageManifest.CleanupStaged(first)&&!Directory.Exists(first.StageRoot),"restored original exact stage cleanup");
            Check(!Directory.EnumerateFileSystemEntries(parent).Any(),"parent empty after exact cleanup");

            // Tampering after the source Verify does not become staged.
            File.WriteAllBytes(srcData,[11]);
            Check(Refused(()=>HelperPackageManifest.StageVerified(original,parent)),"source tamper denied");
            File.WriteAllBytes(srcData,Data);
            extra=Path.Combine(source,"evil.dll");File.WriteAllBytes(extra,[3]);
            Check(Refused(()=>HelperPackageManifest.StageVerified(original,parent)),"source extra denied");
            File.Delete(extra);
            Check(!Directory.EnumerateFileSystemEntries(parent).Any(),"failed source staging did not create package");

            new DirectoryInfo(unsafeParent).SetAccessControl(Acl(FileSystemRights.ReadAndExecute));
            Check(Refused(()=>HelperPackageManifest.StageVerified(original,unsafeParent)),"shared leaf rejected");
            new DirectoryInfo(unsafeParent).SetAccessControl(Acl());
            new DirectoryInfo(ancestor).SetAccessControl(Acl(FileSystemRights.DeleteSubdirectoriesAndFiles));
            Check(Refused(()=>HelperPackageManifest.StageVerified(original,protectedChild)),"ancestor delete-child rejected");
            new DirectoryInfo(ancestor).SetAccessControl(Acl(FileSystemRights.ChangePermissions));
            Check(Refused(()=>HelperPackageManifest.StageVerified(original,protectedChild)),"ancestor write-DACL rejected");
            new DirectoryInfo(ancestor).SetAccessControl(Acl(FileSystemRights.DeleteSubdirectoriesAndFiles,true));
            var inheritOnly=HelperPackageManifest.StageVerified(original,protectedChild);
            Check(HelperPackageManifest.CleanupStaged(inheritOnly),"ancestor inheritable-only ACE not effective");
            new DirectoryInfo(ancestor).SetAccessControl(Acl());

            // Actual reparse test points only to another empty directory we own.
            Check(MakeJunction(link,parent),"created synthetic reparse directory");
            Check(Refused(()=>HelperPackageManifest.StageVerified(original,link)),"reparse protected parent rejected");
            Directory.Delete(link,false);
            string reparseSource=Path.Combine(source,"link");
            Check(MakeJunction(reparseSource,parent),"created synthetic package reparse");
            Check(Refused(()=>HelperPackageManifest.StageVerified(original,parent)),"source reparse rejected");
            Directory.Delete(reparseSource,false);
            Check(File.Exists(srcExe)&&File.Exists(srcDll)&&File.Exists(srcData),"source intact");

            File.Delete(srcData);File.Delete(srcDll);File.Delete(srcExe);
            Directory.Delete(nested,false);Directory.Delete(source,false);File.Delete(manifest);
            Directory.Delete(protectedChild,false);Directory.Delete(ancestor,false);Directory.Delete(unsafeParent,false);
            Directory.Delete(parent,false);
            Check(HelperPackageManifest.CleanupProtectedStagingParent(fixture)&&!Directory.Exists(fixture),"owned fixture parent cleanup");
            Check(!HelperPackageManifest.CleanupProtectedStagingParent(fixture),"parent not adopted twice");
            Console.WriteLine($"PASS {checks} synthetic protected helper staging checks; no executable launched, no production package touched.");
        }
        finally
        {
            // A failed fixture is preserved for diagnosis, never recursively deleted.
            if(Directory.Exists(fixture))Console.Error.WriteLine("Synthetic fixture preserved: "+fixture);
        }
    }
}