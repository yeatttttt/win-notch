using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Explicit read-only diagnostic, not a verifier or a source of production pins.
// Only the existing Microsoft SDK fixture is accepted. No file execution, trust
// changes, certificate import, online retrieval, release or product dependency.
static class Program
{
    const int MaxCms=1024*1024,MaxCert=64*1024;
    const uint SignerCount=5,SignerInfoParam=6,CertCount=11,CertParam=12,EncodedSigner=28;
    const uint Encoding=0x10001;
    [StructLayout(LayoutKind.Sequential)] struct FileInfoNative {internal uint Size;internal IntPtr Path,File,KnownSubject;}
    [StructLayout(LayoutKind.Sequential)] struct SignatureSettings {internal uint Size,Index,Flags,Secondary,Verified;internal IntPtr StrongPolicy;}
    [StructLayout(LayoutKind.Sequential)] struct TrustData
    {
        internal uint Size;internal IntPtr PolicyCallback,SipClient;internal uint UI,Revocation,Choice;
        internal IntPtr FileInfo;internal uint StateAction;internal IntPtr StateData,Url;
        internal uint ProviderFlags,UIContext;internal IntPtr SignatureSettings;
    }
    // Documented Windows SDK layouts; guarded by cbStruct before accessing.
    [StructLayout(LayoutKind.Sequential)] struct ProviderData
    {
        internal uint Size;internal IntPtr WintrustData;internal int OpenedFile;internal IntPtr Hwnd,Action,Provider;
        internal uint Error,RegSecurity,RegPolicy;internal IntPtr Functions;internal uint StepErrorCount;internal IntPtr StepErrors;
        internal uint StoreCount;internal IntPtr Stores;internal uint Encoding;internal IntPtr Message;
        internal uint SignerCount;internal IntPtr Signers;internal uint PrivateDataCount;internal IntPtr PrivateData;
        internal uint SubjectChoice;internal IntPtr Sip,Usage;internal int Recall;
        internal System.Runtime.InteropServices.ComTypes.FILETIME SystemTime;internal IntPtr CtlUsage;
        internal uint ProviderFlags,FinalError;internal IntPtr RequestUsage;internal uint TrustPubSettings,UIStateFlags;
        internal IntPtr SigState,SigSettings;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProviderSigState
    {
        internal uint Size;internal IntPtr SecondaryHandles,PrimaryHandle;internal int FirstAttempt,NoMore;
        internal uint SecondaryCount,CurrentIndex;internal int MultiSig;internal uint PolicySupport,AttemptCount;
        internal int CheckedSealing;internal IntPtr SealingSignature;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProviderSigner
    {
        internal uint Size;internal System.Runtime.InteropServices.ComTypes.FILETIME VerifyAsOf;internal uint ChainCount;
        internal IntPtr CertificateChain;internal uint Type;internal IntPtr SignerInfo;internal uint Error,CounterCount;
        internal IntPtr CounterSigners,ChainContext;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProviderCert
    {
        internal uint Size;internal IntPtr Certificate;internal int Commercial,TrustedRoot,SelfSigned,TestCertificate;
        internal uint RevokedReason,Confidence,Error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ChainPrefix {internal uint Size,Error,Info,Count;internal IntPtr Chains;}
    [StructLayout(LayoutKind.Sequential)] struct CertContext {internal uint Encoding;internal IntPtr Der;internal uint DerSize;internal IntPtr Info,Store;}
    [StructLayout(LayoutKind.Sequential)] struct Blob {internal uint Size;internal IntPtr Data;}
    [StructLayout(LayoutKind.Sequential)] struct Algorithm {internal IntPtr Oid;internal Blob Parameters;}
    [StructLayout(LayoutKind.Sequential)] struct Attributes {internal uint Count;internal IntPtr Entries;}
    [StructLayout(LayoutKind.Sequential)] struct Attribute {internal IntPtr Oid;internal uint Count;internal IntPtr Values;}
    [StructLayout(LayoutKind.Sequential)] struct CmsSigner
    {internal uint Version;internal Blob Issuer,Serial;internal Algorithm Hash,Encryption;internal Blob EncryptedHash;internal Attributes Auth,Unauth;}
    [StructLayout(LayoutKind.Sequential)] readonly record struct FileIdentity(ulong VolumeSerial,ulong IdLow,ulong IdHigh);
    [StructLayout(LayoutKind.Sequential)] struct AttributeTag {internal uint Attributes,Tag;}
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out FileIdentity value,uint size);
    [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out AttributeTag value,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder name,uint size,uint flags);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern int WinVerifyTrust(IntPtr hwnd,ref Guid action,ref TrustData data);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data,uint index,[MarshalAs(UnmanagedType.Bool)]bool counter,uint counterIndex);
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer,uint index);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)] static extern IntPtr CryptMsgOpenToDecode(uint encoding,uint flags,uint type,IntPtr provider,IntPtr recipient,IntPtr stream);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptMsgUpdate(IntPtr message,byte[] bytes,uint size,[MarshalAs(UnmanagedType.Bool)]bool final);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptMsgGetParam(IntPtr message,uint type,uint index,IntPtr data,ref uint size);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptMsgClose(IntPtr message);
    static void Require(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
    static bool Sized<T>(IntPtr p) where T:struct=>p!=IntPtr.Zero&&(uint)Marshal.ReadInt32(p)>=(uint)Marshal.SizeOf<T>();
    static FileIdentity Identity(FileStream f,string path)
    {
        var h=f.SafeFileHandle;
        Require(GetFileInformationByHandleEx(h,9,out AttributeTag tag,(uint)Marshal.SizeOf<AttributeTag>())&&
            (tag.Attributes&(uint)(FileAttributes.Directory|FileAttributes.ReparsePoint))==0,"file attributes not proved");
        Require(GetFileInformationByHandleEx(h,18,out FileIdentity id,(uint)Marshal.SizeOf<FileIdentity>())&&id.VolumeSerial!=0&&(id.IdLow!=0||id.IdHigh!=0),"file identity unavailable");
        var final=new StringBuilder(2048);uint length=GetFinalPathNameByHandleW(h,final,(uint)final.Capacity,0);
        Require(length>0&&length<final.Capacity&&string.Equals(final.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase),"exact held path mismatch");
        return id;
    }
    static void ValidatePath(string path)
    {
        Require(Path.IsPathFullyQualified(path)&&Path.GetFullPath(path)==path&&path[1]==':'&&!path.AsSpan(2).Contains(':'),"fixture path not canonical");
        for(string? p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))
            Require((File.GetAttributes(p)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==FileAttributes.Directory,"unsafe fixture ancestry");
        Require((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0,"unsafe fixture");
    }
    static byte[] Embedded(FileStream held)
    {
        held.Position=0;using var pe=new PEReader(held,PEStreamOptions.LeaveOpen);
        var table=pe.PEHeaders.PEHeader?.CertificateTableDirectory;
        Require(table!=null&&table.Value.RelativeVirtualAddress>0&&table.Value.RelativeVirtualAddress%8==0&&table.Value.Size>8&&
            table.Value.Size<=MaxCms&&((long)table.Value.RelativeVirtualAddress+table.Value.Size)<=held.Length,"certificate directory bound");
        var t=table!.Value;held.Position=t.RelativeVirtualAddress;Span<byte> header=stackalloc byte[8];held.ReadExactly(header);
        uint n=BinaryPrimitives.ReadUInt32LittleEndian(header);
        Require(n>8&&n<=t.Size&&((long)n+7)/8*8==t.Size&&BinaryPrimitives.ReadUInt16LittleEndian(header[4..])==0x0200&&
            BinaryPrimitives.ReadUInt16LittleEndian(header[6..])==2,"not one embedded PKCS#7 certificate record");
        var bytes=new byte[n-8];held.ReadExactly(bytes);held.Position=0;return bytes;
    }
    sealed class Param:IDisposable
    {
        internal readonly IntPtr Pointer;
        internal readonly uint Size;
        internal Param(IntPtr message,uint kind,uint index,uint max)
        {
            uint n=0;Require(CryptMsgGetParam(message,kind,index,IntPtr.Zero,ref n)&&n>0&&n<=max,"message parameter size");
            uint allocated=n;Pointer=Marshal.AllocHGlobal((int)allocated);
            try{Require(CryptMsgGetParam(message,kind,index,Pointer,ref n)&&n>0&&n<=allocated,"message parameter unavailable");Size=n;}
            catch{Marshal.FreeHGlobal(Pointer);throw;}
        }
        internal bool Contains(IntPtr p,long count)
        {
            long delta=p.ToInt64()-Pointer.ToInt64();
            return delta>=0&&count>=0&&delta<=Size&&count<=Size-delta;
        }
        internal byte[] Bytes(){var b=new byte[Size];Marshal.Copy(Pointer,b,0,b.Length);return b;}
        internal uint Number(){Require(Size==4,"message number shape");return unchecked((uint)Marshal.ReadInt32(Pointer));}
        internal byte[] Blob(Blob blob,int cap)
        {
            Require(blob.Size>0&&blob.Size<=cap&&Contains(blob.Data,blob.Size),"message blob bounds");
            var b=new byte[blob.Size];Marshal.Copy(blob.Data,b,0,b.Length);return b;
        }
        internal string Oid(IntPtr oid)
        {
            var s=new StringBuilder();
            for(int i=0;i<64;i++){var p=IntPtr.Add(oid,i);Require(Contains(p,1),"attribute OID bounds");byte c=Marshal.ReadByte(p);
                if(c==0)return s.ToString();Require(c=='.'||c>='0'&&c<='9',"attribute OID shape");s.Append((char)c);}
            throw new InvalidDataException("attribute OID length");
        }
        public void Dispose()=>Marshal.FreeHGlobal(Pointer);
    }
    static uint Number(IntPtr m,uint kind){using var p=new Param(m,kind,0,4);return p.Number();}
    static byte[] Encoded(IntPtr m){using var p=new Param(m,EncodedSigner,0,MaxCms);return p.Bytes();}
    static byte[] UniqueEmbeddedSigner(IntPtr message)
    {
        Require(Number(message,SignerCount)==1,"not exactly one CMS signer");
        using var param=new Param(message,SignerInfoParam,0,MaxCms);
        Require(param.Size>=Marshal.SizeOf<CmsSigner>(),"CMS signer structure");
        var signer=Marshal.PtrToStructure<CmsSigner>(param.Pointer);
        byte[] issuer=param.Blob(signer.Issuer,4096),serial=param.Blob(signer.Serial,128);
        Require(param.Oid(signer.Hash.Oid) is "2.16.840.1.101.3.4.2.1" or "2.16.840.1.101.3.4.2.2" or "2.16.840.1.101.3.4.2.3","CMS signer digest policy");
        Require(signer.Unauth.Count<=32&&(signer.Unauth.Count==0||param.Contains(signer.Unauth.Entries,(long)signer.Unauth.Count*Marshal.SizeOf<Attribute>())),"unsigned attribute bounds");
        for(int i=0;i<signer.Unauth.Count;i++)
        {
            var attr=Marshal.PtrToStructure<Attribute>(IntPtr.Add(signer.Unauth.Entries,i*Marshal.SizeOf<Attribute>()));
            // The documented timestamp/countersignature are not another primary
            // Authenticode signer. Reject all other unauthenticated attribute OIDs.
            string oid=param.Oid(attr.Oid);
            Require(oid is "1.2.840.113549.1.9.6" or "1.3.6.1.4.1.311.3.3.1","unknown or nested-signature attribute");
        }
        uint count=Number(message,CertCount);Require(count is >0 and <=32,"embedded cert count");
        byte[]? leaf=null;
        for(uint i=0;i<count;i++)
        {
            using var p=new Param(message,CertParam,i,MaxCert);var der=p.Bytes();
            using var cert=X509CertificateLoader.LoadCertificate(der);
            if(!cert.IssuerName.RawData.AsSpan().SequenceEqual(issuer)||!cert.GetSerialNumber().AsSpan().SequenceEqual(serial))continue;
            Require(leaf==null,"ambiguous CMS signer certificate");leaf=der;
        }
        Require(leaf!=null,"embedded signer identifier unresolved");
        using var matched=X509CertificateLoader.LoadCertificate(leaf!);
        Require(matched.Extensions.OfType<X509EnhancedKeyUsageExtension>().Count()==1&&matched.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<Oid>().Any(o=>o.Value=="1.3.6.1.5.5.7.3.3"),"embedded leaf code signing EKU unavailable");
        return leaf!;
    }
    static bool ProviderBinding(FileStream held,IntPtr state,IntPtr independent,byte[] der)
    {
        IntPtr provider=WTHelperProvDataFromStateData(state);
        if(!Sized<ProviderData>(provider)){Console.WriteLine("Provider layout unavailable; no proof.");return false;}
        var p=Marshal.PtrToStructure<ProviderData>(provider);
        Console.WriteLine($"Provider final={p.FinalError}; error={p.Error}; signers={p.SignerCount}; sigState={p.SigState!=IntPtr.Zero}; message={p.Message!=IntPtr.Zero}");
        if(!Sized<ProviderSigState>(p.SigState)){Console.WriteLine("Provider signature-state layout unavailable; no proof.");return false;}
        var s=Marshal.PtrToStructure<ProviderSigState>(p.SigState);
        Console.WriteLine($"Provider primary={s.PrimaryHandle!=IntPtr.Zero}; messageEqualsPrimary={p.Message==s.PrimaryHandle}; secondary={s.SecondaryCount}; current={s.CurrentIndex}; first={s.FirstAttempt!=0}; noMore={s.NoMore!=0}; multi={s.MultiSig!=0}");
        if(p.FinalError!=0||p.Error!=0||p.SignerCount!=1||p.Signers==IntPtr.Zero||p.Message==IntPtr.Zero||
            s.PrimaryHandle==IntPtr.Zero||p.Message!=s.PrimaryHandle||s.SecondaryCount!=0||s.CurrentIndex!=0||s.FirstAttempt==0||s.NoMore==0)
            return false;
        Require(Number(p.Message,SignerCount)==1&&Encoded(p.Message).AsSpan().SequenceEqual(Encoded(independent)),"provider message differs from held CMS signer");
        IntPtr signerPtr=WTHelperGetProvSignerFromChain(provider,0,false,0);
        Require(Sized<ProviderSigner>(signerPtr)&&WTHelperGetProvSignerFromChain(provider,1,false,0)==IntPtr.Zero,"unique provider signer not proved");
        var signer=Marshal.PtrToStructure<ProviderSigner>(signerPtr);
        Require(signer.Error==0&&signer.ChainCount is >0 and <=16&&(signer.Type&0x10)==0&&Sized<ChainPrefix>(signer.ChainContext),"provider signer policy");
        Require(Marshal.PtrToStructure<ChainPrefix>(signer.ChainContext).Error==0,"provider chain error");
        IntPtr leafPtr=WTHelperGetProvCertFromChain(signerPtr,0);Require(Sized<ProviderCert>(leafPtr),"provider leaf missing");
        var leaf=Marshal.PtrToStructure<ProviderCert>(leafPtr);Require(leaf.Error==0&&leaf.SelfSigned==0&&leaf.TestCertificate==0&&leaf.Certificate!=IntPtr.Zero,"provider leaf error");
        var cert=Marshal.PtrToStructure<CertContext>(leaf.Certificate);Require((cert.Encoding&1)!=0&&cert.Der!=IntPtr.Zero&&cert.DerSize is >0 and <=MaxCert,"provider DER unavailable");
        var actual=new byte[cert.DerSize];Marshal.Copy(cert.Der,actual,0,actual.Length);
        if(!CryptographicOperations.FixedTimeEquals(der,actual))return false;
        // Corroborate the separately modeled diagnostic predicate using the
        // same held object and actual provider leaf. No observed pin is adopted.
        var extra=WinNotch.Diagnostics.PrimaryBindingEvidence.TryBind(held,state,actual);
        bool bound=WinNotch.Diagnostics.PrimaryBindingEvidence.Valid(extra);
        Console.WriteLine($"Independent diagnostic contract binding={bound}");return bound;
    }
    static bool Verify(FileStream held,string path,IntPtr cms,byte[] der)
    {
        var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        IntPtr text=IntPtr.Zero,file=IntPtr.Zero,sig=IntPtr.Zero;bool added=false,called=false,result=false;
        var data=new TrustData();int close=int.MinValue;
        try
        {
            held.SafeFileHandle.DangerousAddRef(ref added);text=Marshal.StringToHGlobalUni(path);
            file=Marshal.AllocHGlobal(Marshal.SizeOf<FileInfoNative>());sig=Marshal.AllocHGlobal(Marshal.SizeOf<SignatureSettings>());
            Marshal.StructureToPtr(new FileInfoNative{Size=(uint)Marshal.SizeOf<FileInfoNative>(),Path=text,File=held.SafeFileHandle.DangerousGetHandle()},file,false);
            Marshal.StructureToPtr(new SignatureSettings{Size=(uint)Marshal.SizeOf<SignatureSettings>(),Index=0,Flags=3,Secondary=uint.MaxValue,Verified=uint.MaxValue},sig,false);
            data=new TrustData{Size=(uint)Marshal.SizeOf<TrustData>(),UI=2,Revocation=1,Choice=1,FileInfo=file,StateAction=1,ProviderFlags=0x80|0x1000|0x2000,SignatureSettings=sig};
            called=true;int status=WinVerifyTrust(new IntPtr(-1),ref action,ref data);var returned=Marshal.PtrToStructure<SignatureSettings>(sig);
            Console.WriteLine($"WinVerifyTrust status={status}; reportedIndex={returned.Verified}; secondary={returned.Secondary}");
            if(status==0&&returned.Index==0&&(returned.Flags&3)==3&&returned.Secondary==0&&
               returned.Verified is 0 or uint.MaxValue&&data.StateData!=IntPtr.Zero)
                result=ProviderBinding(held,data.StateData,cms,der);
            // Sentinel is never a success flag; this diagnostic returns positive
            // only for independently complete provider/CMS binding evidence.
        }
        finally
        {
            try{if(called){data.StateAction=2;close=WinVerifyTrust(new IntPtr(-1),ref action,ref data);Console.WriteLine($"Close status={close}");}}
            finally{if(sig!=IntPtr.Zero)Marshal.FreeHGlobal(sig);if(file!=IntPtr.Zero)Marshal.FreeHGlobal(file);if(text!=IntPtr.Zero)Marshal.FreeHGlobal(text);if(added)held.SafeFileHandle.DangerousRelease();}
        }
        return result&&close==0;
    }
    static int Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--synthetic")return WinNotch.Diagnostics.PrimaryBindingChecks.Run();
        if(args.Length!=1||args[0]!="--read-only-sdk-primary"||!OperatingSystem.IsWindows()||RuntimeInformation.ProcessArchitecture!=Architecture.X64)return 2;
        try
        {
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"source","win-notch",".tools","dotnet","dotnet.exe");
            ValidatePath(path);using var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            Require(held.Length is >0 and <=192L*1024*1024,"fixture file bound");
            var id=Identity(held,path);var hash=SHA256.HashData(held);var embedded=Embedded(held);
            IntPtr cms=CryptMsgOpenToDecode(Encoding,0,0,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            Require(cms!=IntPtr.Zero,"CMS handle unavailable");bool proven;
            try
            {
                Require(CryptMsgUpdate(cms,embedded,(uint)embedded.Length,true),"embedded CMS could not decode");
                var der=UniqueEmbeddedSigner(cms);Console.WriteLine("Embedded CMS: one signer and unique matching certificate.");
                proven=Verify(held,path,cms,der);
            }
            finally{Require(CryptMsgClose(cms),"CMS handle close failed");}
            held.Position=0;Require(Identity(held,path)==id&&SHA256.HashData(held).AsSpan().SequenceEqual(hash),"fixture changed");
            Console.WriteLine(proven?"DIAGNOSTIC_BOUND: exact provider primary matched embedded CMS signer; no trust/pin adoption.":"DIAGNOSTIC_INCONCLUSIVE: retain strict production refusal.");
            return proven?0:3;
        }
        catch(InvalidDataException e){Console.WriteLine("DIAGNOSTIC_INCONCLUSIVE: "+e.Message);return 3;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {Console.WriteLine("DIAGNOSTIC_INCONCLUSIVE: "+e.GetType().Name);return 3;}
    }
}
