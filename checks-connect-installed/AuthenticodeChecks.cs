#if CONNECT_INSTALLED_TRUST_TEST
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WinNotch.Integration.Connect;
using Verifier=WinNotch.Integration.Connect.InstalledAuthenticodeVerifier;

internal static class AuthenticodeChecks
{
    const string Sha256Oid="2.16.840.1.101.3.4.2.1";
    static X509Certificate2 Cert(RSA rsa,bool codeSigning=true,bool ca=false,bool signingUsage=true)
    {
        var req=new CertificateRequest("CN=Synthetic test only",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca,false,0,true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection{new Oid(codeSigning?"1.3.6.1.5.5.7.3.3":"1.3.6.1.5.5.7.3.1")},true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(signingUsage?X509KeyUsageFlags.DigitalSignature:X509KeyUsageFlags.KeyEncipherment,true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(1));
    }
    static string Pin(byte[] value)=>Convert.ToHexString(SHA256.HashData(value));
    static Verifier.Evidence FakeGood(byte[] der)=>new(0,0,0,0,true,true,0,0,0,false,true,Sha256Oid,der);
    internal static void Run(Action<bool,string> check)
    {
        // These are synthetic evidence vectors, not actually trusted/signed artifacts.
        using var rsa=RSA.Create(2048);using var cert=Cert(rsa);byte[] der=cert.RawData;
        string pin=Pin(der);var good=FakeGood(der);
        check(Verifier.AcceptForProof(good,pin),"synthetic trusted-platform and exact pinned strong signer evidence");
        foreach(var bad in new[]{good with{Status=1},good with{Status=unchecked((int)0x800B010C)},good with{CloseStatus=1},
            good with{VerifiedIndex=1},good with{VerifiedIndex=uint.MaxValue},good with{SecondarySignatures=1},good with{RequestedPrimary=false},good with{UniqueSigner=false},
            good with{SignerError=1},good with{ChainError=0x40},good with{ChainError=0x01000000},good with{LeafError=1},good with{TestCertificate=true},
            good with{EmbeddedSignature=false},good with{DigestOid="1.3.14.3.2.26"},good with{DigestOid=null},good with{SignerDer=null},good with{SignerDer=new byte[65537]}})
            check(!Verifier.AcceptForProof(bad,pin),"invalid platform/signer/chain/embedded/algorithm evidence refused");
        check(!Verifier.AcceptForProof(good,new string('0',64))&&!Verifier.AcceptForProof(good,"bad"),"publisher pin mismatch/shape refused");
        check(!Verifier.AcceptForProof(FakeGood([1,2,3]),Pin([1,2,3])),"pinned malformed DER not accepted");
        using(var wrong=Cert(rsa,codeSigning:false))check(!Verifier.AcceptForProof(FakeGood(wrong.RawData),Pin(wrong.RawData)),"wrong signer EKU refused");
        using(var ca=Cert(rsa,ca:true))check(!Verifier.AcceptForProof(FakeGood(ca.RawData),Pin(ca.RawData)),"CA leaf refused");
        using(var enc=Cert(rsa,signingUsage:false))check(!Verifier.AcceptForProof(FakeGood(enc.RawData),Pin(enc.RawData)),"wrong KeyUsage refused");
        using(var weak=RSA.Create(1024))using(var weakCert=Cert(weak))check(!Verifier.AcceptForProof(FakeGood(weakCert.RawData),Pin(weakCert.RawData)),"weak signer key refused");
        string fixture=Path.Combine(Path.GetTempPath(),"wnc-authenticode-proof-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
        string path=Path.Combine(fixture,"synthetic.exe");byte[] data=[0x4D,0x5A,0,1,2,3];File.WriteAllBytes(path,data);
        var request=new Verifier.Request(path,data.Length,Pin(data),pin);int calls=0;
        Verifier.Evidence Platform(string exact,FileStream held)
        {
            calls++;check(exact==path&&held.CanRead&&!held.CanWrite&&held.Length==data.Length,"platform receives exact held read-only file");
            try{using var writer=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);check(false,"held writer refused");}
            catch(IOException){check(true,"held file excludes concurrent write handle");}
            return good;
        }
        try
        {
            check(Verifier.VerifyForProof(request,Platform)&&calls==1,"exact manifest length/hash + held object + simulated trust accepted");
            check(!Verifier.VerifyForProof(request with{Bytes=request.Bytes+1},Platform)&&calls==1,"wrong manifest length before platform");
            check(!Verifier.VerifyForProof(request with{FileSha256=new string('0',64)},Platform)&&calls==1,"wrong manifest hash before platform");
            check(!Verifier.VerifyForProof(request with{Path=path+":stream"},Platform)&&calls==1,"ADS path refused before platform");
            check(!Verifier.VerifyForProof(request with{Path=fixture+"\\..\\synthetic.exe"},Platform)&&calls==1,"noncanonical path before platform");
            check(!Verifier.VerifyForProof(request with{PublisherCertificateSha256=new string('0',64)},Platform)&&calls==2,"native evidence cannot replace independent publisher pin");
            check(!Verifier.Verify(request),"ordinary verifier refuses synthetic arbitrary path (only fixed installed helper)");
            // Actual Windows API failure on an owned synthetic unsigned fixture. This
            // never signs, trusts, runs or installs that byte sequence.
            var unsigned=Verifier.NativeForSyntheticProof(path);
            check(unsigned.Status!=0&&!unsigned.EmbeddedSignature&&!Verifier.AcceptForProof(unsigned,pin),"actual WinVerifyTrust unsigned synthetic refusal");
            check(File.ReadAllBytes(path).SequenceEqual(data),"read-only proof leaves exact fixture bytes untouched");
        }
        finally{File.Delete(path);Directory.Delete(fixture,false);}
    }
    internal static void PublicFixture(bool sdk)
    {
        var reports=Verifier.ReadPublicFixtureForProof(sdk);
        for(int i=0;i<reports.Length;i++)
        {
            var e=reports[i];
            Console.WriteLine($"Public fixture WinVerifyTrust cache-only ABI call {i+1}: status=0x{e.Status:X8}; close=0x{e.CloseStatus:X8}; embedded={e.EmbeddedSignature}; primary={e.VerifiedIndex}; secondary={e.SecondarySignatures}; requestedPrimary={e.RequestedPrimary}; uniqueSigner={e.UniqueSigner}; signerError=0x{e.SignerError:X8}; chainError=0x{e.ChainError:X8}; leafError=0x{e.LeafError:X8}; signerDERExtracted={e.SignerDer!=null}");
        }
        Console.WriteLine("No publisher pin learned or trusted; production remains unavailable.");
    }
}
#endif
