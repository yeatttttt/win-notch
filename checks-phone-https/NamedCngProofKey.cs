using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

// Test-only explicit per-user CNG name lease. No certificate-store addition, no key export,
// no PFX/password, no machine key and no overwrite. Never enumerate or delete arbitrary keys.
[SupportedOSPlatform("windows")]
internal sealed class NamedCngProofKey : IDisposable
{
    static readonly CngProvider Provider=CngProvider.MicrosoftSoftwareKeyStorageProvider;
    readonly string name,journal;
    CngKey? key;
    bool journalOwned;
    internal static int Created,Deleted;

    internal NamedCngProofKey(string ownedRoot)
    {
        if(!Path.IsPathFullyQualified(ownedRoot)||!Directory.Exists(ownedRoot)||
           (File.GetAttributes(ownedRoot)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidOperationException("test-owned, non-reparse root required");
        string nonce=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        name="WinNotch-HTTPS-proof-"+nonce;
        journal=Path.Combine(ownedRoot,"cng-"+nonce+".json");
        if(CngKey.Exists(name,Provider,CngKeyOpenOptions.UserKey))
            throw new InvalidOperationException("generated CNG name already taken");
        try
        {
            // Durable intent precedes key creation; journal contains only exact random identifier,
            // not private key/certificate contents. An interruption leaves guarded manual evidence.
            using(var file=new FileStream(journal,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                       4096,FileOptions.WriteThrough))
            {
                journalOwned=true;
                JsonSerializer.Serialize(file,new{schema=1,scope="WinNotch throwaway per-user CNG proof",
                    provider=Provider.Provider,keyName=name,createdBeforeUtc=DateTime.UtcNow});
                file.Flush(flushToDisk:true);
            }
            var options=new CngKeyCreationParameters{
                Provider=Provider,KeyCreationOptions=CngKeyCreationOptions.None,
                ExportPolicy=CngExportPolicies.None,
                KeyUsage=CngKeyUsages.Signing|CngKeyUsages.Decryption
            };
            options.Parameters.Add(new CngProperty("Length",BitConverter.GetBytes(2048),CngPropertyOptions.None));
            key=CngKey.Create(CngAlgorithm.Rsa,name,options);
            Interlocked.Increment(ref Created);
            VerifyOwned(key);
            if(key.ExportPolicy!=CngExportPolicies.None||!CngKey.Exists(name,Provider,CngKeyOpenOptions.UserKey))
                throw new InvalidOperationException("CNG key policy proof failed");
            Console.WriteLine("OK CNG proof unique user-scope non-exportable key, pre-create journal flushed");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void VerifyOwned(CngKey candidate)
    {
        if(candidate.KeyName!=name||candidate.Provider!=Provider||candidate.IsMachineKey||candidate.IsEphemeral)
            throw new InvalidOperationException("own CNG key identity not verified");
    }

    internal X509Certificate2 CreateCertificate(Func<RSA,X509Certificate2> factory)
    {
        var owned=key??throw new ObjectDisposedException(nameof(NamedCngProofKey));
        using var rsa=new RSACng(owned);
        var cert=factory(rsa);
        try
        {
            using var privateKey=cert.GetRSAPrivateKey();
            if(privateKey is not RSACng named)throw new InvalidOperationException("certificate is not associated with CNG");
            VerifyOwned(named.Key);
            if(named.Key.ExportPolicy!=CngExportPolicies.None)
                throw new InvalidOperationException("certificate key policy changed");
            Console.WriteLine("OK CNG proof certificate refers to exact owned non-exportable key");
            return cert;
        }
        catch{cert.Dispose();throw;}
    }

    public void Dispose()
    {
        var owned=key;
        key=null;
        if(!journalOwned&&owned==null)return;
        try
        {
            if(owned!=null)
            {
                VerifyOwned(owned); // refuse to delete if exact identity cannot be proved
                owned.Delete();
                VerifyAbsent();
                Interlocked.Increment(ref Deleted);
                Console.WriteLine("OK CNG proof exact owned key deleted and absent");
            }
            else
            {
                // Create failed before returning a verified handle. Never delete a possible collision.
                VerifyAbsent();
            }
            if(journalOwned){File.Delete(journal);journalOwned=false;}
        }
        catch
        {
            // Retain the journal for a narrowly authorized review of the exact key. Do not recover
            // by deleting anything else or blindly trusting a name from a file.
            Console.Error.WriteLine("CNG CLEANUP NOT VERIFIED; retain owned journal: "+journal);
            throw;
        }
        finally{owned?.Dispose();}
    }

    void VerifyAbsent()
    {
        if(CngKey.Exists(name,Provider,CngKeyOpenOptions.UserKey))
            throw new InvalidOperationException("owned CNG name still exists");
        // Verify a fresh exact open fails with a recognized not-found error, not access denied.
        try
        {
            using var unexpected=CngKey.Open(name,Provider,CngKeyOpenOptions.UserKey);
            throw new InvalidOperationException("owned CNG name still opens");
        }
        catch(CryptographicException e) when(e.HResult is unchecked((int)0x80090016) or unchecked((int)0x80090011)){}
    }
}
