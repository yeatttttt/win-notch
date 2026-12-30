using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace WinNotch.Integration.Connect;

// Pure firewall contract only. No OS API, elevation, installer, launch or production caller.
// A future adapter must derive NIC facts and installed trust independently, not from user/peer
// input, and keep the receipt in its protected machine-owned installation state.
internal static class ConnectFirewallPolicy
{
    internal enum InterfaceKind { Wired, Wireless }
    internal enum RuleOrigin { Local, GroupPolicy, Unknown }
    internal enum State { Absent, Foreign, Mismatch, EffectiveBlocked, Granted, Denied, RecoveryBlocked, Revoked, Unavailable }
    internal enum ReceiptPhase { Intent, Granted }
    // Eligible means independently verified, applicable private firewall policy and no known
    // blocking conflict. It never asserts actual LAN reachability or WFP/VPN behavior.
    internal enum EffectivePolicy { Unknown, Eligible, Blocked }
    internal sealed record VerifiedPrivateNic(Guid InterfaceId,string Address,int PrefixLength,string Alias,InterfaceKind Kind);
    internal sealed record Scope(string ProgramFiles,string Exe,string Version,string ManifestDigest,Guid InterfaceId,
        string LocalAddress,int PrefixLength,string RemoteCidr,string InterfaceAlias,InterfaceKind Kind);
    internal sealed record Receipt(Guid RuleId,Scope Scope,ReceiptPhase Phase);
    internal sealed record GrantIntent(Guid RuleId,Scope ExactScope,bool ExplicitlyApproved);
    internal sealed record RevokeIntent(Receipt ExactReceipt,bool ExplicitlyApproved,bool ReceiverStoppedVerified);

    // Every associated filter must be present in exactly the expected cardinality. A future
    // NetSecurity/WFP reader must reject unsupported/ambiguous values, never fill permissive defaults.
    internal sealed record Rule(Guid Id,RuleOrigin Origin,bool Enabled,string Direction,string Action,string Profile,
        int Protocol,IReadOnlyList<string> LocalPorts,IReadOnlyList<string> RemotePorts,IReadOnlyList<string> Programs,
        IReadOnlyList<string> LocalAddresses,IReadOnlyList<string> RemoteAddresses,IReadOnlyList<string> Interfaces,
        IReadOnlyList<string> InterfaceTypes,bool EdgeTraversalBlocked,bool OverrideBlockRules,
        string Service,string Package,string Authentication,string Encryption,string LocalUser,string RemoteUser,string RemoteMachine,
        bool LooseSourceMapping,bool LocalOnlyMapping);
    internal sealed record StoreView(Receipt? Receipt,IReadOnlyList<Rule> Local,IReadOnlyList<Rule> Effective,EffectivePolicy Policy=EffectivePolicy.Unknown);
    internal sealed record Result(State State,Receipt? Receipt=null);

    // Test/future broker boundary. This contract does not authorize or implement a real store.
    // The local rule ID is reserved before create; a failed/ambiguous create is never adopted.
    // All writes are compare-and-act against the exact immutable receipt or exact local rule.
    internal interface IStore
    {
        StoreView Read(Guid exactId);
        bool Reserve(Receipt intent);
        bool CreateLocal(Receipt intent,Rule exactRule);
        bool Commit(Receipt intent,Receipt granted);
        bool DeleteExactLocal(Receipt receipt,Rule exactRule);
        bool DeleteReceipt(Receipt exactReceipt);
    }

