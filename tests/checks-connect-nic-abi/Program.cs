using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using WinNotch.Connect.Helper;
using Discovery=WinNotch.Connect.Helper.LocalSendDiscovery;
using Policy=WinNotch.Connect.Helper.ConnectNicPolicy;

static class Program
{
    // Explicit, manual read-only diagnostic only. No sockets, sends, configuration or
    // SSIDs/user data. Raw OS rows stay in process memory; stdout is aggregate only.
    static T? Native<T>(string method) where T:class
    {
        try
        {
            var value=typeof(WindowsConnectNicFacts).GetMethod(method,BindingFlags.Static|BindingFlags.NonPublic)?.Invoke(null,null) as T;
            Console.WriteLine($"{method} ABI: {(value is null?"unavailable":"returned")}");
            return value;
        }
        catch(Exception e)
        {
            var actual=e is TargetInvocationException&&e.InnerException!=null?e.InnerException:e;
            Console.WriteLine($"{method} ABI: failed ({actual.GetType().Name}, HRESULT=0x{actual.HResult:X8})");
            return null;
        }
    }
    static string? String(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&v.ValueKind is JsonValueKind.String?v.GetString():null;
    static uint UInt(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&v.TryGetUInt32(out uint n)?n:0;
    static bool? Bool(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&v.ValueKind is JsonValueKind.True or JsonValueKind.False?v.GetBoolean():null;
    static IEnumerable<JsonElement> Rows(JsonElement root,string key)=>root.GetProperty(key).EnumerateArray();
    static bool Same(IReadOnlyList<Discovery.NicSnapshot> a,IReadOnlyList<Discovery.NicSnapshot> b)
        =>a.Count==b.Count&&a.All(x=>b.Count(y=>y==x)==1);
    static bool Eligible(IReadOnlyList<Discovery.NicSnapshot> all,Discovery.NicSnapshot row)
    {
        try{Discovery.SelectPrivate(all,row.InterfaceId,row.Address);return true;}
        catch(InvalidDataException){return false;}
    }

    static async Task<JsonDocument?> Cmdlets()
    {
        // Explicit projection is intentionally restricted: no friendly names, SSIDs,
        // profiles' network names, MAC address, DNS settings, or other private metadata.
        const string script="""
            $ErrorActionPreference='Stop'
            $profiles=@(Get-NetConnectionProfile | ForEach-Object {[pscustomobject]@{Index=[uint32]$_.InterfaceIndex;Category=[string]$_.NetworkCategory}})
            $adapters=@(Get-NetAdapter -IncludeHidden | ForEach-Object {[pscustomobject]@{Index=[uint32]$_.InterfaceIndex;Guid=[string]$_.InterfaceGuid;Hardware=[bool]$_.HardwareInterface;Virtual=[bool]$_.Virtual;Endpoint=[bool]$_.EndPointInterface;Type=[uint32]$_.InterfaceType}})
            $addresses=@(Get-NetIPAddress -AddressFamily IPv4 -PolicyStore ActiveStore | ForEach-Object {[pscustomobject]@{Index=[uint32]$_.InterfaceIndex;Address=[string]$_.IPAddress;Prefix=[uint32]$_.PrefixLength;Preferred=([string]$_.AddressState -eq 'Preferred')}})
            $routes=@(Get-NetRoute -AddressFamily IPv4 -PolicyStore ActiveStore | ForEach-Object {[pscustomobject]@{Index=[uint32]$_.InterfaceIndex;Destination=[string]$_.DestinationPrefix;NextHop=[string]$_.NextHop}})
            [pscustomobject]@{Profiles=$profiles;Adapters=$adapters;Addresses=$addresses;Routes=$routes} | ConvertTo-Json -Compress -Depth 4
            """;
        var psi=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe"))
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",script})psi.ArgumentList.Add(arg);
        using var child=Process.Start(psi)??throw new InvalidOperationException("read-only cmdlets unavailable");
        var output=child.StandardOutput.ReadToEndAsync();var error=child.StandardError.ReadToEndAsync();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try{await child.WaitForExitAsync(deadline.Token);}
        catch(OperationCanceledException){try{child.Kill();}catch{}Console.WriteLine("Cmdlets comparison: timeout");return null;}
        string json=await output;_=await error; // error may contain private details; do not emit it.
        if(child.ExitCode!=0){Console.WriteLine($"Cmdlets comparison: unavailable (exit {child.ExitCode})");return null;}
        if(json.Length>2_000_000){Console.WriteLine("Cmdlets comparison: bounded output refused");return null;}
        try{return JsonDocument.Parse(json);}
        catch(JsonException){Console.WriteLine("Cmdlets comparison: invalid JSON");return null;}
    }

    // Narrow follow-up after the multihomed route change. Keep raw IPv4 interface
    // indices and flags in memory, compare the exact active-store rows both ways,
    // and report aggregate eligibility only. No actual VPN changes or packet tests.
    static async Task<int> StrongHostOnly()
    {
        var facts=new WindowsConnectNicFacts();
        var first=facts.Read();var second=facts.Read();
        var adapters=Native<List<Policy.AdapterFact>>("ReadAdapters");
        var routes=Native<List<Policy.RouteFact>>("ReadRoutes");
        var modes=Native<List<Policy.HostModeFact>>("ReadHostModes");
        var repeat=Native<List<Policy.HostModeFact>>("ReadHostModes");
        const string script="""
            $ErrorActionPreference='Stop'
            $rows=@(Get-NetIPInterface -AddressFamily IPv4 -PolicyStore ActiveStore | ForEach-Object {
                [pscustomobject]@{Index=[uint32]$_.InterfaceIndex;Send=[uint32]$_.WeakHostSend;Receive=[uint32]$_.WeakHostReceive}
            })
            ConvertTo-Json -InputObject $rows -Compress -Depth 3
            """;
        var psi=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"WindowsPowerShell","v1.0","powershell.exe"))
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",script})psi.ArgumentList.Add(arg);
        using var child=Process.Start(psi)??throw new InvalidOperationException("read-only cmdlet unavailable");
        var output=child.StandardOutput.ReadToEndAsync();var error=child.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try{await child.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){try{child.Kill();}catch{}Console.WriteLine("Strong-host cmdlet: timeout");return 1;}
        string json=await output;_=await error; // may contain private details; do not emit
        if(child.ExitCode!=0||json.Length>128_000){Console.WriteLine("Strong-host cmdlet: unavailable");return 1;}
        try
        {
            using var doc=JsonDocument.Parse(json);
            var cmd=doc.RootElement.EnumerateArray().ToArray();
            if(adapters==null||routes==null||modes==null||repeat==null){Console.WriteLine("Strong-host ABI: unavailable");return 1;}
            var loopback=adapters.Where(a=>a.Type==System.Net.NetworkInformation.NetworkInterfaceType.Loopback).Select(a=>a.Index).ToHashSet();
            var active=adapters.Where(a=>a.Up&&a.Type!=System.Net.NetworkInformation.NetworkInterfaceType.Loopback&&a.Addresses.Count>0).ToArray();
            var relevant=routes.Where(r=>r.Type!=2&&!loopback.Contains(r.Index)).Select(r=>r.Index).Concat(active.Select(a=>a.Index)).ToHashSet();
            bool modesStable=modes.Count>0&&modes.Count==repeat.Count&&modes.All(m=>repeat.Count(n=>n==m)==1);
            // Exact relevant index correspondence in both directions. Unrecognized or
            // duplicate rows are deliberately not counted as agreement.
            bool agreement=relevant.Count>0&&relevant.All(index=>
            {
                var native=modes.Where(m=>m.Index==index).ToArray();
                var independent=cmd.Where(c=>UInt(c,"Index")==index).ToArray();
                return native.Length==1&&native[0].Known&&independent.Length==1&&
                    independent[0].TryGetProperty("Send",out var send)&&send.TryGetUInt32(out uint s)&&s<=1&&
                    independent[0].TryGetProperty("Receive",out var receive)&&receive.TryGetUInt32(out uint r)&&r<=1&&
                    native[0].WeakSend==(s==1)&&native[0].WeakReceive==(r==1);
            });
            bool strong=agreement&&relevant.All(index=>modes.Any(m=>m.Index==index&&m.Known&&!m.WeakSend&&!m.WeakReceive));
            bool stable=Same(first,second),eligible=second.Any(row=>Eligible(second,row));
            Console.WriteLine($"Strong-host IPv4 ActiveStore ABI: native repeated stable={modesStable}; relevant flags/index corroborated={agreement}; all relevant interfaces strong={strong}");
            Console.WriteLine($"Current policy: stable={stable}; eligible={eligible}; multi-interface present={relevant.Count>1}; VPN-on acceptance={(relevant.Count>1?"requires real user-authorized smoke":"not exercised")}");
            Console.WriteLine($"READ-ONLY STRONG-HOST RESULT: {(modesStable&&agreement&&stable?"consistent":"incomplete or inconsistent")}; discovery policy={(eligible?"eligible":"REFUSED")}; no actual LAN traffic or configuration changes.");
            return modesStable&&agreement&&stable?0:1;
        }
        catch(JsonException){Console.WriteLine("Strong-host cmdlet: invalid JSON");return 1;}
    }
    static async Task<int> Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--read-only-strong-host-abi")return await StrongHostOnly();
        if(args.Length!=1||args[0]!="--read-only-local-abi"){Console.WriteLine("Explicit read-only local ABI flag required.");return 2;}
        var facts=new WindowsConnectNicFacts();
        var timer=Stopwatch.StartNew();
        var first=facts.Read();long firstMs=timer.ElapsedMilliseconds;timer.Restart();
        var second=facts.Read();long secondMs=timer.ElapsedMilliseconds;
        Console.WriteLine($"Two native Read(): stable={Same(first,second)} rows-present={second.Count>0} durations-ms={firstMs}/{secondMs}; eligible={second.Any(x=>Eligible(second,x))}");
        var adapters=Native<List<Policy.AdapterFact>>("ReadAdapters");
        var categories=Native<List<Policy.NetworkFact>>("ReadCategories");
        var hardware=Native<List<Policy.HardwareFact>>("ReadHardware");
        var routes=Native<List<Policy.RouteFact>>("ReadRoutes");

        using var external=await Cmdlets();
        bool allMatch=false;
        if(adapters!=null&&categories!=null&&hardware!=null&&routes!=null&&external!=null)
        {
            var data=external.RootElement;
            var cmdAdapters=Rows(data,"Adapters").ToArray();var cmdProfiles=Rows(data,"Profiles").ToArray();
            var cmdIps=Rows(data,"Addresses").ToArray();var cmdRoutes=Rows(data,"Routes").ToArray();
            var active=adapters.Where(a=>a.Up&&a.Type!=System.Net.NetworkInformation.NetworkInterfaceType.Loopback&&a.Addresses.Count>0).ToArray();
            // Corroborate only local active IPv4 candidates; no raw values escape.
            bool guidIndex=active.Length>0&&active.All(a=>cmdAdapters.Count(c=>Guid.TryParse(String(c,"Guid"),out Guid id)&&id==a.Id&&UInt(c,"Index")==a.Index)==1);
            bool category=active.Length>0&&active.All(a=>
                categories.Where(c=>c.AdapterId==a.Id&&c.Connected).All(c=>cmdProfiles.Any(p=>UInt(p,"Index")==a.Index&&
                    String(p,"Category")== (c.Category==Discovery.NicCategory.Domain?"DomainAuthenticated":c.Category.ToString())))&&
                cmdProfiles.Where(p=>UInt(p,"Index")==a.Index).All(p=>categories.Any(c=>c.AdapterId==a.Id&&c.Connected&&
                    String(p,"Category")== (c.Category==Discovery.NicCategory.Domain?"DomainAuthenticated":c.Category.ToString()))));
            bool physical=active.Length>0&&active.All(a=>
                hardware.Where(h=>h.Id==a.Id).All(h=>cmdAdapters.Any(c=>Guid.TryParse(String(c,"Guid"),out Guid id)&&id==h.Id&&UInt(c,"Index")==h.Index&&
                    Bool(c,"Hardware")==h.Hardware&&Bool(c,"Virtual")==h.Virtual&&Bool(c,"Endpoint")==h.Endpoint&&UInt(c,"Type")==h.Type))&&
                cmdAdapters.Where(c=>Guid.TryParse(String(c,"Guid"),out Guid id)&&id==a.Id).All(c=>hardware.Any(h=>h.Id==a.Id&&UInt(c,"Index")==h.Index&&
                    Bool(c,"Hardware")==h.Hardware&&Bool(c,"Virtual")==h.Virtual&&Bool(c,"Endpoint")==h.Endpoint&&UInt(c,"Type")==h.Type)));
            bool ipPrefix=active.Length>0&&active.All(a=>a.Addresses.All(ip=>cmdIps.Any(c=>UInt(c,"Index")==a.Index&&
                    IPAddress.TryParse(String(c,"Address"),out var address)&&address.Equals(ip.Address)&&UInt(c,"Prefix")==ip.Prefix&&Bool(c,"Preferred")==ip.Preferred)));
            bool route=routes.Count>0&&routes.Where(r=>r.Type is 3 or 4).All(r=>
                cmdRoutes.Any(c=>UInt(c,"Index")==r.Index&&MatchPrefix(String(c,"Destination"),r.Destination,r.Mask)&&
                    IPAddress.TryParse(String(c,"NextHop"),out var next)&& (next.Equals(r.NextHop)||r.Type==3&&next.Equals(IPAddress.Any)&&
                        adapters.Any(a=>a.Index==r.Index&&a.Addresses.Any(ip=>ip.Address.Equals(r.NextHop))))));
            // No profile/category or IP values enter stdout.
            Console.WriteLine($"Read-only cmdlets ABI agreement: GUID/index={guidIndex}; NLM category={category}; hardware flags={physical}; IPv4/prefix={ipPrefix}; route table={route}");
            Console.WriteLine($"Conservative interface policy: multiple active IPv4={active.Length>1}; other virtual/nonphysical active={active.Any(a=>!hardware.Any(h=>h.Id==a.Id&&h.Hardware&&!h.Virtual&&!h.Endpoint))}");
            allMatch=guidIndex&&category&&physical&&ipPrefix&&route;
        }
        else Console.WriteLine("Read-only cmdlets ABI agreement: unavailable due native source failure or cmdlets failure");

        bool watchOk=false;int count=0;using var revoked=new CancellationTokenSource();
        try
        {
            using var watch=facts.Watch(()=>{Interlocked.Increment(ref count);revoked.Cancel();});
            // Invoke the exact private managed notification callback on the registered
            // observer as a synthetic event; do not change the actual network.
            var changed=watch.GetType().GetMethod("Changed",BindingFlags.Instance|BindingFlags.NonPublic)??throw new InvalidOperationException();
            changed.Invoke(watch,null);bool signaled=revoked.IsCancellationRequested&&count>=1;
            watch.Dispose();int after=count;changed.Invoke(watch,null);watch.Dispose();
            watchOk=signaled&&count==after;
            Console.WriteLine($"Native watcher subscription/disposal={watchOk}; synthetic revoke={signaled}; post-dispose callback ignored={count==after}");
        }
        catch(Exception e){Console.WriteLine($"Native watcher: failed ({e.GetType().Name}, HRESULT=0x{e.HResult:X8})");}
        bool eligible=second.Any(x=>Eligible(second,x));
        Console.WriteLine($"READ-ONLY ABI RESULT: {(allMatch&&watchOk&&Same(first,second)?"consistent":"incomplete or inconsistent")}; discovery policy={(eligible?"eligible":"REFUSED")}; no actual LAN traffic or configuration changes.");
        return allMatch&&watchOk&&Same(first,second)?0:1;
    }

    static bool MatchPrefix(string? text,IPAddress destination,IPAddress mask)
    {
        if(text==null)return false;
        int slash=text.LastIndexOf('/');
        if(slash<0||!IPAddress.TryParse(text[..slash],out var ip)||!ip.Equals(destination)||!int.TryParse(text[(slash+1)..],out int bits)||bits is <0 or >32)return false;
        uint raw=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(mask.GetAddressBytes());
        uint expected=bits==0?0:uint.MaxValue<<(32-bits);
        return raw==expected;
    }
}