using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WinNotch.Integration;

// Standalone synthetic loopback SDK server proof. The only ConnectAsync
// targets are ephemeral 127.0.0.1 ports allocated by this exact test process.
// It never connects to 6742, installed OpenRGB/SkyDimo, or any device.
static class Program
{
    static int checks;
    static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Interlocked.Increment(ref checks);
    }

    static byte[] Frame(uint type, uint index, byte[] payload)
    {
        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        w.Write(new byte[] { 0x4f, 0x52, 0x47, 0x42 });
        w.Write(index); w.Write(type); w.Write((uint)payload.Length); w.Write(payload);
        return s.ToArray();
    }
    static byte[] Word(uint value)
    {
        byte[] b=new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b,value);
        return b;
    }
    static byte[] Version(uint version) => Frame(40,0,Word(version));
    static byte[] Count(uint count) => Frame(0,0,Word(count));
    static void Text(BinaryWriter w, string value)
    {
        byte[] bytes=Encoding.UTF8.GetBytes(value);
        w.Write((ushort)(bytes.Length+1)); w.Write(bytes); w.Write((byte)0);
    }
    static byte[] Device(uint index,uint version)
    {
        using var s=new MemoryStream();
        using var w=new BinaryWriter(s);
        w.Write(0u); w.Write(4);
        Text(w,"Fixture RGB "+index); Text(w,"Example Vendor");
        Text(w,"Synthetic description"); Text(w,"Synthetic version");
        Text(w,"PRIVATE-SERIAL-TEST"); Text(w,"PRIVATE-LOCATION-TEST");
        w.Write((ushort)0); w.Write(0); // no modes; no active mode
        w.Write((ushort)0); // zones
        w.Write((ushort)0); // LED count
        w.Write((ushort)0); // color count
        if(version>=5){w.Write((ushort)0);w.Write(1u);}
        byte[] payload=s.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(payload,(uint)payload.Length);
        return Frame(1,index,payload);
    }

    // Exact independent vectors; no parser-generated expected requests.
    static readonly byte[] VersionQuery=Convert.FromHexString("4F52474200000000280000000400000005000000");
    static readonly byte[] CountQuery=Convert.FromHexString("4F524742000000000000000000000000");
    static byte[] DeviceQuery(uint index,uint selected)=>Frame(1,index,Word(selected));
    static async Task ExpectAsync(Stream s,byte[] expected,CancellationToken stop,string label)
    {
        byte[] actual=new byte[expected.Length];
        await s.ReadExactlyAsync(actual.AsMemory(),stop);
        Check(actual.AsSpan().SequenceEqual(expected),"exact read-only command: "+label);
    }
    static async Task EofAsync(Stream s,CancellationToken stop)
    {
        byte[] one=new byte[1];
        Check(await s.ReadAsync(one.AsMemory(),stop)==0,"client closes, no unexpected request");
    }
    static async Task FragmentAsync(Stream s,byte[] response,CancellationToken stop)
    {
        // Separate writes for header prefixes and body; TCP is allowed to
        // coalesce them. The parser must handle either segmentation.
        int offset=0, step=1;
        while(offset<response.Length)
        {
            int length=Math.Min(step,response.Length-offset);
            await s.WriteAsync(response.AsMemory(offset,length),stop);
            offset+=length; step=step%7+1;
            if(offset<16) await Task.Delay(1,stop);
        }
    }

    sealed class FakeSdk : IAsyncDisposable
    {
        readonly TcpListener listener;
        readonly CancellationTokenSource stop=new(TimeSpan.FromSeconds(10));
        internal OpenRgbLocalTarget Target {get;}
        internal string Endpoint => "127.0.0.1:"+Target.Port;
        internal Task Completion {get;}
        int opens;
        internal int Opens => Volatile.Read(ref opens);
        internal FakeSdk(Func<Stream,CancellationToken,Task> script)
        {
            listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start(1);
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            if(port==OpenRgbLocalTarget.DocumentedDefaultPort || port==38967 ||
                !OpenRgbLocalTarget.TryParse("127.0.0.1:"+port,out var target))
            {
                listener.Stop(); stop.Dispose();
                throw new InvalidOperationException("Unexpected ephemeral listener port");
            }
            Target=target;
            Completion=ServeAsync(script);
        }
        async Task ServeAsync(Func<Stream,CancellationToken,Task> script)
        {
            using TcpClient peer=await listener.AcceptTcpClientAsync(stop.Token);
            Check(((IPEndPoint)peer.Client.RemoteEndPoint!).Address.Equals(IPAddress.Loopback),
                "fake serves literal loopback only");
            using NetworkStream s=peer.GetStream();
            await script(s,stop.Token);
        }
        internal async Task<Stream> OpenAsync(OpenRgbLocalTarget requested,CancellationToken cancellation)
        {
            // Even if orchestration breaks, test factory refuses everything
            // except the exact listener it just created.
            Check(requested==Target && requested.Port!=6742 && requested.Port!=38967,
                "fixture transport only accepts its own ephemeral endpoint");
            Interlocked.Increment(ref opens);
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback,Target.Port,cancellation);
                return new NetworkStream(socket,ownsSocket:true);
            }
            catch {socket.Dispose();throw;}
        }
        internal OpenRgbSnapshotReader Reader(TimeSpan? timeout=null,int budget=OpenRgbSnapshotReader.MaximumTotalRead)
            =>new(Target,OpenAsync,timeout,budget);
        internal async Task VerifyFinishedAsync()=>await Completion.WaitAsync(TimeSpan.FromSeconds(3));
        public async ValueTask DisposeAsync()
        {
            bool alreadyFinished=Completion.IsCompleted;
            stop.Cancel(); listener.Stop();
            try { await Completion; }
            catch(OperationCanceledException) when(!alreadyFinished) { }
            catch(SocketException) when(!alreadyFinished) { }
            catch(ObjectDisposedException) when(!alreadyFinished) { }
            finally {stop.Dispose();}
        }
    }

    static async Task StartExchangeAsync(Stream s,CancellationToken stop,uint peer,uint count)
    {
        await ExpectAsync(s,VersionQuery,stop,"version");
        await FragmentAsync(s,Version(peer),stop);
        await ExpectAsync(s,CountQuery,stop,"controller count");
        await FragmentAsync(s,Count(count),stop);
    }

    static void IsStatus(OpenRgbSnapshotResult result,OpenRgbSnapshotStatus expected,string label)
        =>Check(result.Status==expected && result.Snapshot is null,label+" observed "+result.Status);

    static async Task Main()
    {
        OpenRgbLocalTarget.TryParse("127.0.0.1:6742",out var defaultPort);
        bool refusedDefault=false;
        try { _=new OpenRgbSnapshotReader(defaultPort,(_,_)=>throw new InvalidOperationException("No factory invocation")); }
        catch(ArgumentException){refusedDefault=true;}
        Check(refusedDefault,"synthetic-only admission cannot target documented live-server default");

        // Disabled, mismatched and cancelled-before-admission never call
        // the stream factory. The listener remains unused until disposal.
        await using(var fake=new FakeSdk((_,_)=>throw new InvalidOperationException("Unexpected admission")))
        {
            var reader=fake.Reader();
            IsStatus(await reader.ReadOnceAsync(false,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.Disabled,"default off");
            IsStatus(await reader.ReadOnceAsync(true,null,CancellationToken.None),
                OpenRgbSnapshotStatus.TargetNotApproved,"no target");
            IsStatus(await reader.ReadOnceAsync(true,"localhost:"+fake.Target.Port,CancellationToken.None),
                OpenRgbSnapshotStatus.TargetNotApproved,"DNS refused");
            int other=fake.Target.Port==65535?65534:fake.Target.Port+1;
            IsStatus(await reader.ReadOnceAsync(true,"127.0.0.1:"+other,CancellationToken.None),
                OpenRgbSnapshotStatus.TargetNotApproved,"another loopback port not approved");
            IsStatus(await reader.ReadOnceAsync(true,"127.0.0.1:6742",CancellationToken.None),
                OpenRgbSnapshotStatus.TargetNotApproved,"installed OpenRGB default not our fixture");
            using var cancelled=new CancellationTokenSource(); cancelled.Cancel();
            IsStatus(await reader.ReadOnceAsync(true,fake.Endpoint,cancelled.Token),
                OpenRgbSnapshotStatus.Cancelled,"pre-cancelled");
            Check(fake.Opens==0,"no socket for disabled, refused or cancelled routes");
        }

        foreach(uint peer in new uint[]{3,4,5,6})
        {
            uint negotiated=Math.Min(peer,5u);
            await using var fake=new FakeSdk(async(s,stop)=>
            {
                await StartExchangeAsync(s,stop,peer,2);
                for(uint index=0;index<2;index++)
                {
                    await ExpectAsync(s,DeviceQuery(index,negotiated),stop,"controller "+index);
                    await FragmentAsync(s,Device(index,negotiated),stop);
                }
                await EofAsync(s,stop);
            });
            var actual=await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None);
            Check(actual.Status==OpenRgbSnapshotStatus.Observed && actual.Snapshot is not null &&
                actual.Snapshot.Version.Selected==negotiated && actual.Snapshot.Devices.Count==2,
                "negotiated two-controller read snapshot "+peer);
            Check(actual.Snapshot!.Devices[0].Name=="Fixture RGB 0" &&
                actual.Snapshot.Devices[1].SessionController==1,"session indices and labels");
            Check(!JsonSerializer.Serialize(actual.Snapshot).Contains("PRIVATE",StringComparison.Ordinal),
                "private device fields never projected");
            Check(fake.Opens==1,"one explicit fixture connection");
            await fake.VerifyFinishedAsync();
        }

        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await StartExchangeAsync(s,stop,5,0);
            await EofAsync(s,stop);
        }))
        {
            var result=await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None);
            Check(result.Status==OpenRgbSnapshotStatus.Observed && result.Snapshot!.Devices.Count==0,
                "empty controller list is truthful");
            await fake.VerifyFinishedAsync();
        }

        // Unsupported version closes without asking for count.
        foreach(uint unsupported in new uint[]{0,2,7,uint.MaxValue})
        {
            await using var fake=new FakeSdk(async(s,stop)=>
            {
                await ExpectAsync(s,VersionQuery,stop,"unsupported negotiation");
                await FragmentAsync(s,Version(unsupported),stop);
                await EofAsync(s,stop);
            });
            IsStatus(await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.UnsupportedVersion,"unsupported version "+unsupported);
            await fake.VerifyFinishedAsync();
        }

        // Topology change anywhere in an exchange rejects the whole snapshot.
        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await StartExchangeAsync(s,stop,5,2);
            await ExpectAsync(s,DeviceQuery(0,5),stop,"device before topology change");
            await FragmentAsync(s,Device(0,5),stop);
            await ExpectAsync(s,DeviceQuery(1,5),stop,"device response replaced by topology change");
            await FragmentAsync(s,Frame(100,77,[]),stop);
            await EofAsync(s,stop);
        }))
        {
            IsStatus(await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.DeviceListChanged,"partial snapshot discarded on list change");
            await fake.VerifyFinishedAsync();
        }
        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await ExpectAsync(s,VersionQuery,stop,"list change during version");
            await FragmentAsync(s,Frame(100,0,[]),stop);
            await EofAsync(s,stop);
        }))
        {
            IsStatus(await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.DeviceListChanged,"early topology invalidation");
            await fake.VerifyFinishedAsync();
        }

        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await StartExchangeAsync(s,stop,5,65);
            await EofAsync(s,stop);
        }))
        {
            IsStatus(await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.InvalidResponse,"controller count above cap");
            await fake.VerifyFinishedAsync();
        }
        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await StartExchangeAsync(s,stop,5,1);
            await ExpectAsync(s,DeviceQuery(0,5),stop,"wrong controller reply");
            await FragmentAsync(s,Device(1,5),stop);
            await EofAsync(s,stop);
        }))
        {
            IsStatus(await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.InvalidResponse,"wrong controller cannot be accepted");
            await fake.VerifyFinishedAsync();
        }

        // Oversized/malformed headers are returned without body allocation or
        // waiting for an advertised impossible payload.
        foreach(var malformed in new[]{
            new byte[16],
            Version(5)[..16],
            Frame(500,0,[])
        })
        {
            byte[] header=(byte[])malformed.Clone();
            // The second vector is an ORGB header with an enormous length.
            if(header[0]==0x4f && header[8]==40)
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12),uint.MaxValue);
            await using var fake=new FakeSdk(async(s,stop)=>
            {
                await ExpectAsync(s,VersionQuery,stop,"malformed header");
                await s.WriteAsync(header.AsMemory(),stop);
                await EofAsync(s,stop);
            });
            IsStatus(await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.InvalidResponse,"malformed or over-budget message");
            await fake.VerifyFinishedAsync();
        }

        // Stream closes halfway through a declared body.
        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await ExpectAsync(s,VersionQuery,stop,"truncated reply");
            await s.WriteAsync(Version(5).AsMemory(0,18),stop);
        }))
        {
            IsStatus(await fake.Reader().ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.Unavailable,"EOF mid-frame never returns observation");
            await fake.VerifyFinishedAsync();
        }

        // Two small responses consume 40 bytes. A third header consumes 16;
        // the valid advertised device body exceeds remaining eight bytes.
        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await StartExchangeAsync(s,stop,5,1);
            await ExpectAsync(s,DeviceQuery(0,5),stop,"total byte budget");
            await s.WriteAsync(Device(0,5).AsMemory(0,16),stop);
            await EofAsync(s,stop);
        }))
        {
            IsStatus(await fake.Reader(budget:64).ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.BudgetExceeded,"total read budget checked before body allocation");
            await fake.VerifyFinishedAsync();
        }

        // Whole-operation deadline, not a reset-on-each-fragment timeout.
        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await ExpectAsync(s,VersionQuery,stop,"deadline");
            // Intentionally don't respond. EOF proves cancellation disposes.
            await EofAsync(s,stop);
        }))
        {
            Stopwatch elapsed=Stopwatch.StartNew();
            IsStatus(await fake.Reader(TimeSpan.FromMilliseconds(150)).ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.Unavailable,"deadline stops blocked read");
            Check(elapsed.Elapsed<TimeSpan.FromSeconds(2),"bounded blocked-read deadline");
            await fake.VerifyFinishedAsync();
        }

        // A trickling peer cannot extend the operation indefinitely. It sends
        // a single header byte every 100 ms while observing the client close.
        // A reset-on-read deadline would allow substantially more bytes.
        int dripped=0;
        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await ExpectAsync(s,VersionQuery,stop,"trickle deadline");
            byte[] one=new byte[1];
            Task<int> closed=s.ReadAsync(one.AsMemory(),stop).AsTask();
            byte[] reply=Version(5);
            for(int i=0;i<reply.Length;i++)
            {
                if(closed.IsCompleted)break;
                try {await s.WriteAsync(reply.AsMemory(i,1),stop);}
                catch(IOException) when(closed.IsCompleted){break;}
                Interlocked.Increment(ref dripped);
                if(await Task.WhenAny(closed,Task.Delay(100,stop))==closed)break;
            }
            Check(await closed==0,"trickle fixture observed client closure");
        }))
        {
            IsStatus(await fake.Reader(TimeSpan.FromMilliseconds(300)).ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.Unavailable,"whole deadline despite arriving bytes");
            await fake.VerifyFinishedAsync();
            Check(dripped>=1 && dripped<=5,"deadline not reset by repeated fragments");
        }

        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using(var fake=new FakeSdk(async(s,stop)=>
        {
            await ExpectAsync(s,VersionQuery,stop,"busy/cancel");
            ready.TrySetResult();
            await EofAsync(s,stop);
        }))
        {
            var reader=fake.Reader();
            using var cancel=new CancellationTokenSource();
            var first=reader.ReadOnceAsync(true,fake.Endpoint,cancel.Token);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(2));
            IsStatus(await reader.ReadOnceAsync(true,fake.Endpoint,CancellationToken.None),
                OpenRgbSnapshotStatus.Busy,"overlap rejected");
            cancel.Cancel();
            IsStatus(await first,OpenRgbSnapshotStatus.Cancelled,"route cancellation wins over timeout");
            Check(fake.Opens==1,"busy route does not open second socket");
            await fake.VerifyFinishedAsync();
        }

        // Factory failure/cancellation test deliberately uses no socket.
        OpenRgbLocalTarget.TryParse("127.0.0.1:55555",out var unconnected);
        var failed=new OpenRgbSnapshotReader(unconnected,(_,_)=>Task.FromException<Stream>(new IOException("fixture absent")));
        IsStatus(await failed.ReadOnceAsync(true,"127.0.0.1:55555",CancellationToken.None),
            OpenRgbSnapshotStatus.Unavailable,"explicit injected transport unavailable");
        var factoryWaiting=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var heldFactory=new OpenRgbSnapshotReader(unconnected,async(_,stop)=>
        {
            factoryWaiting.TrySetResult();
            await Task.Delay(Timeout.Infinite,stop);
            throw new InvalidOperationException("unreachable");
        });
        using(var cancel=new CancellationTokenSource())
        {
            var pending=heldFactory.ReadOnceAsync(true,"127.0.0.1:55555",cancel.Token);
            await factoryWaiting.Task.WaitAsync(TimeSpan.FromSeconds(2));
            cancel.Cancel();
            IsStatus(await pending,OpenRgbSnapshotStatus.Cancelled,"cancel during factory admission");
        }
        Console.WriteLine($"PASS {checks} synthetic loopback OpenRGB transport checks");
    }
}
