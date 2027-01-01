using Policy=WinNotch.Integration.Connect.ConnectFirewallPolicy;
using Trust=WinNotch.Integration.Connect.InstalledHelperTrust;
using Manifest=WinNotch.Integration.Connect.HelperPackageManifest;
using State=WinNotch.Integration.Connect.ConnectFirewallPolicy.State;

internal static class Program
{
    static int checks;
    const string Pf=@"C:\Program Files";
    static readonly Guid NicId=Guid.Parse("839f0a94-1b73-47dc-9460-13e4e0faed9a");
    static readonly Guid RuleId=Guid.Parse("54944c19-a38d-49a4-97a9-6dcfc5d37b2a");
    static readonly Policy.VerifiedPrivateNic Nic=new(NicId,"192.168.10.12",24,"Private Ethernet",Policy.InterfaceKind.Wired);
    static readonly string Container=Path.Combine(Pf,"WinNotch","Connect");
    static readonly string Payload=Path.Combine(Container,"payload");
    static readonly Manifest.Verified Package=new(Payload,Path.Combine(Payload,"WinNotch.Connect.Helper.exe"),
        "1.0.0",new string('A',64),Path.Combine(Container,"package.manifest.json"));
    static readonly Trust.Result Trusted=new(Trust.Availability.Verified,new(Package));
    static readonly Policy.Scope Scope=Policy.BuildScope(Trusted,Pf,Nic);
    static readonly Policy.Receipt Granted=new(RuleId,Scope,Policy.ReceiptPhase.Granted);
    static readonly Policy.GrantIntent Grant=new(RuleId,Scope,true);
    static readonly Policy.RevokeIntent Revoke=new(Granted,true,true);

    static void Check(bool success,string label)
    {if(!success)throw new InvalidOperationException(label);checks++;Console.WriteLine("OK firewall policy "+label);}
    static bool Denied(Action f)
    {try{f();return false;}catch(InvalidDataException){return true;}}

    // No OS bridge, no file/network/process calls. This store models independent local
    // persistent and effective policy/filter readback, not the actual Windows firewall.
    sealed class Fake:Policy.IStore
    {
        internal Policy.Receipt? Receipt;
        internal Policy.Rule[] Local=[],Effective=[];
        internal Policy.EffectivePolicy Applicability=Policy.EffectivePolicy.Eligible;
        internal int Reads,Reserves,Creates,Commits,Deletes,ReceiptDeletes;
        internal bool DenyReserve,DenyCreate,DenyCommit,DenyDelete,DenyReceiptDelete,ThrowRead,ThrowAfterCreate,
            SuppressEffective,ForeignOnCreateFailure,KeepEffectiveOnDelete;
        internal Func<Policy.Rule,Policy.Rule>? AlterLocal,AlterEffective;
        internal int Writes=>Reserves+Creates+Commits+Deletes+ReceiptDeletes;
        public Policy.StoreView Read(Guid exactId)
        {Reads++;if(ThrowRead)throw new IOException("synthetic read refusal");if(exactId!=RuleId)throw new InvalidOperationException("unexpected rule");return new(Receipt,Local,Effective,Applicability);}
        public bool Reserve(Policy.Receipt intent)
        {
            Reserves++;
            if(DenyReserve||Receipt!=null||Local.Length!=0||Effective.Length!=0)return false;
            Receipt=intent;return true;
        }
        public bool CreateLocal(Policy.Receipt intent,Policy.Rule exact)
        {
            Creates++;
            if(Receipt!=intent||Local.Length!=0)return false;
            if(DenyCreate)
            {
                if(ForeignOnCreateFailure)Local=[exact with{Origin=Policy.RuleOrigin.GroupPolicy}];
                return false;
            }
            Local=[AlterLocal?.Invoke(exact)??exact];
            Effective=SuppressEffective?[]:[AlterEffective?.Invoke(exact)??exact];
            if(ThrowAfterCreate)throw new IOException("ambiguous create");
            return true;
        }
        public bool Commit(Policy.Receipt intent,Policy.Receipt granted)
        {Commits++;if(DenyCommit||Receipt!=intent)return false;Receipt=granted;return true;}
        public bool DeleteExactLocal(Policy.Receipt receipt,Policy.Rule exact)
        {
            Deletes++;
            if(DenyDelete||Receipt!=receipt||Local.Length!=1||!Policy.Matches(receipt,Local[0])||!Policy.Matches(receipt,exact))return false;
            Local=[];
            if(!KeepEffectiveOnDelete&&Effective.Length==1&&Policy.Matches(receipt,Effective[0]))Effective=[];
            return true;
        }
        public bool DeleteReceipt(Policy.Receipt exact)
        {ReceiptDeletes++;if(DenyReceiptDelete||Receipt!=exact||Local.Length!=0||Effective.Length!=0)return false;Receipt=null;return true;}
    }

