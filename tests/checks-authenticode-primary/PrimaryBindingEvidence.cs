using System;
using System.IO;
using System.Linq;
using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace WinNotch.Diagnostics;

// Independent binding of a sole embedded PKCS#7 signer to the actual verified
// provider's primary message. This does not establish trust or a publisher pin;
// the owner must hold the same authenticated file handle and require separate
// WinVerifyTrust status/close/revocation, file identity/hash and DER pin evidence.
// Documented APIs/structures: Microsoft Learn WINTRUST_SIGNATURE_SETTINGS,
// CRYPT_PROVIDER_DATA, CRYPT_PROVIDER_SIGSTATE, CryptMsgGetParam.
// Any unavailable or inconsistent ABI is a refusal, never an index fallback.
internal static class PrimaryBindingEvidence
{
    internal sealed record Facts(uint ProviderError,uint ProviderFinalError,uint ProviderSignerCount,
        uint SecondaryCount,uint CurrentIndex,bool FirstAttempt,bool NoMore,bool MultiSig,
        bool PrimaryMessageExact,bool CmsSignerExact,bool EmbeddedLeafExact,bool CmsClosed);
    internal static bool Valid(Facts? f)=>f!=null&&f.ProviderError==0&&f.ProviderFinalError==0&&
        f.ProviderSignerCount==1&&f.SecondaryCount==0&&f.CurrentIndex==0&&f.FirstAttempt&&f.NoMore&&f.MultiSig&&
        f.PrimaryMessageExact&&f.CmsSignerExact&&f.EmbeddedLeafExact&&f.CmsClosed;
    // Hypothetical positive evidence contract, exercised only with fabricated
    // inputs. The installed verifier stays strict; nothing here authorizes it.
    internal sealed record DiagnosticCandidate(int TrustStatus,int CloseStatus,uint RawIndex,uint SecondaryCount,bool ExactIndexRequested,
        bool UniqueValidatedSigner,bool EmbeddedSignature,bool CachedRevocationRequired,bool ExactHeldIdentity,bool ExactFileHash,
        uint SignerError,uint ChainError,uint LeafError,bool StrongCodeSigningLeaf,byte[]? SignerDer,Facts? IndependentBinding);
    internal static bool MatchesSyntheticContract(DiagnosticCandidate? c,string independentPin)=>c!=null&&c.TrustStatus==0&&c.CloseStatus==0&&
        c.SecondaryCount==0&&c.ExactIndexRequested&&c.UniqueValidatedSigner&&c.EmbeddedSignature&&c.CachedRevocationRequired&&
        c.ExactHeldIdentity&&c.ExactFileHash&&c.SignerError==0&&c.ChainError==0&&c.LeafError==0&&c.StrongCodeSigningLeaf&&
        (c.RawIndex==0||c.RawIndex==uint.MaxValue&&Valid(c.IndependentBinding))&&
        independentPin is {Length:64}&&independentPin.All(Uri.IsHexDigit)&&c.SignerDer is {Length:>0 and <=MaxCert} der&&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(der),Convert.FromHexString(independentPin));
    const int MaxCms=1024*1024,MaxCert=64*1024;
    const uint SignerCount=5,SignerInfoParam=6,CertCount=11,CertParam=12,EncodedSigner=28;
    const uint Encoding=0x10001;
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
    [StructLayout(LayoutKind.Sequential)] struct Blob {internal uint Size;internal IntPtr Data;}
    [StructLayout(LayoutKind.Sequential)] struct Algorithm {internal IntPtr Oid;internal Blob Parameters;}
    [StructLayout(LayoutKind.Sequential)] struct Attributes {internal uint Count;internal IntPtr Entries;}
    [StructLayout(LayoutKind.Sequential)] struct Attribute {internal IntPtr Oid;internal uint Count;internal IntPtr Values;}
    [StructLayout(LayoutKind.Sequential)] struct CmsSigner
    {internal uint Version;internal Blob Issuer,Serial;internal Algorithm Hash,Encryption;internal Blob EncryptedHash;internal Attributes Auth,Unauth;}
    [DllImport("wintrust.dll",ExactSpelling=true)] static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)] static extern IntPtr CryptMsgOpenToDecode(uint encoding,uint flags,uint type,IntPtr provider,IntPtr recipient,IntPtr stream);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptMsgUpdate(IntPtr message,byte[] bytes,uint size,[MarshalAs(UnmanagedType.Bool)]bool final);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptMsgGetParam(IntPtr message,uint type,uint index,IntPtr data,ref uint size);
    [DllImport("crypt32.dll",SetLastError=true,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool CryptMsgClose(IntPtr message);
    static void Require(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
    static bool Sized<T>(IntPtr p) where T:struct=>p!=IntPtr.Zero&&(uint)Marshal.ReadInt32(p)>=(uint)Marshal.SizeOf<T>();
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
    // Native provider pointers are owned by the still-open WinTrust state.
    // Read only documented, size-checked structures before the owner closes it.
    internal static Facts? TryBind(FileStream held,IntPtr state,byte[] providerDer)
    {
        if(RuntimeInformation.ProcessArchitecture!=Architecture.X64||!OperatingSystem.IsWindows()||
            state==IntPtr.Zero||providerDer is not {Length:>0 and <=MaxCert})return null;
        IntPtr cms=IntPtr.Zero;Facts? result=null;bool closed=false;
        try
        {
            IntPtr provider=WTHelperProvDataFromStateData(state);
            Require(Sized<ProviderData>(provider),"provider ABI unavailable");
            var p=Marshal.PtrToStructure<ProviderData>(provider);
            Require(Sized<ProviderSigState>(p.SigState),"signature state ABI unavailable");
            var s=Marshal.PtrToStructure<ProviderSigState>(p.SigState);
            // Do not decode alternate/current provider messages on incomplete state.
            Require(p.Error==0&&p.FinalError==0&&p.SignerCount==1&&p.Signers!=IntPtr.Zero&&p.Message!=IntPtr.Zero&&
                s.PrimaryHandle!=IntPtr.Zero&&p.Message==s.PrimaryHandle&&s.SecondaryCount==0&&s.CurrentIndex==0&&
                s.FirstAttempt!=0&&s.NoMore!=0&&s.MultiSig!=0,"primary provider facts unavailable");
            byte[] binary=Embedded(held);
            cms=CryptMsgOpenToDecode(Encoding,0,0,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            Require(cms!=IntPtr.Zero&&CryptMsgUpdate(cms,binary,(uint)binary.Length,true),"held CMS decode failed");
            byte[] leaf=UniqueEmbeddedSigner(cms);
            bool exact=Number(p.Message,SignerCount)==1&&Encoded(p.Message).AsSpan().SequenceEqual(Encoded(cms));
            bool der=CryptographicOperations.FixedTimeEquals(leaf,providerDer);
            result=new(p.Error,p.FinalError,p.SignerCount,s.SecondaryCount,s.CurrentIndex,
                s.FirstAttempt!=0,s.NoMore!=0,s.MultiSig!=0,p.Message==s.PrimaryHandle,exact,der,false);
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or
            ArgumentException or NotSupportedException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {return null;}
        finally
        {
            if(cms!=IntPtr.Zero)closed=CryptMsgClose(cms);
            held.Position=0;
        }
        return result==null?null:result with{CmsClosed=closed};
    }
}
