#if !CONNECT_SEND_PRIVATE_CANDIDATE
#error Isolated private send candidate only.
#endif
using System.Net;
using System.Net.Sockets;
using WinNotch.Connect.Helper;
using Send=WinNotch.Integration.Connect.PhoneSendProtocol;

internal static class SmokeInputs
{
    internal const string EnableFlag="--supervised-send-synthetic";
    internal const string ConfirmWord="SEND";
    internal const string SyntheticName="WinNotch-transfer-test.txt";
    internal static byte[] SyntheticBytes()=>System.Text.Encoding.UTF8.GetBytes("WinNotch supervised local transfer test. This is generated test data only.\r\n");
    internal static bool Enabled(string[] args,bool interactive,bool windowsX64)=>
        windowsX64&&interactive&&args.Length==1&&args[0]==EnableFlag;
    internal static bool Confirmed(string? value)=>string.Equals(value,ConfirmWord,StringComparison.Ordinal);
    internal static string? Pin(string? value)
    {
        if(value is not{Length:64}||!value.All(char.IsAsciiHexDigit))return null;
        return value.ToUpperInvariant();
    }
    internal static IPAddress? CanonicalIpv4(string? value)
        =>value!=null&&IPAddress.TryParse(value,out var ip)&&ip.AddressFamily==AddressFamily.InterNetwork&&ip.ToString()==value?ip:null;
    internal static Send.PeerScope? SelectedPeer(LocalSendDiscovery.NicSnapshot chosen,IReadOnlyList<LocalSendDiscovery.NicSnapshot> fresh,
        string remote,string phonePin,string senderPin,string leaseId)
    {
        if(Pin(phonePin)!=phonePin||Pin(senderPin)!=senderPin||Pin(leaseId)!=leaseId||phonePin==senderPin||CanonicalIpv4(remote)==null)return null;
        try
        {
            var peer=new Send.PeerScope(leaseId,chosen.InterfaceId,chosen.Address.ToString(),chosen.PrefixLength,remote,53317,
                phonePin,"Locally verified phone",senderPin,53317);
            _=SendEndpointPlan.Private(peer,fresh);return peer;
        }
        catch(InvalidDataException){return null;}
    }
}
