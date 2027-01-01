using WinNotch.Integration.Connect;
using Policy=WinNotch.Integration.Connect.ConnectSendViewAdmission;
using Scope=WinNotch.Integration.Connect.DeferredPhoneSendQueue.VerifiedScope;
using Wire=WinNotch.Integration.Connect.PhoneSendProtocol;

static class Program
{
    static int checks;
    static readonly Scope Phone=new("22222222-2222-3333-4444-555555555555","11111111-2222-3333-4444-555555555555",
        "192.168.10.2",24,"192.168.10.3",53317,new string('A',64));
    static readonly SendPeerView Verified=new("My phone",Phone,true,true);
    static readonly SendFileView A=new("a","fixture фото.jpg",101),B=new("b","fixture.pdf",102);
    static readonly SendDraftView Draft=new(Guid.NewGuid(),Guid.NewGuid(),4,new string('C',64),[A,B],true);
    static void Check(bool success,string label){if(!success)throw new InvalidOperationException(label);checks++;}
    static SendViewSnapshot Snapshot(IReadOnlyList<SendPeerView>? peers=null,SendDraftView? draft=null,long revision=1)=>new(revision,peers??[Verified],draft??Draft,[]);
    static SendApproval? Approve(SendViewSnapshot? shown=null,SendViewSnapshot? live=null,SendPeerView? selected=null,bool deferred=false)=>
        Policy.TryApprove(shown??Snapshot(),live??Snapshot(),selected??Verified,deferred);
    static void PeerCases()
    {
        Check(Policy.AdmissiblePeers([Verified]).SequenceEqual([Verified]),"single exact verified peer");
        Check(Policy.AdmissiblePeers([Verified with{PreviouslyVerified=false}]).Count==0,"unverified excluded");
        var dupCases=new[]{Verified,Verified with{Label="Another label"},Verified with{Reachable=false},Verified with{PreviouslyVerified=false},Verified with{Label="bad\nlabel"}};
        foreach(var duplicate in dupCases)
        {
            var rows=new[]{Verified,duplicate};
            Check(Policy.AdmissiblePeers(rows).Count==0,"duplicate exact scope hidden");
            Check(Approve(live:Snapshot(rows))==null,"same revision duplicate exact scope denied at owner command");
            Check(Approve(shown:Snapshot(rows))==null,"duplicate shown scope denied");
        }
        var other=Verified with{ExactScope=Phone with{PhoneDerSha256=new string('B',64)}};
        Check(Policy.AdmissiblePeers([Verified,other]).Count==2,"distinct scopes independently selectable");
        Check(Approve(live:Snapshot([other]))==null,"scope replacement cannot inherit");
        Check(Approve(live:Snapshot([Verified with{Label="renamed"}]))==null,"same scope stale label refused");
        Check(Approve(live:Snapshot([Verified with{Reachable=false}]))==null,"same scope stale reachability refused");
        var offline=Verified with{Reachable=false};
        Check(Approve(Snapshot([offline]),Snapshot([offline]),offline)==null,"offline immediate refused");
        Check(Approve(Snapshot([offline]),Snapshot([offline]),offline,true)?.Defer==true,"offline explicit deferred allowed");
        foreach(string label in new[]{""," ",new string('x',129),"bad\nlabel","bad\u202elabel","\ud800"})
        {
            var bad=Verified with{Label=label};
            Check(Policy.AdmissiblePeers([bad]).Count==0&&Approve(Snapshot([bad]),Snapshot([bad]),bad)==null,"unsafe peer label denied");
        }
        foreach(var badScope in new[]{Phone with{NetworkId="net"},Phone with{InterfaceId=Guid.Empty.ToString("D")},Phone with{RemotePort=443},
            Phone with{RemoteAddress="192.168.11.3"},Phone with{RemoteAddress=Phone.LocalAddress},Phone with{RemoteAddress="192.168.10.255"},
            Phone with{PhoneDerSha256=new string('a',64)},Phone with{PhoneDerSha256="short"}})
        {
            var bad=Verified with{ExactScope=badScope};
            Check(Policy.AdmissiblePeers([bad]).Count==0&&Approve(Snapshot([bad]),Snapshot([bad]),bad)==null,"malformed scope denied");
        }
        var capped=Enumerable.Range(3,Policy.MaximumPeerRows).Select(i=>Verified with{ExactScope=Phone with{RemoteAddress=$"192.168.10.{i}"}}).ToArray();
        Check(Policy.AdmissiblePeers(capped).Count==Policy.MaximumPeerRows,"peer count boundary accepted");
        Check(Policy.AdmissiblePeers(capped.Append(other).ToArray()).Count==0&&Approve(live:Snapshot(capped.Append(other).ToArray()))==null,"oversized peer snapshot refused");
        Check(Policy.AdmissiblePeers(null).Count==0&&Policy.AdmissiblePeers([Verified,null!]).Count==0,"malformed peer list refused");
    }
    static void DraftCases()
    {
        Check(Policy.FreezeDraft(Draft)!=null,"valid localized filename");
        foreach(string name in new[]{""," ","..","a.txt:stream","../a","a\\b","CON.txt","LPT1","x.","x ","a\n.txt","a\u202e.txt","\ud800",new string('a',256)})
            Check(Policy.FreezeDraft(Draft with{Files=[A with{Name=name}]})==null,"unsafe file name denied");
        foreach(string id in new[]{""," ","a.b","a~b","a/b","a\n","я",new string('a',129)})
            Check(Policy.FreezeDraft(Draft with{Files=[A with{Id=id}]})==null,"noncanonical queue ID denied");
        Check(Policy.FreezeDraft(Draft with{Files=[A,A with{Name="other"}]})==null,"duplicate file id denied");
        Check(Policy.FreezeDraft(Draft with{Files=[]})==null,"empty selection refused");
        Check(Policy.FreezeDraft(Draft with{Files=[A with{Bytes=-1}]})==null&&Policy.FreezeDraft(Draft with{Files=[A with{Bytes=long.MaxValue}]})==null,"negative/huge file denied");
        Check(Policy.FreezeDraft(Draft with{Files=[A with{Bytes=Wire.MaximumFileBytes+1}]})==null,"individual file maximum");
        Check(Policy.FreezeDraft(Draft with{Files=[A with{Bytes=Wire.MaximumFileBytes},B with{Bytes=Wire.MaximumFileBytes}]})!=null,"128MiB exact total allowed");
        Check(Policy.FreezeDraft(Draft with{Files=[A with{Bytes=Wire.MaximumFileBytes},B with{Bytes=Wire.MaximumFileBytes},new("c","x",1)]})==null,"128MiB total exceeded");
        var sixteen=Enumerable.Range(0,Wire.MaximumFiles).Select(i=>new SendFileView("i"+i,"fixture.txt",0)).ToArray();
        Check(Policy.FreezeDraft(Draft with{Files=sixteen})!=null,"16 zero length files allowed");
        Check(Policy.FreezeDraft(Draft with{Files=sixteen.Append(new("extra","x",0)).ToArray()})==null,"17 files refused");
        foreach(var malformed in new[]{Draft with{Nonce=Guid.Empty},Draft with{ViewInstance=Guid.Empty},Draft with{RouteRevision=-1},
            Draft with{ManifestSha256=new string('c',64)},Draft with{ManifestSha256="short"},Draft with{Files=[null!]}})
            Check(Policy.FreezeDraft(malformed)==null&&Approve(shown:Snapshot(draft:malformed),live:Snapshot(draft:malformed))==null,"malformed draft denied");
        var data=new List<SendFileView>{A,B};var frozen=Policy.FreezeDraft(Draft with{Files=data})!;
        data[0]=A with{Name="replacement"};
        Check(frozen.Files.SequenceEqual([A,B]),"shown draft immutable against caller list change");
    }
    static void ApprovalCases()
    {
        var permit=Approve();
        Check(permit!=null&&permit.Revision==1&&permit.Nonce==Draft.Nonce&&permit.ViewInstance==Draft.ViewInstance&&permit.RouteRevision==Draft.RouteRevision&&
           permit.ManifestSha256==Draft.ManifestSha256&&permit.ExactScope==Phone&&permit.SelectedIds.SequenceEqual(["a","b"])&&!permit.Defer&&
           permit.Lifetime==DeferredPhoneSendQueue.MaximumLifetime,"exact owner-facing consent only");
        Check(Approve(live:Snapshot(revision:2))==null&&Approve(shown:Snapshot(revision:-1),live:Snapshot(revision:-1))==null,"stale/invalid revision refused");
        foreach(var changed in new[]{Draft with{Nonce=Guid.NewGuid()},Draft with{ViewInstance=Guid.NewGuid()},Draft with{RouteRevision=5},
            Draft with{ManifestSha256=new string('D',64)},Draft with{ShelfCopied=false},Draft with{Files=[B,A]},Draft with{Files=[A with{Bytes=102},B]},Draft with{Files=[A with{Name="different.jpg"},B]}})
            Check(Approve(live:Snapshot(draft:changed))==null,"changed exact origin/selection refused even same revision");
        var data=new List<SendFileView>{A,B};var shown=Snapshot(draft:Policy.FreezeDraft(Draft with{Files=data}));
        var live=Snapshot(draft:Draft with{Files=data});
        var issued=Approve(shown,live)!;data[0]=A with{Id="replace"};
        Check(issued.SelectedIds.SequenceEqual(["a","b"])&&Approve(shown,live)==null,"approval immutable; stale current list refused");
    }
    static void Main(){PeerCases();DraftCases();ApprovalCases();Console.WriteLine($"PASS outbound view admission {checks} pure checks");}
}
