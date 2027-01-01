#if FLIGHT_RECORDER_CANDIDATE
using System;
using System.Runtime.InteropServices;

namespace WinNotch.Integration;

// Candidate runtime only. WTSQuerySessionInformationW on the CURRENT LOCAL
// session, class WTSClientProtocolType=16 and WTSSessionInfoEx=25. On Win10+
// WTS_SESSIONSTATE_UNLOCK=1 and WTSActive=0. Fail closed on unknown layout,
// remote session, unavailable response or exception. Do not copy any account,
// terminal name, time or other payload from the returned native buffer.
// Microsoft WTSINFOEXW / WTSINFOEX_LEVEL1_W and WTSQuerySessionInformationW.
internal static class FlightRecorderSessionEvidence
{
    // x64 Windows ABI: union is 8-byte aligned (LARGE_INTEGER members);
    // Data begins at +8, state +12, flags +16. The owner never reads names.
    internal const int HeaderBytes=20,StateOffset=12,FlagsOffset=16;
    internal static bool ValidHeader(int protocol,int bytes,int level,int state,int flags)=>
        protocol==0&&bytes>=HeaderBytes&&level==1&&state==0&&flags==1;
    internal static bool IsLocalUnlocked()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10)||RuntimeInformation.ProcessArchitecture!=Architecture.X64)return false;
        nint protocol=0,info=0;
        try
        {
            if(!WTSQuerySessionInformationW(0,uint.MaxValue,16,out protocol,out uint protocolBytes)||protocol==0||protocolBytes!=2||Marshal.ReadInt16(protocol)!=0)return false;
            if(!WTSQuerySessionInformationW(0,uint.MaxValue,25,out info,out uint infoBytes)||info==0||infoBytes<HeaderBytes||infoBytes>16_384)return false;
            return ValidHeader(0,(int)infoBytes,Marshal.ReadInt32(info),Marshal.ReadInt32(info,StateOffset),Marshal.ReadInt32(info,FlagsOffset));
        }
        catch(Exception){return false;}
        finally{if(protocol!=0)WTSFreeMemory(protocol);if(info!=0)WTSFreeMemory(info);}
    }
    [DllImport("wtsapi32.dll",ExactSpelling=true,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool WTSQuerySessionInformationW(nint server,uint session,int cls,out nint buffer,out uint bytes);
    [DllImport("wtsapi32.dll",ExactSpelling=true)] static extern void WTSFreeMemory(nint buffer);
}
#endif