    static Fake Existing(Policy.Rule? local=null,Policy.Rule? active=null)
    {
        var rule=Policy.Expected(Granted);
        return new(){Receipt=Granted,Local=[local??rule],Effective=[active??rule]};
    }

    static void ScopeChecks()
    {
        Check(Trust.Probe().State==Trust.Availability.Unavailable,"production installed trust absent");
        Check(Scope.Exe==Package.Exe&&Scope.LocalAddress=="192.168.10.12"&&Scope.RemoteCidr=="192.168.10.0/24"&&Scope.InterfaceId==NicId,"exact protected helper and canonical IPv4 scope");
        Check(Policy.BuildScope(Trusted,Pf,Nic with{Address="10.1.2.3",PrefixLength=8}).RemoteCidr=="10.0.0.0/8","bounded RFC1918 subnet");
        Check(Policy.BuildScope(Trusted,Pf,Nic with{Address="172.16.0.2",PrefixLength=12}).RemoteCidr=="172.16.0.0/12","private block boundary");
        Check(Policy.BuildScope(Trusted,Pf,Nic with{Address="192.168.10.1",PrefixLength=30}).RemoteCidr=="192.168.10.0/30","private small host subnet");
        foreach(var state in new[]{Trust.Availability.Unavailable,Trust.Availability.Missing,Trust.Availability.Refused})
            Check(Denied(()=>Policy.BuildScope(new(state),Pf,Nic)),"no scope without verified installed trust "+state);
        foreach(var pkg in new[]{Package with{StageRoot=@"C:\fixture"},Package with{Exe=@"C:\fixture\WinNotch.Connect.Helper.exe"},
            Package with{Root=@"C:\fixture"},Package with{ManifestPath=@"C:\fixture\package.manifest.json"},
            Package with{Digest="bad"},Package with{Version=""}})
            Check(Denied(()=>Policy.BuildScope(new(Trust.Availability.Verified,new(pkg)),Pf,Nic)),"staged or invalid package refused");
        foreach(var nic in new[]{Nic with{InterfaceId=Guid.Empty},Nic with{Address="8.8.8.8"},Nic with{Address="127.0.0.1"},
            Nic with{Address="169.254.1.2"},Nic with{Address="::1"},Nic with{Address="::ffff:192.168.10.12"},
            Nic with{Address="192.168.10.0"},Nic with{Address="192.168.10.255"},Nic with{PrefixLength=0},
            Nic with{PrefixLength=7},Nic with{PrefixLength=31},Nic with{Address="192.168.10.12",PrefixLength=15},
            Nic with{Address="172.16.0.2",PrefixLength=11},Nic with{Alias="*"},Nic with{Alias="Ethernet?"},
            Nic with{Alias="name[0]"},Nic with{Alias=" bad "},Nic with{Alias="bad\u202Ename"},
            Nic with{Kind=(Policy.InterfaceKind)999}})
            Check(Denied(()=>Policy.BuildScope(Trusted,Pf,nic)),"invalid NIC scope refused "+nic.Address+"/"+nic.PrefixLength);
        Check(Denied(()=>Policy.BuildScope(Trusted,@"C:\Users\fixture",Nic)),"alternate program root denied");
    }

