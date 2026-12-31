using System.Security.Cryptography;
using static WinNotch.Diagnostics.PrimaryBindingEvidence;

namespace WinNotch.Diagnostics;

internal static class PrimaryBindingChecks
{
    internal static int Run()
    {
        int count=0;
        void Check(bool ok,string why){if(!ok)throw new InvalidOperationException(why);count++;}
        var facts=new Facts(0,0,1,0,0,true,true,true,true,true,true,true);
        byte[] fakeDer=[1,2,3,4];string pin=Convert.ToHexString(SHA256.HashData(fakeDer));
        var strict=new DiagnosticCandidate(0,0,0,0,true,true,true,true,true,true,0,0,0,true,fakeDer,null);
        var independent=strict with{RawIndex=uint.MaxValue,IndependentBinding=facts};
        Check(Valid(facts),"complete independent facts");
        Check(MatchesSyntheticContract(strict,pin),"original explicit reported-index shape");
        Check(MatchesSyntheticContract(independent,pin),"sentinel with all independent proof and external pin");
        Check(!MatchesSyntheticContract(strict with{RawIndex=uint.MaxValue},pin),"sentinel alone never success");
        Check(!MatchesSyntheticContract(independent with{RawIndex=1},pin),"nonzero reported index refused even with facts");
        foreach(var bad in new[]{
            facts with{ProviderError=1},facts with{ProviderFinalError=1},facts with{ProviderSignerCount=0},facts with{ProviderSignerCount=2},
            facts with{SecondaryCount=1},facts with{SecondaryCount=uint.MaxValue},facts with{CurrentIndex=1},facts with{CurrentIndex=uint.MaxValue},
            facts with{FirstAttempt=false},facts with{NoMore=false},facts with{MultiSig=false},facts with{PrimaryMessageExact=false},
            facts with{CmsSignerExact=false},facts with{EmbeddedLeafExact=false},facts with{CmsClosed=false}})
        {
            Check(!Valid(bad),"incomplete provider/CMS facts");
            Check(!MatchesSyntheticContract(independent with{IndependentBinding=bad},pin),"incomplete independent evidence refused");
        }
        foreach(var bad in new[]{
            independent with{TrustStatus=1},independent with{CloseStatus=1},independent with{SecondaryCount=1},
            independent with{SecondaryCount=uint.MaxValue},independent with{ExactIndexRequested=false},independent with{UniqueValidatedSigner=false},
            independent with{EmbeddedSignature=false},independent with{CachedRevocationRequired=false},independent with{ExactHeldIdentity=false},
            independent with{ExactFileHash=false},independent with{SignerError=1},independent with{ChainError=1},independent with{LeafError=1},
            independent with{StrongCodeSigningLeaf=false},independent with{SignerDer=null},independent with{SignerDer=[]},
            independent with{SignerDer=new byte[65537]},independent with{SignerDer=[1,2,3,5]},independent with{IndependentBinding=null}})
            Check(!MatchesSyntheticContract(bad,pin),"independent binding never bypasses another gate");
        Check(!MatchesSyntheticContract(independent,new string('0',64)),"wrong external pin");
        Check(!MatchesSyntheticContract(independent,"invalid"),"malformed external pin");
        Check(!MatchesSyntheticContract(null,pin),"no evidence");
        Console.WriteLine($"PASS {count} hypothetical primary-binding evidence checks; production verifier unchanged; no file/network/trust operation.");
        return 0;
    }
}
