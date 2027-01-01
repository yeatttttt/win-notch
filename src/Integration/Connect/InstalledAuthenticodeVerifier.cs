using System;
using System.IO;
using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinNotch.Integration.Connect;

// Read-only Authenticode verification for the exact installed, independently pinned
// executable/assembly. No signing, elevation, certificate import, online retrieval,
// installer or launch. InstalledHelperTrust must first establish protected ancestry.
internal static class InstalledAuthenticodeVerifier
{
    internal sealed record Request(string Path,long Bytes,string FileSha256,string PublisherCertificateSha256);
    internal sealed record Evidence(int Status,int CloseStatus,uint VerifiedIndex,uint SecondarySignatures,bool RequestedPrimary,bool UniqueSigner,
        uint SignerError,uint ChainError,uint LeafError,bool TestCertificate,bool EmbeddedSignature,string? DigestOid,byte[]? SignerDer);
    const long MaxFileBytes=192L*1024*1024;
    const int MaxSignerDer=64*1024;
    internal static bool Verify(Request request)
    {
        if(request==null||RuntimeInformation.ProcessArchitecture!=Architecture.X64)return false;
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WinNotch","Connect","payload");
        if(request.Path!=Path.Combine(root,"WinNotch.Connect.Helper.exe")&&request.Path!=Path.Combine(root,"WinNotch.Connect.Helper.dll"))return false;
        return VerifyCore(request,PlatformVerify);
    }