    static void FilterChecks()
    {
        var exact=Policy.Expected(Granted);
        Check(Policy.Matches(Granted,exact),"one exact private inbound app rule");
        Check(Policy.Matches(Granted,exact with{Programs=[Scope.Exe.ToLowerInvariant()],Interfaces=[Scope.InterfaceAlias.ToUpperInvariant()]}),"case-insensitive Windows app/interface identifiers");
        var variants=new (string,Policy.Rule)[]
        {
            ("foreign ID",exact with{Id=Guid.NewGuid()}),("GPO",exact with{Origin=Policy.RuleOrigin.GroupPolicy}),
            ("unknown origin",exact with{Origin=Policy.RuleOrigin.Unknown}),("disabled",exact with{Enabled=false}),
            ("outbound",exact with{Direction="Outbound"}),("block",exact with{Action="Block"}),("public",exact with{Profile="Public"}),
            ("multi-profile",exact with{Profile="Private,Public"}),("any profile",exact with{Profile="Any"}),("UDP",exact with{Protocol=17}),
            ("any protocol",exact with{Protocol=256}),("any port",exact with{LocalPorts=["Any"]}),("other port",exact with{LocalPorts=["53318"]}),
            ("extra port",exact with{LocalPorts=["53317","53318"]}),("duplicate port filter",exact with{LocalPorts=["53317","53317"]}),
            ("missing port filter",exact with{LocalPorts=[]}),("remote port changed",exact with{RemotePorts=["53317"]}),
            ("any program",exact with{Programs=["Any"]}),("base app",exact with{Programs=[@"C:\Program Files\WinNotch\WinNotch.exe"]}),
            ("staged executable",exact with{Programs=[@"C:\Users\fixture\WinNotch.Connect.Helper.exe"]}),
            ("extra app",exact with{Programs=[Scope.Exe,"Any"]}),("any local",exact with{LocalAddresses=["Any"]}),
            ("other local IP",exact with{LocalAddresses=["192.168.10.13"]}),("duplicate IP",exact with{LocalAddresses=[Scope.LocalAddress,Scope.LocalAddress]}),
            ("any peer",exact with{RemoteAddresses=["Any"]}),("local subnet keyword",exact with{RemoteAddresses=["LocalSubnet"]}),
            ("broader peer",exact with{RemoteAddresses=["192.168.0.0/16"]}),("extra peer",exact with{RemoteAddresses=[Scope.RemoteCidr,"Any"]}),
            ("IPv6 peer",exact with{RemoteAddresses=["::/0"]}),("any interface",exact with{Interfaces=["Any"]}),
            ("other interface",exact with{Interfaces=["Other"]}),("extra interface",exact with{Interfaces=[Scope.InterfaceAlias,"Other"]}),
            ("any interface type",exact with{InterfaceTypes=["Any"]}),("other type",exact with{InterfaceTypes=["Wireless"]}),
            ("edge traversal",exact with{EdgeTraversalBlocked=false}),("override block",exact with{OverrideBlockRules=true}),
            ("service",exact with{Service="Other"}),("package",exact with{Package="Other"}),
            ("authentication",exact with{Authentication="Required"}),("encryption",exact with{Encryption="Required"}),
            ("local user",exact with{LocalUser="Other"}),("remote user",exact with{RemoteUser="Other"}),
            ("remote machine",exact with{RemoteMachine="Other"}),("loose source",exact with{LooseSourceMapping=true}),
            ("local-only mapping",exact with{LocalOnlyMapping=true})
        };
        foreach(var (label,rule) in variants)Check(!Policy.Matches(Granted,rule),"exact filter rejects "+label);
        Check(!Policy.Matches(Granted,null),"absent rule is not grant");
        Check(!Policy.Matches(Granted with{Scope=Scope with{RemoteCidr="0.0.0.0/0"}},exact),"tampered receipt scope refused");
    }

