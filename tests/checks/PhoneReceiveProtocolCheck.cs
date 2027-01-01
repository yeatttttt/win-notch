using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Proto=WinNotch.Integration.PhoneReceiveProtocol;
using Stage=WinNotch.Integration.PhoneReceiveStage;

internal static class PhoneReceiveProtocolCheck
{
    static int checks;
    static readonly byte[] payload=[1,2,3,4];
    static readonly string hash=Convert.ToHexString(SHA256.HashData(payload));
    static readonly string cert=new('A',64), otherCert=new('B',64);
    static readonly Proto.Peer peer=new(true,IPAddress.Parse("192.0.2.10"),cert);
    static readonly string good="""
        {"info":{"alias":"Test Phone","version":"2.2","protocol":"https","fingerprint":"CERT"},
          "files":{"a":{"id":"a","fileName":"one.png","size":4,"fileType":"image/png","sha256":"HASH","preview":null},
                   "b":{"id":"b","fileName":"two.png","size":0,"fileType":"image/png","metadata":{"modified":"ignored"}}}}
        """.Replace("HASH",hash).Replace("CERT",cert);
    static KeyValuePair<string,string>[] Q(params string[] values)=>Enumerable.Range(0,values.Length/2)
        .Select(i=>new KeyValuePair<string,string>(values[2*i],values[2*i+1])).ToArray();
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Phone receive protocol: "+label);
        checks++;Console.WriteLine("OK phone protocol "+label);
    }
    sealed class Clock:TimeProvider
    {
        long seconds;
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>seconds;
        internal void Advance(long n)=>seconds+=n;
    }
    static Proto.Request Request(string path,string? text=null,Proto.Peer? source=null,
        KeyValuePair<string,string>[]? query=null,string method="POST",byte[]? body=null,long? length=null)
    {
        var bytes=body??(text==null?[]:Encoding.UTF8.GetBytes(text));
        return new(method,path,source??peer,query??[],length??bytes.Length,new MemoryStream(bytes));
    }
    static async Task<Proto.Response> Call(Proto proto,Proto.Request request,CancellationToken cancel=default)
    {
        using(request.Body)return await proto.HandleAsync(request,cancel);
    }
    static async Task Expect(Proto proto,int code,Proto.Request request,string label)
    {
        var result=await Call(proto,request);
        Check(result.Status==code&&result.Body==null,label+" ["+result.Status+"]");
    }
    static KeyValuePair<string,string>[] Upload(Proto.AdmissionBody body,string id="a",string? token=null)=>
        Q("sessionId",body.SessionId,"fileId",id,"token",token??body.Files[id]);

    internal static void Run()=>RunAsync().GetAwaiter().GetResult();
    static async Task RunAsync()
    {
        var root=Path.Combine(Path.GetTempPath(),"wnc-protocol-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var stage=new Stage(root);
        try
        {
            int prompts=0;
            Proto.LocalOffer? seen=null;
            var proto=new Proto(stage,(offer,ct)=>{
                seen=offer;prompts++;return Task.FromResult<Proto.LocalDecision?>(new(offer.Offer,["a"]));
            });
            await Expect(proto,403,Request(Proto.PreparePath,good),"default off");
            stage.SetEnabledLocally(true);
            await Expect(proto,403,Request(Proto.PreparePath,good,peer with {Tls=false}),"HTTP forbidden");
            await Expect(proto,403,Request(Proto.PreparePath,good,peer with {ClientCertificateSha256=null}),"no certificate forbidden");
            await Expect(proto,403,Request(Proto.PreparePath,good,peer with {RemoteAddress=null}),"actual endpoint required");
            await Expect(proto,404,Request("/api/localsend/v2/download"),"reverse route absent");
            await Expect(proto,404,Request("/api/localsend/v2/prepare-upload/"),"exact route only");
            await Expect(proto,405,Request(Proto.PreparePath,good,method:"GET"),"POST only");
            await Expect(proto,400,Request(Proto.PreparePath,good,query:Q("pin","123456")),"no silent PIN mode");
            await Expect(proto,413,Request(Proto.PreparePath,good,length:Proto.MaximumMetadataBytes+1),"declared metadata bound");
            await Expect(proto,413,Request(Proto.PreparePath,body:new byte[Proto.MaximumMetadataBytes+1],length:0),"actual metadata bound");
            await Expect(proto,400,Request(Proto.PreparePath,good,length:1),"metadata declared mismatch");
            await Expect(proto,400,Request(Proto.PreparePath,"{"),"malformed JSON");
            await Expect(proto,400,Request(Proto.PreparePath,good.Replace("\"alias\":","\"alias\":\"spoof\",\"alias\":")),"duplicate JSON key");
            await Expect(proto,400,Request(Proto.PreparePath,good.Replace("\"id\":\"a\"","\"id\":\"b\"")),"map key must match file id");
            await Expect(proto,400,Request(Proto.PreparePath,good.Replace("\"preview\":null","\"preview\":\"text\"")),"preview rejected");
            await Expect(proto,400,Request(Proto.PreparePath,good.Replace("2.2","3.0")),"unsupported version");
            await Expect(proto,400,Request(Proto.PreparePath,good.Replace("https","http")),"non TLS claim rejected");
            await Expect(proto,400,Request(Proto.PreparePath,good.Replace("one.png","../one.png")),"core filename validation");
            await Expect(proto,403,Request(Proto.PreparePath,good.Replace(cert,otherCert)),"claimed fingerprint mismatch rejected");
            Check(prompts==0,"invalid requests never surface local prompts");
            var result=await Call(proto,Request(Proto.PreparePath,good));
            Check(result.Status==200&&result.Body!=null&&result.Body.Files.Count==1&&result.Body.Files.ContainsKey("a"),"local partial consent only");
            var admission=result.Body!;
            Check(seen!=null&&seen.Offer.Files.Count==2&&seen.CertificateSha256==cert&&seen.ActualPeer.Equals(peer.RemoteAddress),
                "actual certificate/address shown, matching claim not authority");
            using(var doc=JsonDocument.Parse(JsonSerializer.Serialize(result.Body)))
                Check(doc.RootElement.GetProperty("sessionId").GetString()==admission.SessionId&&
                    doc.RootElement.GetProperty("files").GetProperty("a").GetString()==admission.Files["a"],"wire response names");
            await Expect(proto,409,Request(Proto.PreparePath,good),"one admitted session");
            var upload=Request(Proto.UploadPath,query:Upload(admission),body:payload) with {ContentLength=null};
            await Expect(proto,403,Request(Proto.UploadPath,source:peer with {ClientCertificateSha256=otherCert},
                query:Upload(admission),body:payload),"same IP different TLS certificate rejected");
            await Expect(proto,403,Request(Proto.UploadPath,source:peer with {RemoteAddress=IPAddress.Parse("192.0.2.11")},
                query:Upload(admission),body:payload),"same certificate different IP rejected");
            await Expect(proto,400,Request(Proto.UploadPath,query:Q("sessionId",admission.SessionId,"fileId","a","fileId","b"),body:payload),"duplicate query rejected");
            await Expect(proto,400,Request(Proto.UploadPath,query:Q("sessionId",admission.SessionId,"fileId","a","token","bad"),body:payload),"wrong token format");
            await Expect(proto,403,Request(Proto.UploadPath,query:Upload(admission,"b",cert),body:[]),"unapproved file rejected");
            await Expect(proto,413,Request(Proto.UploadPath,query:Upload(admission),length:Stage.MaximumFileBytes+1),"upload declared bound");
            await Expect(proto,400,Request(Proto.UploadPath,query:Upload(admission),body:payload,length:3),"declared upload length must match metadata");
            await Expect(proto,200,upload,"chunked file upload succeeds");
            await Expect(proto,403,Request(Proto.UploadPath,query:Upload(admission),body:payload),"one use token");
            await Expect(proto,403,Request(Proto.CancelPath,source:peer with {ClientCertificateSha256=otherCert},
                query:Q("sessionId",admission.SessionId)),"cancel requires actual peer cert");
            await Expect(proto,400,Request(Proto.CancelPath,query:Q("sessionId",admission.SessionId),body:[1]),"cancel body forbidden");
            await Expect(proto,200,Request(Proto.CancelPath,query:Q("sessionId",admission.SessionId)),"late cancel no body");
            Check(Directory.GetFiles(root,"*.ready",SearchOption.AllDirectories).Length==1,"late cancel preserves completed stage");
            stage.SetEnabledLocally(false);
            stage.SetEnabledLocally(true);
            result=await Call(proto,Request(Proto.PreparePath,good));
            admission=result.Body!;
            await Expect(proto,422,Request(Proto.UploadPath,query:Upload(admission),body:[1,1,1,1]),"checksum mismatch status");
            await Expect(proto,403,Request(Proto.UploadPath,query:Upload(admission),body:payload),"mismatch burns token");
            stage.SetEnabledLocally(false);
            stage.SetEnabledLocally(true);

            result=await Call(proto,Request(Proto.PreparePath,good));
            admission=result.Body!;
            await Expect(proto,200,Request(Proto.CancelPath,query:Q("sessionId",admission.SessionId)),"unfinished session cancelled");
            await Expect(proto,403,Request(Proto.UploadPath,query:Upload(admission),body:payload),"cancelled session rejects upload");
            Check(Directory.GetDirectories(root).Length==0,"cancel removes owned staging");

            var reject=new Proto(stage,(offer,ct)=>Task.FromResult<Proto.LocalDecision?>(null));
            await Expect(reject,403,Request(Proto.PreparePath,good),"human rejection");
            await Expect(reject,403,Request(Proto.PreparePath,good),"rejected offer not retained");
            var stale=new Proto(stage,(offer,ct)=>Task.FromResult<Proto.LocalDecision?>(
                new(new Stage.Offer(offer.Offer.Alias,offer.Offer.Files),["a"])));
            await Expect(stale,403,Request(Proto.PreparePath,good),"lookalike consent rejected");
            var callbackFailure=new Proto(stage,(offer,ct)=>throw new InvalidOperationException("private"));
            await Expect(callbackFailure,500,Request(Proto.PreparePath,good),"callback failure typed and cleaned");

            var waiting=new TaskCompletionSource<Proto.LocalDecision?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var promptEntered=new TaskCompletionSource<Proto.LocalOffer>(TaskCreationOptions.RunContinuationsAsynchronously);
            var held=new Proto(stage,(offer,ct)=>{
                promptEntered.TrySetResult(offer);
                return waiting.Task;
            });
            using(var cancel=new CancellationTokenSource())
            {
                var response=Call(held,Request(Proto.PreparePath,good),cancel.Token);
                var exact=await promptEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                Check(!response.IsCompleted,"transport waits for local decision");
                await Expect(held,409,Request(Proto.PreparePath,good),"pending prompt limited");
                cancel.Cancel();
                Check((await response.WaitAsync(TimeSpan.FromSeconds(2))).Status==403,"disconnect closes exact offer");
                await Expect(held,409,Request(Proto.PreparePath,good),"orphan prompt still occupies one slot");
                waiting.SetResult(new(exact.Offer,["a"]));
                Check(Directory.GetDirectories(root).Length==0,"late consent cannot stage a session");
            }

            var clock=new Clock();
            var rate=new Proto(stage,(offer,ct)=>Task.FromResult<Proto.LocalDecision?>(null),clock);
            for(int i=0;i<48;i++)
                Check((await Call(rate,Request("/unknown"))).Status==404,"rate allowed attempt "+i);
            await Expect(rate,429,Request("/unknown"),"per-peer cap");
            clock.Advance(60);
            await Expect(rate,404,Request("/unknown"),"monotonic rate window resets");
            for(int i=11;i<42;i++)
                Check((await Call(rate,Request("/unknown",source:peer with {RemoteAddress=IPAddress.Parse("192.0.2."+i)}))).Status==404,"bounded peer entry "+i);
            await Expect(rate,429,Request("/unknown",source:peer with {RemoteAddress=IPAddress.Parse("192.0.2.42")}),"peer table bounded");
            clock.Advance(60);
            bool allAllowed=true;
            for(int i=10;i<13;i++)for(int j=0;j<40;j++)
                allAllowed&=(await Call(rate,Request("/unknown",source:peer with {RemoteAddress=IPAddress.Parse("192.0.2."+i)}))).Status==404;
            Check(allAllowed,"global 120 attempts budget");
            await Expect(rate,429,Request("/unknown",source:peer with {RemoteAddress=IPAddress.Parse("192.0.2.13")}),"global rate cap");
            Check(Directory.GetFileSystemEntries(root).Length==0,"no staged leftovers");
        }
        finally
        {
            stage.SetEnabledLocally(false);
            Directory.Delete(root,false);
        }
        Console.WriteLine("PASS phone receive protocol "+checks+" checks");
    }
}