    static bool VerifyCore(Request request,Func<string,FileStream,Evidence> platform)
    {
        if(request==null||request.Bytes<=0||request.Bytes>MaxFileBytes||!Digest(request.FileSha256)||!Digest(request.PublisherCertificateSha256))return false;
        try
        {
            // FileShare.Read excludes writers/replacement/delete for the entire verification.
            ValidatePath(request.Path);
            using var held=new FileStream(request.Path,FileMode.Open,FileAccess.Read,FileShare.Read,64*1024,FileOptions.SequentialScan);
            var identity=ExactIdentity(held.SafeFileHandle,request.Path);
            if(!MatchesBytes(held,request))return false;
            var result=platform(request.Path,held);
            if(!Accept(result,request.PublisherCertificateSha256)||!MatchesBytes(held,request)||ExactIdentity(held.SafeFileHandle,request.Path)!=identity)return false;
            // Re-open this exact pathname while holding the authenticated object. Do not
            // return a trust decision for a changed path, even if its old handle is valid.
            ValidatePath(request.Path);
            using var current=new FileStream(request.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
            return ExactIdentity(current.SafeFileHandle,request.Path)==identity;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or
            ArgumentException or NotSupportedException or InvalidOperationException or System.ComponentModel.Win32Exception or
            System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {return false;}
    }
    static bool Digest(string? value)=>value?.Length==64&&value.All(Uri.IsHexDigit);
    static bool MatchesBytes(FileStream file,Request expected)
    {
        if(file.Length!=expected.Bytes)return false;
        file.Position=0;byte[] actual=SHA256.HashData(file);
        return file.Length==expected.Bytes&&file.Position==expected.Bytes&&CryptographicOperations.FixedTimeEquals(actual,Convert.FromHexString(expected.FileSha256));
    }
    static bool Accept(Evidence? evidence,string publisherPin)
    {
        if(evidence==null||!Digest(publisherPin)||evidence.Status!=0||evidence.CloseStatus!=0||evidence.VerifiedIndex!=0||
           evidence.SecondarySignatures!=0||!evidence.RequestedPrimary||!evidence.UniqueSigner||evidence.SignerError!=0||evidence.ChainError!=0||evidence.LeafError!=0||evidence.TestCertificate||!evidence.EmbeddedSignature||
           evidence.DigestOid is not("2.16.840.1.101.3.4.2.1" or "2.16.840.1.101.3.4.2.2" or "2.16.840.1.101.3.4.2.3")||
           evidence.SignerDer is not{Length:>0 and <=MaxSignerDer} der||
           !CryptographicOperations.FixedTimeEquals(SHA256.HashData(der),Convert.FromHexString(publisherPin)))return false;
        try
        {
            using var cert=X509CertificateLoader.LoadCertificate(der);
            var eku=cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
            if(eku.Length!=1||!eku[0].EnhancedKeyUsages.Cast<Oid>().Any(o=>o.Value=="1.3.6.1.5.5.7.3.3"))return false;
            var ku=cert.Extensions.OfType<X509KeyUsageExtension>().ToArray();
            if(ku.Length>1||ku.Length==1&&(ku[0].KeyUsages&X509KeyUsageFlags.DigitalSignature)==0||
               cert.Extensions.OfType<X509BasicConstraintsExtension>().Any(b=>b.CertificateAuthority))return false;
            using var rsa=cert.GetRSAPublicKey();if(rsa!=null)return rsa.KeySize is >=2048 and <=8192;
            using var ec=cert.GetECDsaPublicKey();return ec!=null&&ec.KeySize is 256 or 384 or 521;
            // Certificate time is the platform Authenticode verification time (which may
            // be a validated timestamp), never a blindly accepted local expiration override.
        }
        catch(CryptographicException){return false;}
    }
    static void ValidatePath(string path)
    {
        if(string.IsNullOrEmpty(path)||path.Length is <4 or >1024||path[1]!=':'||!Path.IsPathFullyQualified(path)||Path.GetFullPath(path)!=path||
           path.Contains('/')||path.AsSpan(2).Contains(':')||path.EndsWith('.')||path.EndsWith(' ')||
           !string.Equals(Path.GetExtension(path),".exe",StringComparison.OrdinalIgnoreCase)&&!string.Equals(Path.GetExtension(path),".dll",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("unsafe Authenticode path");
        var stack=new System.Collections.Generic.Stack<string>();
        for(string? p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))stack.Push(p);
        while(stack.Count>0)
        {
            var parent=stack.Pop();if(parent.EndsWith('.')||parent.EndsWith(' ')||(File.GetAttributes(parent)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new InvalidDataException("unsafe Authenticode ancestor");
        }
        if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new InvalidDataException("unsafe Authenticode file");
    }
    [StructLayout(LayoutKind.Sequential)] readonly record struct FileIdentity(ulong VolumeSerial,ulong IdLow,ulong IdHigh);
    [StructLayout(LayoutKind.Sequential)] struct AttributeTag{internal uint Attributes,Tag;}
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out FileIdentity value,uint size);
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out AttributeTag value,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder name,uint size,uint flags);
    static FileIdentity ExactIdentity(SafeFileHandle h,string path)
    {
        if(!GetFileInformationByHandleEx(h,9,out AttributeTag tag,(uint)Marshal.SizeOf<AttributeTag>())||
           (tag.Attributes&(uint)(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||
           !GetFileInformationByHandleEx(h,18,out FileIdentity id,(uint)Marshal.SizeOf<FileIdentity>())||id.IdLow==0&&id.IdHigh==0)
            throw new IOException("Authenticode object identity unavailable");
        var final=new StringBuilder(2048);uint length=GetFinalPathNameByHandleW(h,final,(uint)final.Capacity,0);
        if(length==0||length>=final.Capacity||!string.Equals(final.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Authenticode final path mismatch");
        return id;
    }

    // Microsoft WinVerifyTrust/Wintrust.h. Use GENERIC_VERIFY_V2 only; no UI,
    // no catalog fallback, no hash-only/policy bypass, no URL retrieval. Both
    // platform result and actual signer-chain status must be clean.
    [StructLayout(LayoutKind.Sequential)] struct FileInfoNative
    {internal uint Size;internal IntPtr Path,File,KnownSubject;}
    [StructLayout(LayoutKind.Sequential)] struct SignatureSettings
    {internal uint Size,Index,Flags,Secondary,Verified;internal IntPtr StrongPolicy;}
    [StructLayout(LayoutKind.Sequential)] struct TrustData
    {
        internal uint Size;internal IntPtr PolicyCallback,SipClient;internal uint UI,Revocation,Choice;
        internal IntPtr FileInfo;internal uint StateAction;internal IntPtr StateData,Url;
        internal uint ProviderFlags,UIContext;internal IntPtr SignatureSettings;
    }
    [StructLayout(LayoutKind.Sequential)] struct Signer
    {
        internal uint Size;internal System.Runtime.InteropServices.ComTypes.FILETIME VerifyAsOf;internal uint ChainCount;
        internal IntPtr CertificateChain;internal uint Type;internal IntPtr SignerInfo;internal uint Error,CounterCount;
        internal IntPtr CounterSigners,ChainContext;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProviderCertPrefix
    {
        internal uint Size;internal IntPtr Certificate;internal int Commercial,TrustedRoot,SelfSigned,TestCertificate;
        internal uint RevokedReason,Confidence,Error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ChainPrefix{internal uint Size,Error,Info,Count;internal IntPtr Chains;}
    [StructLayout(LayoutKind.Sequential)] struct Blob{internal uint Size;internal IntPtr Data;}
    [StructLayout(LayoutKind.Sequential)] struct Algorithm{internal IntPtr Oid;internal Blob Parameters;}
    [StructLayout(LayoutKind.Sequential)] struct SignerInfoPrefix{internal uint Version;internal Blob Issuer,Serial;internal Algorithm Hash;}
    [StructLayout(LayoutKind.Sequential)] struct CertContext{internal uint Encoding;internal IntPtr Der;internal uint DerSize;internal IntPtr Info,Store;}
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern int WinVerifyTrust(IntPtr hwnd,ref Guid action,ref TrustData data);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data,uint index,[MarshalAs(UnmanagedType.Bool)]bool counter,uint counterIndex);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,uint index);
    static string? ReadOid(IntPtr oid)
    {
        if(oid==IntPtr.Zero)return null;var value=new StringBuilder();
        for(int i=0;i<64;i++){byte c=Marshal.ReadByte(oid,i);if(c==0)return value.ToString();if(c!=(byte)'.'&&(c<(byte)'0'||c>(byte)'9'))return null;value.Append((char)c);}
        return null;
    }
    static bool Sized<T>(IntPtr p) where T:struct=>p!=IntPtr.Zero&&(uint)Marshal.ReadInt32(p)>=(uint)Marshal.SizeOf<T>();
    static bool HasSingleEmbeddedSignature(FileStream held)
    {
        // PE security directory is a file offset, not a loaded RVA. Reject catalog-only
        // files, multiple WIN_CERTIFICATE records or malformed/unsupported entries.
        try
        {
            held.Position=0;using var pe=new PEReader(held,PEStreamOptions.LeaveOpen);
            var table=pe.PEHeaders.PEHeader?.CertificateTableDirectory;
            if(table==null||table.Value.RelativeVirtualAddress<=0||table.Value.Size<8||table.Value.RelativeVirtualAddress%8!=0||
               (long)table.Value.RelativeVirtualAddress+table.Value.Size>held.Length)return false;
            held.Position=table.Value.RelativeVirtualAddress;Span<byte> header=stackalloc byte[8];held.ReadExactly(header);
            uint length=BinaryPrimitives.ReadUInt32LittleEndian(header);
            return length>8&&length<=table.Value.Size&&((long)length+7)/8*8==table.Value.Size&&
                BinaryPrimitives.ReadUInt16LittleEndian(header[4..])==0x0200&&BinaryPrimitives.ReadUInt16LittleEndian(header[6..])==2;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or BadImageFormatException or ArgumentException or InvalidOperationException){return false;}
        finally{held.Position=0;}
    }
    static Evidence PlatformVerify(string path,FileStream held)=>PlatformVerify(path,held,false,false);
    static Evidence PlatformVerify(string path,FileStream held,bool diagnosticIndex,bool specificOnly)
    {
        if(RuntimeInformation.ProcessArchitecture!=Architecture.X64)throw new PlatformNotSupportedException();
        bool embedded=HasSingleEmbeddedSignature(held);
        var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        IntPtr text=IntPtr.Zero,filePtr=IntPtr.Zero,sigPtr=IntPtr.Zero;bool added=false,verifyCalled=false;
        var data=new TrustData();int status=int.MinValue,closed=int.MinValue;
        uint verified=uint.MaxValue,secondary=uint.MaxValue,signerError=uint.MaxValue,chainError=uint.MaxValue,leafError=uint.MaxValue;
        bool requestedPrimary=false,unique=false,test=true;string? oid=null;byte[]? der=null;
        try
        {
            held.SafeFileHandle.DangerousAddRef(ref added);
            text=Marshal.StringToHGlobalUni(path);filePtr=Marshal.AllocHGlobal(Marshal.SizeOf<FileInfoNative>());sigPtr=Marshal.AllocHGlobal(Marshal.SizeOf<SignatureSettings>());
            Marshal.StructureToPtr(new FileInfoNative{Size=(uint)Marshal.SizeOf<FileInfoNative>(),Path=text,File=held.SafeFileHandle.DangerousGetHandle()},filePtr,false);
            // Verify primary index 0 explicitly and count secondary signatures. Unknown or
            // multiple signatures are refused instead of choosing a different signer.
            Marshal.StructureToPtr(new SignatureSettings{Size=(uint)Marshal.SizeOf<SignatureSettings>(),Index=0,Flags=specificOnly?1u:3u,Secondary=specificOnly?0u:uint.MaxValue,Verified=uint.MaxValue},sigPtr,false);
            data=new TrustData{Size=(uint)Marshal.SizeOf<TrustData>(),UI=2,Revocation=1,Choice=1,FileInfo=filePtr,StateAction=1,
                ProviderFlags=0x80|0x1000|0x2000,SignatureSettings=sigPtr};
            verifyCalled=true;status=WinVerifyTrust(new IntPtr(-1),ref action,ref data);
            var sig=Marshal.PtrToStructure<SignatureSettings>(sigPtr);verified=sig.Verified;secondary=sig.Secondary;
            requestedPrimary=sig.Index==0&&(sig.Flags&(specificOnly?1u:3u))==(specificOnly?1u:3u);
            // Microsoft sample explicitly requests index 0 and obtains the count. Some
            // providers leave VerifiedIndex untouched for a sole embedded primary; preserve
            // that raw evidence and allow diagnostic signer extraction only, never Accept.
            if(status==0&&embedded&&requestedPrimary&&(verified==0||diagnosticIndex&&verified==uint.MaxValue)&&secondary==0&&data.StateData!=IntPtr.Zero)
            {
                IntPtr provider=WTHelperProvDataFromStateData(data.StateData);
                if(provider!=IntPtr.Zero)
                {
                    IntPtr signerPtr=WTHelperGetProvSignerFromChain(provider,0,false,0);
                    unique=Sized<Signer>(signerPtr)&&WTHelperGetProvSignerFromChain(provider,1,false,0)==IntPtr.Zero;
                    if(unique)
                    {
                        var signer=Marshal.PtrToStructure<Signer>(signerPtr);signerError=signer.Error;
                        if(signer.ChainCount is >0 and <=16&&signer.CertificateChain!=IntPtr.Zero&&(signer.Type&0x10)==0&&
                           signer.SignerInfo!=IntPtr.Zero&&Sized<ChainPrefix>(signer.ChainContext))
                        {
                            var chain=Marshal.PtrToStructure<ChainPrefix>(signer.ChainContext);chainError=chain.Error;
                            if(chain.Count is >0 and <=16&&chain.Chains!=IntPtr.Zero)
                            {
                                oid=ReadOid(Marshal.PtrToStructure<SignerInfoPrefix>(signer.SignerInfo).Hash.Oid);
                                IntPtr leafPtr=WTHelperGetProvCertFromChain(signerPtr,0);
                                if(Sized<ProviderCertPrefix>(leafPtr))
                                {
                                    var leaf=Marshal.PtrToStructure<ProviderCertPrefix>(leafPtr);leafError=leaf.Error;test=leaf.TestCertificate!=0||leaf.SelfSigned!=0;
                                    if(leaf.Certificate!=IntPtr.Zero)
                                    {
                                        var cert=Marshal.PtrToStructure<CertContext>(leaf.Certificate);
                                        if((cert.Encoding&1)!=0&&cert.Der!=IntPtr.Zero&&cert.DerSize is >0 and <=MaxSignerDer)
                                        {der=new byte[(int)cert.DerSize];Marshal.Copy(cert.Der,der,0,der.Length);}
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        finally
        {
            try{if(verifyCalled){data.StateAction=2;closed=WinVerifyTrust(new IntPtr(-1),ref action,ref data);}}
            finally
            {
                if(sigPtr!=IntPtr.Zero)Marshal.FreeHGlobal(sigPtr);if(filePtr!=IntPtr.Zero)Marshal.FreeHGlobal(filePtr);if(text!=IntPtr.Zero)Marshal.FreeHGlobal(text);
                if(added)held.SafeFileHandle.DangerousRelease();
            }
        }
        return new(status,closed,verified,secondary,requestedPrimary,unique,signerError,chainError,leafError,test,embedded,oid,der);
    }
#if CONNECT_INSTALLED_TRUST_TEST
    internal static bool VerifyForProof(Request request,Func<string,FileStream,Evidence> platform)=>VerifyCore(request,platform);
    internal static bool AcceptForProof(Evidence? evidence,string publisherPin)=>Accept(evidence,publisherPin);
    internal static Evidence NativeForSyntheticProof(string exactOwnedPath)
    {ValidatePath(exactOwnedPath);using var held=new FileStream(exactOwnedPath,FileMode.Open,FileAccess.Read,FileShare.Read);_=ExactIdentity(held.SafeFileHandle,exactOwnedPath);return PlatformVerify(exactOwnedPath,held);}
    // Exact read-only, opt-in public system ABI diagnostic. No production trust decision
    // or self-learned publisher pin; only numeric/platform extraction-status evidence.
    internal static Evidence[] ReadPublicFixtureForProof(bool sdk=false)
    {
        string path=sdk?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"source","win-notch",".tools","dotnet","dotnet.exe"):
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32","WindowsPowerShell","v1.0","powershell.exe");
        ValidatePath(path);using var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var id=ExactIdentity(held.SafeFileHandle,path);if(held.Length<=0||held.Length>MaxFileBytes)throw new InvalidDataException("public fixture bound");
        var first=PlatformVerify(path,held);
        // A second diagnostic-only explicit-primary call without the count flag may
        // populate the verified index. Its count is known zero from the first exact
        // held-file call; preserve raw index and never adopt this fixture as a pin.
        if(sdk&&first.Status==0&&first.CloseStatus==0&&first.EmbeddedSignature&&first.RequestedPrimary&&
           first.SecondarySignatures==0&&first.VerifiedIndex==uint.MaxValue)
        {
            var second=PlatformVerify(path,held,diagnosticIndex:true,specificOnly:true);
            if(ExactIdentity(held.SafeFileHandle,path)!=id)throw new IOException("public fixture changed");
            return [first,second];
        }
        return [first];
    }
#endif
}
