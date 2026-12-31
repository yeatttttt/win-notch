using System;
using System.Collections.Generic;
using System.Linq;
using Scope=WinNotch.Integration.Connect.DeferredPhoneSendQueue.VerifiedScope;

namespace WinNotch.Integration.Connect;

// Pure detached view admission. These are presentation guards, not transport
// evidence/authority. The owner still revalidates the live coordinator, route,
// phone pin, selected cache and exact consent. No I/O, network or WPF.
internal static class ConnectSendViewAdmission
{
    internal const int MaximumPeerRows=32;
    static readonly string WireDigestPlaceholder=new('0',64);

    static bool ValidPeer(SendPeerView? peer)=>peer!=null&&peer.PreviouslyVerified&&
        PhoneSendProtocol.ValidPeerLabel(peer.Label)&&DeferredPhoneSendQueue.ValidScope(peer.ExactScope);

    static bool FreezePeers(IReadOnlyList<SendPeerView>? input,out SendPeerView[] copy)
    {
        copy=[];
        if(input==null||input.Count<0||input.Count>MaximumPeerRows)return false;
        int count=input.Count;var rows=new List<SendPeerView>();
        try
        {
            foreach(var peer in input)
            {
                if(peer==null||rows.Count>=MaximumPeerRows)return false;
                rows.Add(peer);
            }
            if(rows.Count!=count||input.Count!=count)return false;
            copy=rows.ToArray();return true;
        }
        catch(InvalidOperationException){return false;}
    }

    // Count ALL exact-scope rows before filtering validity. A duplicate with
    // different label/reachability or unverified/malformed display data still
    // makes that identity ambiguous. Do not select either row.
    internal static IReadOnlyList<SendPeerView> AdmissiblePeers(IReadOnlyList<SendPeerView>? input)
    {
        if(!FreezePeers(input,out var rows))return Array.Empty<SendPeerView>();
        var unique=rows.GroupBy(p=>p.ExactScope).Where(g=>g.Count()==1).Select(g=>g.Single()).Where(ValidPeer).ToArray();
        return Array.AsReadOnly(unique);
    }
    static bool ExactUnique(SendPeerView chosen,IReadOnlyList<SendPeerView>? input)
    {
        if(!ValidPeer(chosen)||!FreezePeers(input,out var rows))return false;
        var matches=rows.Where(p=>p.ExactScope==chosen.ExactScope).ToArray();
        return matches.Length==1&&matches[0]==chosen;
    }

    // Use this to retain the exact displayed draft, rather than a mutable
    // owner list. Names must pass the same Windows filename rules as the wire
    // manifest; queue IDs and digest use the same canonical pure queue policy.
    internal static SendDraftView? FreezeDraft(SendDraftView? draft)
    {
        if(draft==null||draft.Nonce==Guid.Empty||draft.ViewInstance==Guid.Empty||draft.RouteRevision<0||
           !DeferredPhoneSendQueue.ValidManifestDigest(draft.ManifestSha256)||draft.Files==null||
           draft.Files.Count is <1 or >PhoneSendProtocol.MaximumFiles)return null;
        int count=draft.Files.Count;long total=0;var ids=new HashSet<string>(StringComparer.Ordinal);var files=new List<SendFileView>();
        try
        {
            foreach(var file in draft.Files)
            {
                if(file==null||files.Count>=PhoneSendProtocol.MaximumFiles||!DeferredPhoneSendQueue.ValidSelectedId(file.Id)||
                   !PhoneSendProtocol.ValidFileMetadata(new(file.Id,file.Name,file.Bytes,"application/octet-stream",WireDigestPlaceholder))||
                   file.Bytes>PhoneSendProtocol.MaximumTotalBytes-total||!ids.Add(file.Id))return null;
                total+=file.Bytes;files.Add(file);
            }
            if(files.Count!=count||draft.Files.Count!=count)return null;
            return draft with{Files=Array.AsReadOnly(files.ToArray())};
        }
        catch(InvalidOperationException){return null;}
    }
    static bool SameDraft(SendDraftView a,SendDraftView b)=>a.Nonce==b.Nonce&&a.ViewInstance==b.ViewInstance&&
        a.RouteRevision==b.RouteRevision&&a.ManifestSha256==b.ManifestSha256&&a.ShelfCopied==b.ShelfCopied&&a.Files.SequenceEqual(b.Files);

    // Caller must retain the exact displayed immutable snapshot/draft. Before
    // any owner command, recheck both the shown and current bounded peer rows
    // and current draft. Record equality protects stale reachability and label;
    // scope multiplicity is checked independently of that equality.
    internal static SendApproval? TryApprove(SendViewSnapshot? shown,SendViewSnapshot? live,SendPeerView? chosen,bool deferred)
    {
        if(shown==null||live==null||chosen==null||shown.Revision<0||shown.Revision!=live.Revision||
           !ExactUnique(chosen,shown.Peers)||!ExactUnique(chosen,live.Peers)||!deferred&&!chosen.Reachable)return null;
        var display=FreezeDraft(shown.Draft);var current=FreezeDraft(live.Draft);
        if(display==null||current==null||!SameDraft(display,current))return null;
        return new(shown.Revision,display.Nonce,display.ViewInstance,display.RouteRevision,display.ManifestSha256,
            chosen.ExactScope,Array.AsReadOnly(display.Files.Select(f=>f.Id).ToArray()),deferred,DeferredPhoneSendQueue.MaximumLifetime);
    }
}