    internal static Scope BuildScope(InstalledHelperTrust.Result trust,string nativeProgramFiles,VerifiedPrivateNic nic)
    {
        if(trust.State!=InstalledHelperTrust.Availability.Verified||trust.Helper?.Package is not {} package||
            package.StageRoot!=null||!Canonical(nativeProgramFiles)||Path.GetPathRoot(nativeProgramFiles)==nativeProgramFiles)
            throw new InvalidDataException("installed helper trust unavailable");
        string container=Path.Combine(nativeProgramFiles,"WinNotch","Connect"),payload=Path.Combine(container,"payload");
        string exe=Path.Combine(payload,"WinNotch.Connect.Helper.exe");
        if(package.Root!=payload||package.Exe!=exe||package.ManifestPath!=Path.Combine(container,"package.manifest.json")||
            !Digest(package.Digest)||string.IsNullOrWhiteSpace(package.Version)||package.Version.Length>128)
            throw new InvalidDataException("installed helper path or pin mismatch");
        if(nic.InterfaceId==Guid.Empty||!Enum.IsDefined(nic.Kind)||!ValidAlias(nic.Alias)||
            !IPAddress.TryParse(nic.Address,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork||
            ip.ToString()!=nic.Address||!PrivateSubnet(ip,nic.PrefixLength,out string cidr))
            throw new InvalidDataException("verified private network scope required");
        return new(nativeProgramFiles,exe,package.Version,package.Digest.ToUpperInvariant(),nic.InterfaceId,
            nic.Address,nic.PrefixLength,cidr,nic.Alias,nic.Kind);
    }

    static bool ValidScope(Scope? s)
    {
        if(s==null||!Canonical(s.ProgramFiles)||Path.GetPathRoot(s.ProgramFiles)==s.ProgramFiles||
            s.Exe!=Path.Combine(s.ProgramFiles,"WinNotch","Connect","payload","WinNotch.Connect.Helper.exe")||
            !Digest(s.ManifestDigest)||string.IsNullOrWhiteSpace(s.Version)||s.Version.Length>128||
            s.InterfaceId==Guid.Empty||!Enum.IsDefined(s.Kind)||!ValidAlias(s.InterfaceAlias))return false;
        return IPAddress.TryParse(s.LocalAddress,out var ip)&&ip.AddressFamily==AddressFamily.InterNetwork&&
            ip.ToString()==s.LocalAddress&&PrivateSubnet(ip,s.PrefixLength,out string cidr)&&cidr==s.RemoteCidr;
    }
    static bool Canonical(string? path)
    {
        try{return path is {Length:>=3}&&path[1]==':'&&Path.IsPathFullyQualified(path)&&Path.GetFullPath(path)==path&&
            !path.AsSpan(2).Contains(':')&&!path.Contains('/')&&!path.EndsWith('.')&&!path.EndsWith(' ');}
        catch(Exception e) when(e is ArgumentException or NotSupportedException or IOException){return false;}
    }
    static bool Digest(string? value)=>value?.Length==64&&value.All(Uri.IsHexDigit);
    static bool ValidAlias(string? s)=>s is{Length:>0 and <=128}&&s.Trim()==s&&
        s.All(c=>!char.IsControl(c)&&!char.IsSurrogate(c)&&c is not('*' or '?' or '[' or ']')&&
            char.GetUnicodeCategory(c) is not(System.Globalization.UnicodeCategory.Format or
                System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator));
    static int Private(uint ip)=>ip>>24==10?1:(ip&0xfff00000)==0xac100000?2:(ip&0xffff0000)==0xc0a80000?3:0;
    static uint Number(IPAddress ip)=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
    static bool PrivateSubnet(IPAddress address,int prefix,out string cidr)
    {
        cidr="";
        if(prefix is <8 or >30||address.AddressFamily!=AddressFamily.InterNetwork)return false;
        uint ip=Number(address),mask=uint.MaxValue<<(32-prefix),network=ip&mask,broadcast=network|~mask;
        int block=Private(ip);
        if(block==0||ip==network||ip==broadcast||Private(network)!=block||Private(broadcast)!=block)return false;
        Span<byte> bytes=stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes,network);
        cidr=new IPAddress(bytes).ToString()+"/"+prefix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    internal static Rule Expected(Receipt receipt)
    {
        if(receipt.RuleId==Guid.Empty||!ValidScope(receipt.Scope))throw new InvalidDataException("invalid firewall receipt");
        var s=receipt.Scope;
        return new(receipt.RuleId,RuleOrigin.Local,true,"Inbound","Allow","Private",6,["53317"],["Any"],
            [s.Exe],[s.LocalAddress],[s.RemoteCidr],[s.InterfaceAlias],[s.Kind.ToString()],true,false,
            "Any","Any","NotRequired","NotRequired","Any","Any","Any",false,false);
    }
    static bool One(IReadOnlyList<string>? list,string value,bool ignoreCase=false)=>list is{Count:1}&&
        string.Equals(list[0],value,ignoreCase?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
    internal static bool Matches(Receipt receipt,Rule? actual)
    {
        if(actual==null||receipt.RuleId==Guid.Empty||!ValidScope(receipt.Scope))return false;
        var s=receipt.Scope;
        return actual.Id==receipt.RuleId&&actual.Origin==RuleOrigin.Local&&actual.Enabled&&actual.Direction=="Inbound"&&
            actual.Action=="Allow"&&actual.Profile=="Private"&&actual.Protocol==6&&One(actual.LocalPorts,"53317")&&
            One(actual.RemotePorts,"Any")&&One(actual.Programs,s.Exe,true)&&One(actual.LocalAddresses,s.LocalAddress)&&
            One(actual.RemoteAddresses,s.RemoteCidr)&&One(actual.Interfaces,s.InterfaceAlias,true)&&
            One(actual.InterfaceTypes,s.Kind.ToString())&&actual.EdgeTraversalBlocked&&!actual.OverrideBlockRules&&
            actual.Service=="Any"&&actual.Package=="Any"&&actual.Authentication=="NotRequired"&&actual.Encryption=="NotRequired"&&
            actual.LocalUser=="Any"&&actual.RemoteUser=="Any"&&actual.RemoteMachine=="Any"&&
            !actual.LooseSourceMapping&&!actual.LocalOnlyMapping;
    }
    static bool Empty(IReadOnlyList<Rule>? rules)=>rules is{Count:0};
    static bool SingleMatch(Receipt receipt,IReadOnlyList<Rule>? rules)=>rules is{Count:1}&&Matches(receipt,rules[0]);
    static bool Absent(StoreView v)=>Empty(v.Local)&&Empty(v.Effective);

    internal static Result Inspect(IStore store,Guid id,Scope currentScope)
    {
        if(id==Guid.Empty||!ValidScope(currentScope))return new(State.Mismatch);
        try{return InspectView(store.Read(id),id,currentScope);}
        catch(Exception e) when(e is not OutOfMemoryException){return new(State.Unavailable);}
    }
    static Result InspectView(StoreView v,Guid id,Scope scope)
    {
        if(v.Receipt is not {} r)return new(Absent(v)?State.Absent:State.Foreign);
        if(r.RuleId!=id||r.Scope!=scope||!Enum.IsDefined(r.Phase))return new(State.Mismatch,r);
        if(r.Phase!=ReceiptPhase.Granted)return new(State.RecoveryBlocked,r);
        if(Absent(v))return new(State.Absent,r);
        if(!SingleMatch(r,v.Local))return new(State.Mismatch,r);
        if(v.Policy!=EffectivePolicy.Eligible||!SingleMatch(r,v.Effective))return new(State.EffectiveBlocked,r);
        return new(State.Granted,r);
    }

    internal static Result Grant(IStore store,GrantIntent intent,Scope freshScope)
    {
        // No read or mutation on decline, stale scope or invalid intent.
        if(!intent.ExplicitlyApproved)return new(State.Denied);
        if(intent.RuleId==Guid.Empty||intent.ExactScope!=freshScope||!ValidScope(freshScope))return new(State.Mismatch);
        var pending=new Receipt(intent.RuleId,freshScope,ReceiptPhase.Intent);
        bool reserved=false,created=false;
        try
        {
            var before=store.Read(intent.RuleId);
            var prior=InspectView(before,intent.RuleId,freshScope);
            if(prior.State!=State.Absent||prior.Receipt!=null)return prior; // no implicit adoption/repair
            if(before.Policy!=EffectivePolicy.Eligible)return new(State.EffectiveBlocked);
            if(!store.Reserve(pending))return new(State.RecoveryBlocked);
            reserved=true;
            var expected=Expected(pending);
            if(!store.CreateLocal(pending,expected))
                return Abandon(store,pending,created:false);
            created=true;
            var after=store.Read(intent.RuleId);
            if(after.Receipt!=pending||after.Policy!=EffectivePolicy.Eligible||!SingleMatch(pending,after.Local)||!SingleMatch(pending,after.Effective))
                return Abandon(store,pending,true);
            var granted=pending with{Phase=ReceiptPhase.Granted};
            if(!store.Commit(pending,granted))return Abandon(store,pending,true);
            // A readback is authoritative, never a successful write call alone.
            var result=InspectView(store.Read(intent.RuleId),intent.RuleId,freshScope);
            return result.State==State.Granted?result:new(State.RecoveryBlocked,granted);
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            // Ambiguous create/commit exceptions do not authorize a guessed deletion.
            // If exact created state and original pending receipt can still be proved,
            // Abandon safely rolls back that exact local rule only.
            return reserved?Abandon(store,pending,created):new(State.Unavailable);
        }
    }

    static Result Abandon(IStore store,Receipt pending,bool created)
    {
        try
        {
            var v=store.Read(pending.RuleId);
            if(v.Receipt!=pending)return new(State.RecoveryBlocked,pending);
            if(created&&!Empty(v.Local))
            {
                if(!SingleMatch(pending,v.Local)||!store.DeleteExactLocal(pending,Expected(pending)))
                    return new(State.RecoveryBlocked,pending);
            }
            // Never delete a rule we did not positively create; a foreign/GPO active rule
            // also prevents claiming rollback completed.
            v=store.Read(pending.RuleId);
            if(v.Receipt!=pending||!Absent(v)||!store.DeleteReceipt(pending))return new(State.RecoveryBlocked,pending);
            v=store.Read(pending.RuleId);
            return v.Receipt==null&&Absent(v)?new(State.EffectiveBlocked):new(State.RecoveryBlocked,pending);
        }
        catch(Exception e) when(e is not OutOfMemoryException){return new(State.RecoveryBlocked,pending);}
    }

    internal static Result Revoke(IStore store,RevokeIntent intent)
    {
        if(!intent.ExplicitlyApproved)return new(State.Denied);
        if(!intent.ReceiverStoppedVerified)return new(State.RecoveryBlocked,intent.ExactReceipt);
        var r=intent.ExactReceipt;
        if(r.RuleId==Guid.Empty||r.Phase!=ReceiptPhase.Granted||!ValidScope(r.Scope))return new(State.Mismatch,r);
        try
        {
            var before=store.Read(r.RuleId);
            if(before.Receipt!=r)return new(State.Foreign,before.Receipt);
            if(!Empty(before.Local))
            {
                if(!SingleMatch(r,before.Local))return new(State.Mismatch,r);
                if(!store.DeleteExactLocal(r,Expected(r)))return new(State.RecoveryBlocked,r);
            }
            // Remove only the owned local rule, never an effective/GPO lookalike.
            // If effective state still has any rule, preserve receipt and report blocked.
            var after=store.Read(r.RuleId);
            if(after.Receipt!=r||!Absent(after)||!store.DeleteReceipt(r))return new(State.RecoveryBlocked,r);
            var final=store.Read(r.RuleId);
            return final.Receipt==null&&Absent(final)?new(State.Revoked):new(State.RecoveryBlocked,r);
        }
        catch(Exception e) when(e is not OutOfMemoryException){return new(State.RecoveryBlocked,r);}
    }
}