    static void LifecycleChecks()
    {
        var f=new Fake();
        Check(Policy.Inspect(f,RuleId,Scope).State==State.Absent&&f.Writes==0,"absent read-only");
        f=new Fake{Local=[Policy.Expected(Granted)]};
        Check(Policy.Inspect(f,RuleId,Scope).State==State.Foreign&&Policy.Grant(f,Grant,Scope).State==State.Foreign&&f.Writes==0,"receipt-less lookalike not adopted");
        f=Existing();
        Check(Policy.Inspect(f,RuleId,Scope).State==State.Granted&&f.Writes==0,"verified local and active grant");
        f.Effective=[];Check(Policy.Inspect(f,RuleId,Scope).State==State.EffectiveBlocked&&f.Writes==0,"GPO/effective omission blocks");
        f=Existing();f.Applicability=Policy.EffectivePolicy.Blocked;Check(Policy.Inspect(f,RuleId,Scope).State==State.EffectiveBlocked,"explicit competing policy blocks exact grant");
        f=Existing();f.Applicability=Policy.EffectivePolicy.Unknown;Check(Policy.Inspect(f,RuleId,Scope).State==State.EffectiveBlocked,"unknown effective policy cannot claim grant");
        f.Effective=[Policy.Expected(Granted) with{Origin=Policy.RuleOrigin.GroupPolicy}];
        Check(Policy.Inspect(f,RuleId,Scope).State==State.EffectiveBlocked,"effective lookalike from GPO blocks");
        f=Existing();f.Local=[Policy.Expected(Granted),Policy.Expected(Granted)];
        Check(Policy.Inspect(f,RuleId,Scope).State==State.Mismatch,"duplicate local rule blocked");
        f=Existing();f.Effective=[Policy.Expected(Granted),Policy.Expected(Granted)];
        Check(Policy.Inspect(f,RuleId,Scope).State==State.EffectiveBlocked,"duplicate effective rule blocked");
        f=Existing();Check(Policy.Inspect(f,RuleId,Scope with{InterfaceId=Guid.NewGuid()}).State==State.Mismatch,"network identity changed");
        f=Existing();f.Receipt=Granted with{Phase=Policy.ReceiptPhase.Intent};
        Check(Policy.Inspect(f,RuleId,Scope).State==State.RecoveryBlocked,"ambiguous durable intent not grant");

        f=new Fake();Check(Policy.Grant(f,Grant with{ExplicitlyApproved=false},Scope).State==State.Denied&&f.Reads==0&&f.Writes==0,"decline no store access");
        f=new Fake();Check(Policy.Grant(f,Grant,Scope with{InterfaceId=Guid.NewGuid()}).State==State.Mismatch&&f.Reads==0&&f.Writes==0,"stale approval no store access");
        f=new Fake{Applicability=Policy.EffectivePolicy.Blocked};Check(Policy.Grant(f,Grant,Scope).State==State.EffectiveBlocked&&f.Writes==0,"known policy block refuses creation");
        f=new Fake{Applicability=Policy.EffectivePolicy.Unknown};Check(Policy.Grant(f,Grant,Scope).State==State.EffectiveBlocked&&f.Writes==0,"unknown effective policy refuses creation");
        f=new Fake();var grant=Policy.Grant(f,Grant,Scope);
        Check(grant.State==State.Granted&&grant.Receipt==Granted&&f.Receipt==Granted&&f.Reserves==1&&f.Creates==1&&f.Commits==1&&f.Deletes==0,"grant reserved created read back and committed");
        int writes=f.Writes;Check(Policy.Grant(f,Grant,Scope).State==State.Granted&&f.Writes==writes,"matching existing grant idempotent");
        f=new Fake{DenyReserve=true};Check(Policy.Grant(f,Grant,Scope).State==State.RecoveryBlocked&&f.Creates==0,"failed durable intent cannot create rule");
        f=new Fake{DenyCreate=true};Check(Policy.Grant(f,Grant,Scope).State==State.EffectiveBlocked&&f.Deletes==0&&f.Receipt==null,"refused create clears only own empty intent");
        f=new Fake{DenyCreate=true,ForeignOnCreateFailure=true};
        Check(Policy.Grant(f,Grant,Scope).State==State.RecoveryBlocked&&f.Deletes==0&&f.Receipt?.Phase==Policy.ReceiptPhase.Intent&&f.Local.Length==1,"create collision retains foreign rule");
        f=new Fake{SuppressEffective=true};
        Check(Policy.Grant(f,Grant,Scope).State==State.EffectiveBlocked&&f.Deletes==1&&f.Receipt==null&&f.Local.Length==0,"local success but effective missing rolls back exact owned rule");
        f=new Fake{AlterLocal=r=>r with{Profile="Any"}};
        Check(Policy.Grant(f,Grant,Scope).State==State.RecoveryBlocked&&f.Deletes==0&&f.Local.Length==1,"mismatched newly observed rule not guessed safe to delete");
        f=new Fake{AlterEffective=r=>r with{Origin=Policy.RuleOrigin.GroupPolicy}};
        Check(Policy.Grant(f,Grant,Scope).State==State.RecoveryBlocked&&f.Deletes==1&&f.Local.Length==0&&f.Effective.Length==1&&f.Receipt!=null,"GPO lookalike retained, only exact local rolled back");
        f=new Fake{DenyCommit=true};
        Check(Policy.Grant(f,Grant,Scope).State==State.EffectiveBlocked&&f.Deletes==1&&f.Receipt==null,"receipt commit failure rolls back exact rule");
        f=new Fake{ThrowAfterCreate=true};
        Check(Policy.Grant(f,Grant,Scope).State==State.RecoveryBlocked&&f.Deletes==0&&f.Receipt?.Phase==Policy.ReceiptPhase.Intent&&f.Local.Length==1,"ambiguous create exception never deletes presumed ownership");
        f=new Fake{SuppressEffective=true,DenyDelete=true};
        Check(Policy.Grant(f,Grant,Scope).State==State.RecoveryBlocked&&f.Receipt!=null&&f.Local.Length==1,"rollback failure blocks future activation");
        f=new Fake{ThrowRead=true};Check(Policy.Grant(f,Grant,Scope).State==State.Unavailable&&f.Writes==0,"read failure no grant");

        f=Existing();Check(Policy.Revoke(f,Revoke with{ExplicitlyApproved=false}).State==State.Denied&&f.Reads==0&&f.Writes==0,"revoke requires explicit intent");
        f=Existing();Check(Policy.Revoke(f,Revoke with{ReceiverStoppedVerified=false}).State==State.RecoveryBlocked&&f.Reads==0&&f.Writes==0,"revoke requires verified receiver stop");
        f=Existing();Check(Policy.Revoke(f,Revoke).State==State.Revoked&&f.Deletes==1&&f.ReceiptDeletes==1&&f.Receipt==null&&f.Local.Length==0&&f.Effective.Length==0,"exact rule revoke and absence readback");
        f=Existing();f.Receipt=null;
        Check(Policy.Revoke(f,Revoke).State==State.Foreign&&f.Deletes==0&&f.Local.Length==1,"receipt-less rule not deleted");
        f=Existing(Policy.Expected(Granted) with{RemoteAddresses=["Any"]});
        Check(Policy.Revoke(f,Revoke).State==State.Mismatch&&f.Deletes==0,"modified scope kept for explicit recovery");
        f=Existing();f.Local=[];f.Effective=[];
        Check(Policy.Revoke(f,Revoke).State==State.Revoked&&f.Deletes==0&&f.ReceiptDeletes==1,"already absent rule clears verified receipt only");
        f=Existing(active:Policy.Expected(Granted) with{Origin=Policy.RuleOrigin.GroupPolicy});
        Check(Policy.Revoke(f,Revoke).State==State.RecoveryBlocked&&f.Local.Length==0&&f.Effective.Length==1&&f.Receipt!=null,"revoke removes only owned local rule, GPO remains blocked");
        f=Existing();f.DenyDelete=true;
        Check(Policy.Revoke(f,Revoke).State==State.RecoveryBlocked&&f.Receipt!=null&&f.Local.Length==1,"delete failure cannot claim revoked");
        f=Existing();f.KeepEffectiveOnDelete=true;
        Check(Policy.Revoke(f,Revoke).State==State.RecoveryBlocked&&f.Effective.Length==1&&f.Receipt!=null,"effective absence required for revoke success");
        f=Existing();f.DenyReceiptDelete=true;
        Check(Policy.Revoke(f,Revoke).State==State.RecoveryBlocked&&f.Receipt!=null&&f.Local.Length==0,"receipt persistence failure not claimed revoked");
    }

    static int Main()
    {
        ScopeChecks();FilterChecks();LifecycleChecks();
        Console.WriteLine("PASS pure Connect firewall policy "+checks+" checks; no operating-system firewall API called");
        return 0;
    }
}
