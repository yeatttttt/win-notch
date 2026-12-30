using System.IO;
using System.Net;
using System.Security.Cryptography;
using WinNotch.Integration;
using Stage=WinNotch.Integration.PhoneReceiveStage;
using Code=WinNotch.Integration.PhoneReceiveStage.Code;

internal static class PhoneReceiveStageCheck
{
    static int checks;
    static readonly IPAddress Peer=IPAddress.Parse("192.0.2.10"), Other=IPAddress.Parse("192.0.2.11");
    static readonly byte[] Bytes=[4,5,6,7];
    static readonly string Hash=Convert.ToHexString(SHA256.HashData(Bytes));
    static void Check(bool success,string label)
    {
        if(!success)throw new InvalidOperationException("Phone receive: "+label);
        checks++;Console.WriteLine("OK phone receive "+label);
    }
    static bool Fails(Code expected,Action action)
    {
        try{action();return false;}catch(Stage.Refusal e){return e.Reason==expected;}
    }
    static bool Fails(Code expected,Func<Task> action)=>Fails(expected,()=>action().GetAwaiter().GetResult());
    sealed class Clock:TimeProvider
    {
        long ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>ticks;
        internal void Advance(TimeSpan value)=>ticks+=value.Ticks;
    }
    // A cooperative fake HTTP body blocked before EOF. No listener or device is involved.
    sealed class HeldStream(byte[] content):MemoryStream(content)
    {
        readonly TaskCompletionSource entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly TaskCompletionSource release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Entered=>entered.Task;
        internal void Release()=>release.TrySetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancel=default)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancel).ConfigureAwait(false);
            return await base.ReadAsync(buffer,cancel).ConfigureAwait(false);
        }
    }
    static Stage.Metadata Item(string id="a",string name="photo.png",long size=4,string? sha=null)
        =>new(id,name,size,"image/png",sha);
    static Stage.Offer Request(Stage stage,params Stage.Metadata[] files)=>stage.PrepareFromPeer(true,Peer,"Phone",files);
    static Stage.Admission Accept(Stage stage,params Stage.Metadata[] files)
    {
        var offer=Request(stage,files);
        return stage.ApproveLocally(offer,files.Select(x=>x.Id));
    }
    static Task<Stage.Received> Upload(Stage stage,Stage.Admission a,string id,Stream input)
        =>stage.ReceiveAsync(true,Peer,a.SessionId,id,a.Tokens[id],input);
    static string[] Dirs(string root)=>Directory.GetDirectories(root);
    static string[] Files(string root)=>Directory.GetFiles(root,"*",SearchOption.TopDirectoryOnly);
    // Test-only entry for an owned reparse fixture supplied by the test runner.
    static bool ReparseRejected(string path)
    {
        bool reparse=false;
        for(DirectoryInfo? info=new(path);info!=null;info=info.Parent)
        {
            var attributes=File.GetAttributes(info.FullName);
            if((attributes&FileAttributes.Directory)==0)throw new InvalidOperationException("Expected directory fixture.");
            reparse|=(attributes&FileAttributes.ReparsePoint)!=0;
        }
        if(!reparse)throw new InvalidOperationException("Expected a directory reparse fixture.");
        var stage=new Stage(path);
        stage.SetEnabledLocally(true);
        var offer=Request(stage,Item());
        return Fails(Code.Storage,()=>stage.ApproveLocally(offer,["a"]));
    }
    internal static void RunReparse(string path)
    {
        Check(ReparseRejected(path),"directory reparse ancestry rejected");
    }
    internal static void Run()
    {
        checks=0;
        string root=Path.Combine(Path.GetTempPath(),"WinNotch-Connect-check-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string sentinel=Path.Combine(root,"existing.txt");
        File.WriteAllText(sentinel,"untouched");
        try
        {
            var clock=new Clock();
            var stage=new Stage(root,clock);
            Check(Fails(Code.Disabled,()=>Request(stage,Item())), "default disabled");
            Check(Dirs(root).Length==0,"disabled and constructor do not create staging");
            stage.SetEnabledLocally(true);
            Check(Fails(Code.Forbidden,()=>stage.PrepareFromPeer(false,Peer,"Phone",[Item()])), "HTTP rejected");
            foreach(string name in new[]{"../bad","a/b","a\\b","X:\\bad","name:stream","CON","NUL.txt","COM1.jpg","LPT².png",
                     "CONIN$.txt","bad.","bad "," bad","..",".","a?b","a\u202eb","a\u2028b","a\0b","e\u0301.txt"})
                Check(Fails(Code.Invalid,()=>Request(stage,Item(name:name))),"reject unsafe name "+Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(name)));
            Check(Fails(Code.Invalid,()=>Request(stage,Item("a","A.png"),Item("b","a.PNG"))),"case-insensitive duplicate name");
            Check(Fails(Code.Invalid,()=>Request(stage,Item("a","A.png"),Item("a","B.png"))),"duplicate peer id");
            Check(Fails(Code.Invalid,()=>Request(stage,Item("../a"))),"unsafe opaque id rejected");
            Check(Fails(Code.Invalid,()=>Request(stage,Item(size:-1))),"negative byte count");
            Check(Fails(Code.Invalid,()=>Request(stage,Item(size:Stage.MaximumFileBytes+1))),"file size bound");
            Check(Fails(Code.Invalid,()=>Request(stage,Item("a","a",Stage.MaximumFileBytes),Item("b","b",Stage.MaximumFileBytes),Item("c","c",1))),"session byte bound");
            Check(Fails(Code.Invalid,()=>Request(stage,Enumerable.Range(0,Stage.MaximumFiles+1).Select(i=>Item($"a{i}",$"f{i}.png")).ToArray())),"count bound");
            Check(Fails(Code.Invalid,()=>Request(stage,Item(sha:"bad"))),"malformed expected hash");
            Check(Fails(Code.Invalid,()=>stage.PrepareFromPeer(true,Peer,"bad\u202e",[Item()])),"unsafe sender display alias");
            Check(Fails(Code.Invalid,()=>Request(stage,Item() with{MediaType="evil\r\n/x"})),"unsafe MIME metadata");
            var list=new[]{Item("a","photo.png",4,Hash.ToLowerInvariant()),Item("b","note.txt",4)};
            var offer=stage.PrepareFromPeer(true,Peer,"Phone",list);
            list[0]=Item("bad","replacement.txt");
            Check(offer.Files[0].Id=="a"&&offer.Files[0].Sha256==Hash&&Dirs(root).Length==0,"immutable offer snapshots exact validated metadata without IO");
            Check(Fails(Code.Busy,()=>Request(stage,Item())),"one pending offer at a time");
            Check(Fails(Code.Forbidden,()=>stage.ApproveLocally(new Stage.Offer(offer.Alias,offer.Files),["a"])),"lookalike consent rejected");
            Check(Fails(Code.Invalid,()=>stage.ApproveLocally(offer,[]))&&Fails(Code.Invalid,()=>stage.ApproveLocally(offer,["a","a"]))&&
                Fails(Code.Invalid,()=>stage.ApproveLocally(offer,["unknown"])),"explicit valid nonempty unique selection required");
            var admitted=stage.ApproveLocally(offer,["a"]);
            Check(admitted.Tokens.Count==1&&!admitted.Tokens.ContainsKey("b")&&admitted.SessionId.Length==64&&admitted.Tokens["a"].Length==64&&
                admitted.Tokens["a"]!=admitted.SessionId,"admission grants selected file only and opaque distinct secrets");
            Check(Fails(Code.Forbidden,()=>stage.ApproveLocally(offer,["a"])),"consent replay denied");
            Check(Fails(Code.Busy,()=>Request(stage,Item()))&&Dirs(root).Length==1&&Files(Dirs(root)[0]).Length==0,
                "busy admitted session; no payload file before upload");
            using(var rejected=new MemoryStream(Bytes))
            {
                Check(Fails(Code.Forbidden,()=>stage.ReceiveAsync(true,Other,admitted.SessionId,"a",admitted.Tokens["a"],rejected))&&rejected.Position==0,
                    "wrong TLS peer rejected before reading body");
                Check(Fails(Code.Forbidden,()=>stage.ReceiveAsync(false,Peer,admitted.SessionId,"a",admitted.Tokens["a"],rejected))&&rejected.Position==0,
                    "non-TLS upload denied");
                Check(Fails(Code.Forbidden,()=>stage.ReceiveAsync(true,Peer,admitted.SessionId,"a",new string('F',64),rejected))&&rejected.Position==0,
                    "invalid token leaves body untouched");
                Check(Fails(Code.Forbidden,()=>stage.ReceiveAsync(true,Peer,admitted.SessionId,"b",admitted.Tokens["a"],rejected)),
                    "wrong file inaccessible despite valid token for different file");
            }
            using(var input=new MemoryStream(Bytes))
            {
                var ready=Upload(stage,admitted,"a",input).GetAwaiter().GetResult();
                Check(ready.File.Name=="photo.png"&&ready.Sha256==Hash&&stage.ReadyLocally(admitted).Count==1,"verified exact upload visible only as metadata");
                string path=Files(Dirs(root)[0]).Single();
                Check(Path.GetExtension(path)==".ready"&&Path.GetFileNameWithoutExtension(path).Length==64&&
                    !Path.GetFileName(path).Contains("photo")&&File.ReadAllBytes(path).SequenceEqual(Bytes),"atomic ready with generated name and bytes");
            }
            using(var replay=new MemoryStream(Bytes))
                Check(Fails(Code.Forbidden,()=>Upload(stage,admitted,"a",replay))&&replay.Position==0,"completed token cannot replay");
            using(var output=new MemoryStream())
            {
                stage.CopyReadyLocallyAsync(admitted,"a",output).GetAwaiter().GetResult();
                Check(output.ToArray().SequenceEqual(Bytes),"explicit local copy to caller stream only");
            }
            string staged=Files(Dirs(root)[0]).Single();
            File.WriteAllBytes(staged,[4,5,6,8]);
            using(var output=new MemoryStream())
                Check(Fails(Code.Checksum,()=>stage.CopyReadyLocallyAsync(admitted,"a",output))&&output.Length==0,"tampered staged file rejected before copy");
            Check(Fails(Code.Forbidden,()=>stage.CancelFromPeer(true,Other,admitted.SessionId)),"wrong peer cannot cancel");
            stage.DiscardLocally(admitted);
            Check(Dirs(root).Length==0&&File.ReadAllText(sentinel)=="untouched","discard preserves unrelated files");
            Check(Fails(Code.Forbidden,()=>stage.ReadyLocally(admitted)),"closed session cannot be read");

            var stale=Request(stage,Item());
            clock.Advance(Stage.OfferLifetime);
            Check(Fails(Code.Forbidden,()=>stage.ApproveLocally(stale,["a"]))&&Dirs(root).Length==0,"expired offer cannot create staging");
            var fresh=Request(stage,Item());
            stage.RejectLocally(fresh);
            Check(Fails(Code.Forbidden,()=>stage.ApproveLocally(fresh,["a"])),"rejected offer cannot be approved");
            var a=Accept(stage,Item(sha:Hash),Item("b","other.png",4),Item("c","empty",0),Item("d","short.png",5));
            using(var wrong=new MemoryStream([4,5,6,8]))
                Check(Fails(Code.Checksum,()=>Upload(stage,a,"a",wrong)),"checksum mismatch");
            using(var retry=new MemoryStream(Bytes))
                Check(Fails(Code.Forbidden,()=>Upload(stage,a,"a",retry)),"checksum failure consumes token");
            using(var oversized=new MemoryStream([4,5,6,7,8,9]))
                Check(Fails(Code.Length,()=>Upload(stage,a,"b",oversized))&&oversized.Position==5,"over-size read stops at declared length plus one");
            using(var shortBody=new MemoryStream(Bytes))
                Check(Fails(Code.Length,()=>Upload(stage,a,"d",shortBody)),"truncated body rejected");
            Check(Files(Dirs(root)[0]).Length==0&&stage.ReadyLocally(a).Count==0,"no partial or ready file after failures");
            using(var empty=new MemoryStream())
                Check(Upload(stage,a,"c",empty).GetAwaiter().GetResult().File.Size==0,"zero-byte file accepted");
            stage.CancelFromPeer(true,Peer,a.SessionId);
            Check(stage.ReadyLocally(a).Count==1&&Dirs(root).Length==1,"late peer cancellation cannot discard completed local result");
            stage.DiscardLocally(a);
            var pending=Accept(stage,Item());
            stage.CancelFromPeer(true,Peer,pending.SessionId);
            Check(Dirs(root).Length==0,"authenticated pending cancel removes owned staging");

            var parallel=Accept(stage,Item("a","a.png",4,Hash),Item("b","b.png",4,Hash));
            using(var one=new HeldStream(Bytes))
            using(var two=new HeldStream(Bytes))
            {
                var first=Upload(stage,parallel,"a",one);
                var second=Upload(stage,parallel,"b",two);
                Task.WhenAll(one.Entered,two.Entered).WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                Check(stage.ReadyLocally(parallel).Count==0&&Files(Dirs(root)[0]).All(p=>Path.GetExtension(p)==".partial"),
                    "parallel in-flight files never exposed ready");
                using(var duplicate=new MemoryStream(Bytes))
                    Check(Fails(Code.Forbidden,()=>Upload(stage,parallel,"a",duplicate)),"concurrent token use rejected");
                one.Release();two.Release();
                Task.WhenAll(first,second).GetAwaiter().GetResult();
                Check(stage.ReadyLocally(parallel).Count==2&&Files(Dirs(root)[0]).All(p=>Path.GetExtension(p)==".ready"),"parallel distinct tokens complete independently");
            }
            stage.DiscardLocally(parallel);
            var held=Accept(stage,Item());
            using(var body=new HeldStream(Bytes))
            {
                var running=Upload(stage,held,"a",body);
                body.Entered.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                stage.SetEnabledLocally(false);
                Check(Fails(Code.Cancelled,()=>running.WaitAsync(TimeSpan.FromSeconds(4))),"disable cancels in-flight cooperative upload");
                Check(Dirs(root).Length==0&&Fails(Code.Disabled,()=>Request(stage,Item())),"disable drains and rejects new offer");
            }
            stage.SetEnabledLocally(true);
            var deadline=Accept(stage,Item());
            using(var body=new HeldStream(Bytes))
            {
                var running=Upload(stage,deadline,"a",body);
                body.Entered.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                clock.Advance(Stage.SessionLifetime);
                stage.SweepLocally();
                Check(Fails(Code.Expired,()=>running.WaitAsync(TimeSpan.FromSeconds(4)))&&Dirs(root).Length==0,"expiry cancels active upload and removes partial");
            }
            var exp=Accept(stage,Item());
            clock.Advance(Stage.SessionLifetime);
            stage.SweepLocally();
            using(var input=new MemoryStream(Bytes))
                Check(Fails(Code.Forbidden,()=>Upload(stage,exp,"a",input))&&Dirs(root).Length==0,"expired session token rejected and swept");

            // A foreign file injected into the owned staging area must never be removed.
            var foreign=Accept(stage,Item());
            string directory=Dirs(root).Single();
            string otherFile=Path.Combine(directory,"foreign.txt");
            File.WriteAllText(otherFile,"preserve");
            stage.DiscardLocally(foreign);
            Check(File.ReadAllText(otherFile)=="preserve"&&Fails(Code.Busy,()=>Request(stage,Item())),"cleanup refuses unknown file and fails closed");
            File.Delete(otherFile); // fixture creates and owns this file
            stage.SweepLocally();
            Check(Dirs(root).Length==0,"retry removes only empty known staging directory");

            string real=Path.Combine(root,"real"),link=Path.Combine(root,"link");
            Directory.CreateDirectory(real);
            try
            {
                Directory.CreateSymbolicLink(link,real);
                Check(ReparseRejected(link)&&Directory.GetFileSystemEntries(real).Length==0,
                    "reparse root rejected without creating outside");
                Directory.Delete(link,false);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {Console.WriteLine("SKIP phone receive reparse fixture: Windows symlink creation unavailable");}
            Directory.Delete(real,false);
            Check(File.ReadAllText(sentinel)=="untouched"&&Dirs(root).Length==0,"end state leaves owned fixture and no stage residue");
            Console.WriteLine($"PASS phone receive staging {checks} checks");
        }
        finally
        {
            // A fixture-owned GUID directory; no recursive delete.
            File.Delete(sentinel);
            try{Directory.Delete(root,false);}
            catch(IOException){Console.WriteLine("Phone receive fixture retained for diagnosis: "+root);}
        }
    }
}
